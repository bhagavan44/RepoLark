using Avalonia.Threading;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// The file watcher of one tab: when it runs, and when it has to give way to other tabs.
public partial class WorkspaceView
{
    // More changed paths than this are not worth keeping apart.
    private const int ChangeLimit = 500;

    private RepositoryWatcher? _watcher;
    private bool _mayWatch = true;
    // Tells a watcher that is still starting whether it is wanted when it is ready.
    private int _watch;

    internal bool IsWatching => _watcher != null;

    private async void Watch(Repository repository)
    {
        StopWatcher();
        if (!_mayWatch || _lifetime.IsCancellationRequested) return;
        var watch = _watch;
        var target = Item?.Target;
        try
        {
            // Starting visits every folder in the working tree.
            var watcher = await Task.Run(() => new RepositoryWatcher(repository.RootPath,
                paths => Dispatcher.UIThread.Post(() =>
                {
                    if (watch == _watch) Changed(paths);
                }), target));
            if (watch != _watch || _lifetime.IsCancellationRequested)
            {
                watcher.Dispose();
                return;
            }
            _watcher = watcher;
            // Something can have changed after the read and before the watcher was ready.
            Changed([]);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Without a watcher, F5 and Refresh still read the repository.
        }
    }

    private void StopWatcher()
    {
        _watch++;
        _watcher?.Dispose();
        _watcher = null;
    }

    // Gives up the watcher of a tab that was not used for a while. What changes meanwhile is read when it is back.
    internal void PauseWatching()
    {
        _mayWatch = false;
        StopWatcher();
    }

    internal void ResumeWatching()
    {
        if (_mayWatch) return;
        _mayWatch = true;
        if (Repository == null) return;
        Changed(null);
        Watch(Repository);
    }

    private bool ReadSince(Repository repository, string path)
    {
        // Linked worktrees share their refs, which are not inside the folder.
        path = RepositoryWatcher.KeepsGitElsewhere(Item?.Target)
            ? Path.Combine(Item!.Target!.CommonDirectory, path[".git/".Length..]) : Path.Combine(repository.RootPath, path);
        return Path.Exists(path) && File.GetLastWriteTimeUtc(path) < _readAt;
    }
}
