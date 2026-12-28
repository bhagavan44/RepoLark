using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class SqliteWorkspaceTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-workspace-");
    private string Database => Path.Combine(_root.FullName, "workspace.db");
    private string Legacy => Path.Combine(_root.FullName, "workspace.json");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _root.Delete(true);

    [Fact]
    public async Task ImportIsAtomicAndNeverRestoresForgottenTrust()
    {
        var a = Path.Combine(_root.FullName, "one");
        var b = Path.Combine(_root.FullName, "two");
        var time = new DateTimeOffset(2025, 9, 1, 12, 0, 0, TimeSpan.FromHours(5.5));
        var state = new WorkspaceState
        {
            Repositories = [new(a, true, time, Target: new(a, a + ".git", b)), new(b, false, time, true)],
            Folders = [_root.FullName], Excluded = [b + "-excluded"], OpenTabs = [b, a], ActiveTab = a
        };
        await new JsonWorkspaceStore(Legacy).SaveAsync(state);
        var original = await File.ReadAllBytesAsync(Legacy, Token);
        var preferences = new AppSettings { Theme = ThemePreference.Dark, FilesAsTree = true, TabWidth = 4 };
        await new JsonSettingsStore(Path.Combine(_root.FullName, "settings.json")).SaveAsync(preferences);
        await Assert.ThrowsAsync<IOException>(() =>
            SqliteWorkspaceStore.OpenAsync(Database, () => throw new IOException("interrupted"), Token));
        for (var i = 0; i < 2; i++)
        {
            var opened = await SqliteWorkspaceStore.OpenAsync(Database, Token);
            var saved = opened.Load();
            Assert.Equal(state.Repositories.ToArray(), saved.Repositories.ToArray());
            Assert.Equal(state.OpenTabs.ToArray(), saved.OpenTabs.ToArray());
            Assert.Equal(state.ActiveTab, saved.ActiveTab);
            Assert.Equal(state.Folders.ToArray(), saved.Folders.ToArray());
            Assert.Equal(state.Excluded.ToArray(), saved.Excluded.ToArray());
            Assert.Equal(preferences, ((ISettingsStore)opened).Load());
            await opened.RecordChecksAsync([a, b]);
            await opened.ClearSummariesAsync();
        }
        var current = await SqliteWorkspaceStore.OpenAsync(Database, Token);
        await current.SaveAsync(new WorkspaceState());
        Assert.Empty((await SqliteWorkspaceStore.OpenAsync(Database, Token)).Load().Repositories);
        Assert.Equal(original, await File.ReadAllBytesAsync(Legacy, Token));
    }

    [Fact]
    public async Task SettingsFromAnOlderWorkspaceAndTheLastSaveSurvive()
    {
        await File.WriteAllTextAsync(Legacy, """{"Theme":"Dark","FilesAsTree":true,"Repositories":[{"Path":"relative"}]}""", Token);
        var store = await SqliteWorkspaceStore.OpenAsync(Database, Token);
        Assert.Empty(store.Load().Repositories);
        Assert.True(((ISettingsStore)store).Load().FilesAsTree);
        Assert.Equal(ThemePreference.Dark, ((ISettingsStore)store).Load().Theme);
        var saves = Enumerable.Range(1, 10).Select(i => store.SaveAsync(new WorkspaceState
        {
            ActiveTab = Path.Combine(_root.FullName, i.ToString())
        }));
        await Task.WhenAll(saves);
        Assert.Equal(Path.Combine(_root.FullName, "10"), (await SqliteWorkspaceStore.OpenAsync(Database, Token)).Load().ActiveTab);
    }

    [Fact]
    public async Task InvalidSummaryCacheCanBeRebuiltWithoutChangingTrust()
    {
        var store = await SqliteWorkspaceStore.OpenAsync(Database, Token);
        await using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            await db.OpenAsync(Token);
            await using var command = db.CreateCommand();
            command.CommandText = "DROP TABLE summaries; CREATE TABLE summaries(broken TEXT);";
            await command.ExecuteNonQueryAsync(Token);
        }
        await Assert.ThrowsAsync<IOException>(() => store.RecordChecksAsync([_root.FullName]));
        await store.SaveAsync(new WorkspaceState { Folders = [_root.FullName] });
        await store.ClearSummariesAsync();
        await store.RecordChecksAsync([_root.FullName]);
        Assert.Equal([_root.FullName], (await SqliteWorkspaceStore.OpenAsync(Database, Token)).Load().Folders);
    }

    [Fact]
    public async Task AnEarlierWorkspaceGainsGroupsAndKeepsItsRepositoriesAndCheckTimes()
    {
        var path = Path.Combine(_root.FullName, "one");
        var store = await SqliteWorkspaceStore.OpenAsync(Database, Token);
        await store.SaveAsync(new WorkspaceState { Repositories = [new(path, true, DateTimeOffset.UnixEpoch)] });
        await store.RecordChecksAsync([path]);
        await using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            await db.OpenAsync(Token);
            await using var command = db.CreateCommand();
            command.CommandText = "ALTER TABLE worktrees DROP COLUMN display_name; ALTER TABLE worktrees DROP COLUMN grp; PRAGMA user_version=2;";
            await command.ExecuteNonQueryAsync(Token);
        }
        store = await SqliteWorkspaceStore.OpenAsync(Database, Token);
        var saved = Assert.Single(store.Load().Repositories);
        Assert.Equal((path, true, null), (saved.Path, saved.Pinned, saved.Group));
        Assert.NotNull(saved.CheckedAt);
        await store.SaveAsync(new WorkspaceState { Repositories = [saved with { Group = "Work" }] });
        saved = Assert.Single((await SqliteWorkspaceStore.OpenAsync(Database, Token)).Load().Repositories);
        Assert.Equal("Work", saved.Group);
        Assert.NotNull(saved.CheckedAt);
    }

    [Fact]
    public async Task ADraftFollowsOnlyTheSameGitDirectory()
    {
        var store = await SqliteWorkspaceStore.OpenAsync(Database, Token);
        var before = new RepositoryTarget("old", "old/.git", "old/.git");
        var after = new RepositoryTarget("new", "new/.git", "new/.git");
        var draft = new CommitDraft(Guid.NewGuid(), "Keep me", null, "feat");
        await store.SaveDraftAsync(new(before, 7), draft);
        await store.MoveDraftAsync(before, new(after, 8)); // Another directory that happens to be there now.
        Assert.Null(await store.ReadDraftAsync(new(after, 8)));
        Assert.Equal(draft, await store.ReadDraftAsync(new(before, 7)));
        await store.MoveDraftAsync(before, new(after, 7));
        Assert.Equal(draft, await store.ReadDraftAsync(new(after, 7)));
        Assert.Null(await store.ReadDraftAsync(new(before, 7)));
    }

    [Fact]
    public async Task DamagedDatabaseDoesNotReimportOldTrustOrOverwriteTheFile()
    {
        await File.WriteAllTextAsync(Database, "broken database", Token);
        await new JsonWorkspaceStore(Legacy).SaveAsync(new() { Folders = [_root.FullName] });
        await Assert.ThrowsAsync<IOException>(() => SqliteWorkspaceStore.OpenAsync(Database, Token));
        Assert.Equal("broken database", await File.ReadAllTextAsync(Database, Token));
    }
}
