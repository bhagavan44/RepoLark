using Avalonia.Controls;
using Avalonia.Threading;

namespace RepoLark.Desktop;

// Keeps the repositories up to date while the window is in use. All of it reads local state only.
public partial class MainWindow
{
    // Tabs that keep a file watcher. The ones used longest ago read everything again when they are back.
    internal const int WatchLimit = 8;
    private static readonly TimeSpan RotationPeriod = TimeSpan.FromSeconds(30);
    // Switching between windows does not read the same rows over and over.
    private static readonly TimeSpan RecentlyRead = TimeSpan.FromSeconds(10);

    private readonly DispatcherTimer _rotation = new(DispatcherPriority.Background) { Interval = RotationPeriod };
    // The tabs being watched, the last one used first.
    private readonly List<WorkspaceView> _watched = [];

    private void WireRefresh()
    {
        _state.Operations.Visible = item =>
            (Home.IsVisible ? Home.List : Sidebar.List).ContainerFromItem(item) != null;
        _rotation.Tick += (_, _) => RefreshNext();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty) PauseBackground(WindowState == WindowState.Minimized);
        };
        Closed += (_, _) => _rotation.Stop();
    }

    internal bool IsRotating => _rotation.IsEnabled;

    private void StartRotation()
    {
        if (!_state.Operations.Paused && !_lifetime.IsCancellationRequested) _rotation.Start();
    }

    // Nothing starts in the background while the window is minimized. Watchers only note what changed.
    private void PauseBackground(bool paused)
    {
        if (_state.Operations.Paused == paused) return;
        _state.Operations.Paused = paused;
        if (paused)
        {
            _rotation.Stop();
            return;
        }
        if (_reader != null) StartRotation();
        ActiveView?.Workspace.CatchUp();
    }

    // Reads the repository that has waited longest. The active one has a watcher.
    internal void RefreshNext()
    {
        // A slow disk or a long first pass must not pile up more work.
        if (_state.Operations.Paused || _state.Operations.HasWaiting) return;
        if (_state.Repositories.Where(item => !item.IsActive).MinBy(item => item.TriedAt) is { } next) RefreshRepositories([next]);
    }

    // The window came back to the front, so the rows on screen may be out of date.
    internal void RefreshVisible()
    {
        if (_reader == null) return;
        var before = DateTime.UtcNow - RecentlyRead;
        var items = _state.Repositories.Where(item => !item.IsActive && item.TriedAt < before
            && _state.Operations.Visible?.Invoke(item) == true).ToArray();
        if (items.Length > 0) RefreshRepositories(items);
    }

    private void KeepWatching(WorkspaceView workspace)
    {
        _watched.Remove(workspace);
        _watched.Insert(0, workspace);
        workspace.ResumeWatching();
        foreach (var last in _watched.Skip(WatchLimit).ToArray())
        {
            last.PauseWatching();
            _watched.Remove(last);
        }
    }
}
