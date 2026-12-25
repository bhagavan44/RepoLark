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
    public void Note(RepositoryItem item, string remote) => Save(item, remote, DateTimeOffset.Now);

    private void Save(RepositoryItem item, string remote, DateTimeOffset at)
    {
        var time = new FetchTime(Key(item), Created(Key(item)), remote, at);
        Set(time);
        // Without a target, the repository is not saved either.
        if (_store != null && item.Target != null) _guard(_store.SaveFetchTimeAsync(time));
    }

    // When a remote was last removed or given another address, in this session. FETCH_HEAD can be older.
    private readonly Dictionary<string, DateTimeOffset> _forgotten = new(Paths);

    public DateTimeOffset? ForgottenAt(RepositoryItem item) => _forgotten.TryGetValue(Key(item), out var at) ? at : null;

    public void Forget(RepositoryItem item, string remote)
    {
        _forgotten[Key(item)] = DateTimeOffset.Now;
        Drop(item, remote);
    }

    private void Drop(RepositoryItem item, string remote)
    {
        if (_times.TryGetValue(Key(item), out var remotes)) remotes.Remove(remote);
        if (_store != null && item.Target != null) _guard(_store.ForgetFetchTimeAsync(Key(item), remote));
    }

    // Another name for the same place. The time is read before Git changes the repository, which can make it look new.
    public void Rename(RepositoryItem item, string from, string to, DateTimeOffset? at)
    {
        Drop(item, to);
        Drop(item, from);
        if (at is { } time) Save(item, to, time);
    }

    // The address that was fetched then is back.
    public void Restore(RepositoryItem item, string remote, DateTimeOffset? at)
    {
        _forgotten.Remove(Key(item));
        Drop(item, remote);
        if (at is { } time) Save(item, remote, time);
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
