namespace RepoLark.Infrastructure;

// Tells when a working tree changes. A burst of writes gives one call, a little after it settles. The paths
// are relative, with '/', and null when too much happened to say which.
public sealed class RepositoryWatcher : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);
    // A build that never pauses is still reported.
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(2);
    private const int PathLimit = 500;

    private static readonly string[] GitState =
    [
        "HEAD", "index", "packed-refs", "refs/", "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "FETCH_HEAD",
        "rebase-merge", "rebase-apply", "sequencer"
    ];

    private readonly FileSystemWatcher _files;
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private readonly Action<IReadOnlyCollection<string>?> _changed;
    private HashSet<string>? _paths = [];
    private long _first;
    private bool _waiting, _disposed;

    // Throws when the folder cannot be watched.
    public RepositoryWatcher(string root, Action<IReadOnlyCollection<string>?> changed)
    {
        _changed = changed;
        _timer = new(_ => Tell());
        _files = new(root) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024 };
        // A folder is "changed" when what is in it is, which the file's own event already says.
        _files.Changed += (_, e) =>
        {
            if (!Directory.Exists(e.FullPath)) Add(e.Name);
        };
        _files.Created += (_, e) => Add(e.Name);
        _files.Deleted += (_, e) => Add(e.Name);
        _files.Renamed += (_, e) =>
        {
            Add(e.OldName);
            Add(e.Name);
        };
        _files.Error += (_, _) => Add(null);
        _files.EnableRaisingEvents = true;
    }

    // Git's own locks and object files say nothing that the files and refs do not.
    internal static bool Matters(string path)
    {
        if (path.EndsWith(".lock", StringComparison.Ordinal)) return false;
        if (path == ".git") return false;
        return !path.StartsWith(".git/", StringComparison.Ordinal)
            || GitState.Any(state => path.AsSpan(5).StartsWith(state, StringComparison.Ordinal));
    }

    private void Add(string? name)
    {
        var path = name?.Replace('\\', '/');
        if (path != null && !Matters(path)) return;
        lock (_gate)
        {
            if (_disposed) return;
            if (path == null || _paths?.Count >= PathLimit) _paths = null;
            else _paths?.Add(path);
            if (!_waiting) (_waiting, _first) = (true, Environment.TickCount64);
            var left = Longest - TimeSpan.FromMilliseconds(Environment.TickCount64 - _first);
            _timer.Change(left < Quiet ? (left > TimeSpan.Zero ? left : TimeSpan.Zero) : Quiet, Timeout.InfiniteTimeSpan);
        }
    }

    private void Tell()
    {
        HashSet<string>? paths;
        lock (_gate)
        {
            if (_disposed || !_waiting) return;
            (paths, _paths, _waiting) = (_paths, [], false);
        }
        _changed(paths);
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        _files.Dispose();
        _timer.Dispose();
    }
}
