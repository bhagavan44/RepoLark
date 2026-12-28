using Microsoft.Data.Sqlite;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class FetchTimeStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-fetches-");
    private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeSeconds(1_760_000_000);
    private string Database => Path.Combine(_root.FullName, "workspace.db");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _root.Delete(true);

    private Task<SqliteWorkspaceStore> Open() => SqliteWorkspaceStore.OpenAsync(Database, Token);

    private async Task<object?> Run(string sql)
    {
        await using var db = new SqliteConnection($"Data Source={Database};Pooling=False");
        await db.OpenAsync(Token);
        await using var command = db.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(Token);
    }

    [Fact]
    public async Task TheShippedWorkspaceGainsFetchTimesAndKeepsWhatItHad()
    {
        var path = Path.Combine(_root.FullName, "one");
        // Version 3 as released.
        await Run($$"""
            CREATE TABLE worktrees(position INTEGER PRIMARY KEY, path TEXT UNIQUE NOT NULL,
                pinned INTEGER NOT NULL, last_used TEXT NOT NULL, from_folder INTEGER NOT NULL,
                root TEXT, git_dir TEXT, common_dir TEXT, grp TEXT);
            CREATE TABLE paths(kind TEXT, position INTEGER, path TEXT NOT NULL, PRIMARY KEY(kind,position));
            CREATE TABLE preferences(id INTEGER PRIMARY KEY CHECK(id=1), value TEXT NOT NULL);
            CREATE TABLE summaries(path TEXT PRIMARY KEY, checked_at INTEGER NOT NULL);
            CREATE TABLE drafts(root TEXT, git_dir TEXT, common_dir TEXT, created INTEGER,
                revision TEXT NOT NULL, summary TEXT, description TEXT, kind TEXT NOT NULL,
                PRIMARY KEY(root,git_dir,common_dir,created));
            INSERT INTO worktrees VALUES(0,'{{path}}',1,'2025-09-01T12:00:00.0000000+00:00',0,NULL,NULL,NULL,'Work');
            INSERT INTO preferences VALUES(1,'{}');
            INSERT INTO summaries VALUES('{{path}}',1756728000);
            PRAGMA user_version=3;
            """);
        for (var i = 0; i < 2; i++)
        {
            var store = await Open();
            var saved = Assert.Single(store.Load().Repositories);
            Assert.Equal((path, true, "Work", DateTimeOffset.FromUnixTimeSeconds(1756728000)),
                (saved.Path, saved.Pinned, saved.Group, saved.CheckedAt!.Value));
            Assert.Equal(i, store.FetchTimes.Count);
            await store.SaveFetchTimeAsync(new("common", 7, "origin", At));
        }
        Assert.Equal((long)OldWorkspaces.Current, await Run("PRAGMA user_version"));
    }

    [Fact]
    public async Task EachRemoteKeepsItsOwnTimeApartFromTheStatus()
    {
        var store = await Open();
        await store.SaveFetchTimeAsync(new("common", 7, "origin", At));
        await store.SaveFetchTimeAsync(new("common", 7, "fork", At.AddHours(1)));
        await store.SaveFetchTimeAsync(new("common", 7, "origin", At.AddHours(2)));
        await store.ClearSummariesAsync();
        await store.SaveAsync(new WorkspaceState());
        store = await Open();
        Assert.Equal([new("common", 7, "fork", At.AddHours(1)), new("common", 7, "origin", At.AddHours(2))],
            store.FetchTimes.OrderBy(time => time.Remote));

        await store.MoveFetchTimesAsync("common", "moved", 8); // Another directory that happens to be there now.
        await store.MoveFetchTimesAsync("common", "elsewhere", 7);
        Assert.All((await Open()).FetchTimes, time => Assert.Equal("elsewhere", time.CommonDirectory));
        // A repository made again at the same path starts afresh.
        await store.SaveFetchTimeAsync(new("elsewhere", 9, "origin", At));
        Assert.Equal(9, Assert.Single((await Open()).FetchTimes).Created);
        await store.ForgetFetchTimesAsync("elsewhere");
        Assert.Empty((await Open()).FetchTimes);
    }

    [Fact]
    public async Task DamagedFetchTimesNeverBlockStartup()
    {
        await Open();
        await Run("DROP TABLE fetches; CREATE TABLE fetches(broken TEXT);");
        Assert.Empty((await Open()).FetchTimes);
    }
}
