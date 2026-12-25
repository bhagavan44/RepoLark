using RepoLark.Core;

namespace RepoLark.Infrastructure;

public sealed partial class SqliteWorkspaceStore : IFetchTimeStore
{
    // Kept apart from the check times in summaries: reading a repository says nothing about its remotes.
    private const string CreateFetches = """
        CREATE TABLE IF NOT EXISTS fetches(common_dir TEXT, created INTEGER, remote TEXT, fetched_at INTEGER NOT NULL,
            PRIMARY KEY(common_dir,created,remote));
        PRAGMA user_version=4;
        """;

    public IReadOnlyList<FetchTime> FetchTimes { get; private set; } = [];

    // Like the check times, a damaged table never blocks startup. Null when it is.
    private static IReadOnlyList<FetchTime>? ReadFetches(Session tx)
    {
        try
        {
            return tx.Query("SELECT common_dir,created,remote,fetched_at FROM fetches",
                r => new FetchTime(r.GetString(0), r.GetInt64(1), r.GetString(2), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(3))));
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidCastException
            or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    public Task SaveFetchTimeAsync(FetchTime time) => Enqueue(tx =>
    {
        // Another directory was there before.
        tx.Execute("DELETE FROM fetches WHERE common_dir=$0 AND created<>$1", time.CommonDirectory, time.Created);
        tx.Execute("INSERT OR REPLACE INTO fetches VALUES($0,$1,$2,$3)", time.CommonDirectory, time.Created, time.Remote,
            time.At.ToUnixTimeSeconds());
    });

    public Task MoveFetchTimesAsync(string from, string to, long created) => Enqueue(tx =>
        tx.Execute("UPDATE OR IGNORE fetches SET common_dir=$1 WHERE common_dir=$0 AND created=$2", from, to, created));

    public Task ForgetFetchTimesAsync(string commonDirectory) => Enqueue(tx =>
        tx.Execute("DELETE FROM fetches WHERE common_dir=$0", commonDirectory));

    public Task ForgetFetchTimeAsync(string commonDirectory, string remote) => Enqueue(tx =>
        tx.Execute("DELETE FROM fetches WHERE common_dir=$0 AND remote=$1", commonDirectory, remote));
}
