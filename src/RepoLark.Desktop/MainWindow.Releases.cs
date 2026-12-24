using Avalonia.Controls;
using Avalonia.Input.Platform;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The Release flow page: the home tab's second page.
public partial class MainWindow
{
    private ReleaseFlowViewModel _releases = null!;

    // Null until Git is found. Tests put their own here.
    internal IReleaseReader? ReleaseReader { get; set; }

    internal ReleaseFlowViewModel Releases => _releases;

    private void WireReleases()
    {
        ReleaseFlow.DataContext = _releases = new(_state)
        {
            Reader = () => ReleaseReader ?? _reader as IReleaseReader,
            Sync = () => RemoteSync,
            OpenLink = link => Launcher.LaunchUriAsync(link),
            CopyToClipboard = async text =>
            {
                if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            },
            // In the repository's own tab, which shows progress, conflicts and Undo.
            CherryPick = async (item, commits, name, start) =>
            {
                _shell.Open(item.Path);
                if (ActiveView is { } view) await view.Workspace.PickToNewBranchAsync(commits, name, start);
            },
            // Open tabs and the list show what the merge changed.
            Moved = item => AfterRemoteWork([item]),
            Fetched = item => ShowArrived([item]),
            Lifetime = _lifetime.Token
        };
        _releases.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReleaseFlowViewModel.Status)) ShowStatus();
        };
        ReleaseFlow.SetUpRequested += workflow =>
        {
            _shell.OpenWorkflows();
            if (workflow != null) _setup.Select(workflow);
        };
        // Each page has the switch, so the keyboard carries on from the same place on the other one.
        Home.PageRequested += () =>
        {
            _shell.ShowsReleaseFlow = true;
            ReleaseFlow.UpdateLayout();
            ReleaseFlow.Pages.ContainerFromIndex(1)?.Focus();
        };
        ReleaseFlow.Pages.SelectionChanged += (_, _) =>
        {
            if (ReleaseFlow.Pages.SelectedIndex != 0) return;
            _shell.ShowsReleaseFlow = false;
            Home.ShowPage();
        };
    }

    private void ShowReleaseFlow(bool show)
    {
        var opening = show && !ReleaseFlow.IsVisible;
        ReleaseFlow.IsVisible = show;
        if (!opening) return;
        ReleaseFlow.Pages.SelectedIndex = 1;
        LoadReleases();
    }

    private async void LoadReleases()
    {
        try
        {
            await _releases.LoadAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }
}
