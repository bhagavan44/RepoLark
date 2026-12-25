using RepoLark.Core;

namespace RepoLark.Infrastructure;

// Tells when a working tree changes. A burst of writes gives one call, a little after it settles. The paths
// are relative, with '/', and null when too much happened to say which. What Git keeps for the working tree is always
// under .git/, also when a linked worktree or a submodule keeps it somewhere else.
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

    private readonly List<FileSystemWatcher> _files = [];
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private readonly Action<IReadOnlyCollection<string>?> _changed;
    private HashSet<string>? _paths = [];
    private long _first;
    private bool _waiting, _disposed;

    // Throws when the folder cannot be watched.
    public RepositoryWatcher(string root, Action<IReadOnlyCollection<string>?> changed, RepositoryTarget? target = null)
    {
        _changed = changed;
        _timer = new(_ => Tell());
        try
        {
            Watch(root, true, name => name);
            if (!KeepsGitElsewhere(target)) return;
            // The objects are left out, so a large repository costs no more to watch than a small one.
            Watch(target!.GitDirectory, false, name => $".git/{name}");
            if (target.CommonDirectory != target.GitDirectory)
                Watch(target.CommonDirectory, false, name => name == "packed-refs" ? $".git/{name}" : null);
            var refs = Path.Combine(target.CommonDirectory, "refs");
            if (Directory.Exists(refs)) Watch(refs, true, name => $".git/refs/{name}");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Whether the Git directory is outside the working tree's own .git.
    public static bool KeepsGitElsewhere(RepositoryTarget? target) =>
        target != null && target.GitDirectory != Path.Combine(target.WorkTree, ".git");

    // Name turns a path in the folder into the one to report, or null to leave it out.
    private void Watch(string folder, bool inside, Func<string, string?> name)
    {
        void Report(string? path)
        {
            if (path != null && name(path) is { } reported) Add(reported);
        }

        var files = new FileSystemWatcher(folder) { IncludeSubdirectories = inside, InternalBufferSize = 64 * 1024 };
        _files.Add(files);
        // A folder is "changed" when what is in it is, which the file's own event already says.
        files.Changed += (_, e) =>
        {
            if (!Directory.Exists(e.FullPath)) Report(e.Name);
        };
        files.Created += (_, e) => Report(e.Name);
        files.Deleted += (_, e) => Report(e.Name);
        files.Renamed += (_, e) =>
        {
            Report(e.OldName);
            Report(e.Name);
        };
        files.Error += (_, _) => Lose();
        files.EnableRaisingEvents = true;
    }

    // The system dropped events, so anything can have changed.
    internal void Lose() => Add(null);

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
        foreach (var files in _files) files.Dispose();
        _timer.Dispose();
    }
}
