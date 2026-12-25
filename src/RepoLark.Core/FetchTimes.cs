namespace RepoLark.Core;

// When a remote was last fetched without an error. Linked worktrees share what a fetch brings in, so it belongs to
// their common Git directory. Created tells that directory from another one made later at the same path.
public sealed record FetchTime(string CommonDirectory, long Created, string Remote, DateTimeOffset At);

public interface IFetchTimeStore
{
    // What was saved when the app started.
    IReadOnlyList<FetchTime> FetchTimes { get; }
    Task SaveFetchTimeAsync(FetchTime time);
    // Follows a repository that was moved. Nothing changes when to is another directory than from was.
    Task MoveFetchTimesAsync(string from, string to, long created);
    Task ForgetFetchTimesAsync(string commonDirectory);
    // One remote was removed, or now has another name or address.
    Task ForgetFetchTimeAsync(string commonDirectory, string remote);
}
