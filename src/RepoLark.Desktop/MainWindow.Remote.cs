using RepoLark.Core;

namespace RepoLark.Desktop;

// Fetch, pull and clone from the home tab.
public partial class MainWindow
{
    private IRemoteSync? _sync;

    // Null until Git is found. Tests put their own here.
    internal IRemoteSync? RemoteSync
    {
        get => _sync;
        set
        {
            _sync = value;
            ShowRemoteActions();
        }
    }

    internal RemoteWorkViewModel Work => _work;
    internal CloneViewModel Cloning => _clone;

    private void WireRemote()
    {
        _clone.Sync = () => RemoteSync;
        _clone.Activity = _state.Activity;
        _clone.PickFolder = () => PickOneFolderAsync("Choose where to put the copy");
        _clone.DefaultParent = () => _state.Settings.CloneFolder ?? _state.Folders.FirstOrDefault() ?? "";
        // The new copy opens in a tab, which asks for trust like any other folder.
        _clone.Cloned = OpenFolder;
        Home.Attach(_work, _clone);
        _work.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RemoteWorkViewModel.IsRunning)) ShowRemoteActions();
        };
        Home.FetchAll.Click += async (_, _) => await _work.FetchAsync(_state.Repositories.ToArray(), interactive: false);
        // Acting on a selection clears it, which also makes way for the progress panel.
        IReadOnlyList<RepositoryItem> Take()
        {
            var chosen = _shell.AllRepositories.Selected;
            _shell.AllRepositories.ClearSelectionCommand.Execute(null);
            return chosen;
        }
        Home.Fetch.Click += async (_, _) =>
        {
            var chosen = Take();
            await _work.FetchAsync(chosen, interactive: chosen.Count == 1);
        };
        Home.Pull.Click += async (_, _) => await _work.PullAsync(Take());
        Closed += (_, _) =>
        {
            _work.StopCommand.Execute(null);
            _clone.CancelCommand.Execute(null);
        };
        Home.OpenSelected.Click += (_, _) =>
        {
            var chosen = Take();
            foreach (var item in chosen) _shell.Open(item.Path);
            if (chosen.Count > 0) _shell.Open(chosen[0].Path);
        };
        _state.Repositories.CollectionChanged += (_, e) =>
        {
            // A forgotten repository must not stay ticked if it comes back.
            foreach (var item in e.OldItems?.OfType<RepositoryItem>() ?? [])
            {
                item.IsSelected = false;
                // Git stops running in a repository that is no longer trusted.
                if (_work.IsRunning && _work.Rows.Any(row => row.Item == item)) _work.StopCommand.Execute(null);
            }
            ShowRemoteActions();
        };
    }

    // One fetch or pull at a time.
    private void ShowRemoteActions()
    {
        var idle = RemoteSync != null && !_work.IsRunning;
        Home.Clone.IsEnabled = RemoteSync != null;
        Home.FetchAll.IsEnabled = idle && _state.Repositories.Count > 0;
        Home.Pull.IsEnabled = Home.Fetch.IsEnabled = idle;
    }

    // Shows what arrived, on the home table and in any open tab.
    private void AfterRemoteWork(IReadOnlyList<RepositoryItem> items)
    {
        ShowArrived(items);
        if (ReleaseFlow.IsVisible) LoadReleases();
    }

    // Linked worktrees share their refs, so they are read again too.
    private void ShowArrived(IReadOnlyList<RepositoryItem> items)
    {
        var shared = items.Select(item => item.Target?.CommonDirectory).OfType<string>().ToHashSet();
        var affected = _state.Repositories.Where(item => items.Contains(item)
            || item.Target is { } target && shared.Contains(target.CommonDirectory)).ToArray();
        RefreshRepositories(affected);
        foreach (var (tab, view) in _views)
            if (affected.Contains(tab.Item)) view.Workspace.Changed(null);
    }
}
