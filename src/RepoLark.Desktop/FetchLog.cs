using RepoLark.Core;

namespace RepoLark.Desktop;

// When each remote of each repository was last fetched, shared by linked worktrees and kept between launches.
internal sealed class FetchLog
{
    private static readonly StringComparer Paths =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly IFetchTimeStore? _store;
    private readonly Action<Task> _guard;
    private readonly Dictionary<string, Dictionary<string, FetchTime>> _times = new(Paths);

    // The guard says when something could not be saved.
    public FetchLog(IFetchTimeStore? store, Action<Task> guard)
    {
        (_store, _guard) = (store, guard);
        foreach (var time in store?.FetchTimes ?? []) Set(time);
    }

    private void Set(FetchTime time)
    {
        if (!_times.TryGetValue(time.CommonDirectory, out var remotes))
            _times.Add(time.CommonDirectory, remotes = new(StringComparer.Ordinal));
        remotes[time.Remote] = time;
    }

    private static string Key(RepositoryItem item) => item.Target?.CommonDirectory ?? item.Path;

    private static long Created(string directory) =>
        new DirectoryInfo(directory) is { Exists: true } info ? info.CreationTimeUtc.Ticks : 0;

    private IEnumerable<FetchTime> All(RepositoryItem item)
    {
        if (!_times.TryGetValue(Key(item), out var remotes)) return [];
        var created = Created(Key(item));
        return remotes.Values.Where(time => time.Created == created);
    }

    public DateTimeOffset? Of(RepositoryItem item, string remote) => All(item).FirstOrDefault(time => time.Remote == remote)?.At;

    public DateTimeOffset? Latest(RepositoryItem item) => All(item).Max(time => (DateTimeOffset?)time.At);

    // Call only after the fetch has succeeded.
    public void Note(RepositoryItem item, string remote)
    {
        var time = new FetchTime(Key(item), Created(Key(item)), remote, DateTimeOffset.Now);
        Set(time);
        // Without a target, the repository is not saved either.
        if (_store != null && item.Target != null) _guard(_store.SaveFetchTimeAsync(time));
    }

    public void Move(RepositoryTarget from, RepositoryTarget to)
    {
        if (Paths.Equals(from.CommonDirectory, to.CommonDirectory)) return;
        var created = Created(to.CommonDirectory);
        if (_times.TryGetValue(from.CommonDirectory, out var remotes))
            foreach (var time in remotes.Values.Where(time => time.Created == created).ToArray())
                Set(time with { CommonDirectory = to.CommonDirectory });
        if (_store != null) _guard(_store.MoveFetchTimesAsync(from.CommonDirectory, to.CommonDirectory, created));
    }

    public void Forget(RepositoryTarget target)
    {
        _times.Remove(target.CommonDirectory);
        if (_store != null) _guard(_store.ForgetFetchTimesAsync(target.CommonDirectory));
    }
}
