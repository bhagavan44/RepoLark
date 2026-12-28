using System.Text.Json;
using Microsoft.Data.Sqlite;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class WorkspaceFailureTests : OldWorkspaceTests
{
    // An old list of trusted folders, which must never come back by itself.
    private void WriteOldTrust() => File.WriteAllText(At("workspace.json"), JsonSerializer.Serialize(new { Folders = new[] { Path.GetTempPath() } }));

    // No file can grow. SQLite does not go below what there is.
    private static void Full(SqliteConnection db) => db.Run("PRAGMA max_page_count=1");

    [Fact]
    public async Task ANewerVersionIsRefusedAndNotTouched()
    {
        Write(OldWorkspaces.Current);
        WriteOldTrust();
        OldWorkspaces.Change(Database, "CREATE TABLE later(x); PRAGMA user_version=6;");
        var before = Files();
        for (var i = 0; i < 2; i++) Assert.Equal(WorkspaceProblem.Newer, await FailsAsync(() => OpenAsync()));
        Assert.Equal(before, Files());
    }

    // The settings can hold more without a new version of the database.
    [Fact]
    public async Task SettingsThisVersionDoesNotKnowStay()
    {
        Write(OldWorkspaces.Current);
        OldWorkspaces.Change(Database, "UPDATE preferences SET value=json_set(value,'$.SomethingLater','kept')");
        await (await OpenAsync()).SaveAsync(OldWorkspaces.Settings with { Theme = ThemePreference.Light });
        Assert.Equal(1, OldWorkspaces.Ask(Database, "SELECT json_extract(value,'$.SomethingLater')='kept' FROM preferences"));
        Assert.Equal(ThemePreference.Light, ((ISettingsStore)await OpenAsync()).Load().Theme);
    }

    [Theory]
    [InlineData("DROP TABLE summaries")]
    [InlineData("DROP TABLE summaries; CREATE TABLE summaries(broken TEXT)")]
    [InlineData("DROP TABLE fetches")]
    [InlineData("DROP TABLE fetches; CREATE TABLE fetches(broken TEXT)")]
    public async Task ADamagedCacheIsStartedAgainAndNothingElseChanges(string damage)
    {
        Write(OldWorkspaces.Current);
        OldWorkspaces.Change(Database, damage);
        var store = await OpenAsync();
        await store.RecordChecksAsync([Trusted.WorkTree]);
        foreach (var remote in OldWorkspaces.Remotes)
            await store.SaveFetchTimeAsync(new(Trusted.CommonDirectory, 7, remote, DateTimeOffset.UnixEpoch));
        store = await OpenAsync();
        Assert.NotNull(store.Load().Repositories[0].CheckedAt);
        await Same(store);
    }

    // Everything but the times in the caches.
    private async Task Same(SqliteWorkspaceStore store)
    {
        static WorkspaceState Trust(WorkspaceState state) => state with { Repositories = state.Repositories.Select(r => r with { CheckedAt = null }).ToArray() };
        Assert.Equal(JsonSerializer.Serialize(Trust(OldWorkspaces.State(OldWorkspaces.Current, Folder, Trusted))), JsonSerializer.Serialize(Trust(store.Load())));
        Assert.Equal(OldWorkspaces.Settings, ((ISettingsStore)store).Load());
        Assert.Equal(OldWorkspaces.Draft, await store.ReadDraftAsync(OldWorkspaces.Key(Trusted)));
    }

    [Theory]
    [InlineData("summaries", true)]
    [InlineData("fetches", true)]
    [InlineData("worktrees", false)]
    [InlineData("paths", false)]
    [InlineData("preferences", false)]
    public async Task ADamagedPageStopsTheWorkspaceOnlyWhereItCannotBeReadAgain(string table, bool opens)
    {
        Write(OldWorkspaces.Current);
        WriteOldTrust();
        var page = OldWorkspaces.Ask(Database, $"SELECT rootpage FROM sqlite_master WHERE name='{table}'");
        var size = OldWorkspaces.Ask(Database, "PRAGMA page_size");
        using (var file = File.OpenWrite(Database))
        {
            file.Position = (page - 1) * size;
            file.Write(new byte[size].Select(_ => (byte)'?').ToArray());
        }
        var before = Files();
        if (opens)
        {
            for (var i = 0; i < 2; i++) await Same(await OpenAsync());
            return;
        }
        Assert.Equal(WorkspaceProblem.Damaged, await FailsAsync(() => OpenAsync()));
        Assert.Equal(before, Files());
    }

    [Theory]
    [InlineData("workspace.json")]
    [InlineData("settings.json")]
    public async Task ADamagedFileFromBeforeTheDatabaseIsNamedAndKept(string name)
    {
        Write(0);
        var whole = await File.ReadAllTextAsync(At(name), Token);
        await File.WriteAllTextAsync(At(name), whole[..^20], Token);
        var before = Files();
        var failure = await FailureAsync(() => OpenAsync());
        Assert.Equal((WorkspaceProblem.Damaged, At(name)), (failure.Problem, failure.File));
        Unchanged(before);
        await File.WriteAllTextAsync(At(name), whole, Token);
        await CheckAsync(await OpenAsync(), 0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task AFullDiskStopsAnUpgradeAndLosesNothing(int version)
    {
        Write(version);
        var before = Files();
        Assert.Equal(WorkspaceProblem.DiskFull, await FailsAsync(() => OpenAsync(opened: Full)));
        Unchanged(before);
        await CheckAsync(await OpenAsync(), version);
    }

    [Fact]
    public async Task AFullDiskStopsASaveAndKeepsTheLastOne()
    {
        Write(OldWorkspaces.Current);
        var full = false;
        var store = await OpenAsync(opened: db =>
        {
            if (full) Full(db);
        });
        full = true;
        var more = Enumerable.Range(0, 200).Select(i => At($"more-{i}-{new string('y', 100)}")).ToArray();
        Assert.Equal(WorkspaceProblem.DiskFull, await FailsAsync(() => store.SaveAsync(new WorkspaceState { Folders = more })));
        await CheckAsync(await OpenAsync(), OldWorkspaces.Current);
        full = false;
        await store.SaveAsync(new WorkspaceState { Folders = more });
        Assert.Equal(more, (await OpenAsync()).Load().Folders);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutTheRightToWriteNothingIsChanged(bool folder)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses Unix file modes.");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Root writes anywhere.");
        if (OperatingSystem.IsWindows()) return;
        Write(3);
        var before = Files();
        if (folder) File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        else File.SetUnixFileMode(Database, UnixFileMode.UserRead);
        try
        {
            Assert.Equal(WorkspaceProblem.NoAccess, await FailsAsync(() => OpenAsync()));
        }
        finally
        {
            File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(Database, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        Unchanged(before);
        await CheckAsync(await OpenAsync(), 3);
    }

    [Fact]
    public async Task SomethingThatCannotBeOpenedIsSaidToBeOutOfReach()
    {
        Directory.CreateDirectory(Database);
        Assert.Equal(WorkspaceProblem.NoAccess, await FailsAsync(() => OpenAsync()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task SeveralStartingAtOnceUpgradeOnce(int version)
    {
        Write(version);
        foreach (var store in await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => OpenAsync()))) await CheckAsync(store, version);
    }

    [Fact]
    public async Task ADatabaseInUseIsSaidToBeLocked()
    {
        Write(3);
        var before = Files()["workspace.db"];
        using (var db = OldWorkspaces.Open(Database))
        using (db.BeginTransaction())
            Assert.Equal(WorkspaceProblem.Locked, await FailsAsync(() => OpenAsync()));
        Assert.Equal(before, Files()["workspace.db"]);
        await CheckAsync(await OpenAsync(), 3);
    }

    [Fact]
    public async Task WorkflowsThatCouldNotBeReadAreNotReplaced()
    {
        var file = At("workflows.json");
        await new JsonWorkflowStore(file).SaveAsync([new("w1", "Ours", [new("s1", "main", 0)])]);
        var before = Files();
        var store = new JsonWorkflowStore(file);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Empty(store.Load());
        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync([]));
        Assert.Equal(before, Files());
        Assert.Single(store.Load());
        await store.SaveAsync([]);
        Assert.Empty(store.Load());
    }
}
