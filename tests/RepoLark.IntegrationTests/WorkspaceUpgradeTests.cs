using System.Text.Json;
using Microsoft.Data.Sqlite;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

// What earlier versions saved, read by this one, whatever goes wrong on the way.
public abstract class OldWorkspaceTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-upgrade-");
    private protected string Folder { get; }
    private protected RepositoryTarget Trusted { get; }

    protected OldWorkspaceTests()
    {
        Folder = Directory.CreateDirectory(Path.Combine(_root.FullName, "data")).FullName;
        var repository = Path.Combine(_root.FullName, "orchard");
        Repository(Path.Combine(repository, ".git"));
        Trusted = RepositoryInspector.Locate(repository)!;
    }

    public void Dispose()
    {
        _root.Delete(recursive: true);
        GC.SuppressFinalize(this);
    }

    private protected static CancellationToken Token => TestContext.Current.CancellationToken;
    private protected string Database => At("workspace.db");
    private protected string Copy => At("workspace.before-upgrade.db");
    private protected string At(string name) => Path.Combine(Folder, name);

    // As much of a repository as it takes to see where a folder leads.
    private protected static void Repository(string git)
    {
        foreach (var folder in new[] { "objects", "refs" }) Directory.CreateDirectory(Path.Combine(git, folder));
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/main\n");
    }

    private protected void Write(int version) => OldWorkspaces.Write(version, Folder, Trusted);

    private protected Task<SqliteWorkspaceStore> OpenAsync(Action<string>? writing = null, Action<SqliteConnection>? opened = null) =>
        SqliteWorkspaceStore.OpenAsync(Database, new SqliteWorkspaceStore.OpenHooks(opened, writing), Token);

    private protected static async Task<WorkspaceFailure> FailureAsync(Func<Task> open) =>
        Assert.IsType<WorkspaceFailure>((await Assert.ThrowsAsync<IOException>(open)).InnerException);

    private protected static async Task<WorkspaceProblem> FailsAsync(Func<Task> open) => (await FailureAsync(open)).Problem;

    private protected Dictionary<string, string> Files() => Directory.GetFiles(Folder)
        .ToDictionary(file => Path.GetFileName(file), file => Convert.ToHexString(File.ReadAllBytes(file)));

    // The files that were there are as they were. There can be more now.
    private protected void Unchanged(Dictionary<string, string> before)
    {
        var after = Files();
        foreach (var (name, content) in before) Assert.Equal(content, after[name]);
    }

    // Nothing is lost, and nothing is trusted that was not.
    private protected async Task CheckAsync(SqliteWorkspaceStore store, int version)
    {
        Assert.Equal(JsonSerializer.Serialize(OldWorkspaces.State(version, Folder, Trusted)), JsonSerializer.Serialize(store.Load()));
        Assert.Equal(OldWorkspaces.Settings, ((ISettingsStore)store).Load());
        Assert.Equal(version >= 2 ? OldWorkspaces.Draft : null, await store.ReadDraftAsync(OldWorkspaces.Key(Trusted)));
        Assert.Equal(version >= 4 ? OldWorkspaces.Remotes : [], store.FetchTimes.Select(time => time.Remote).Order());
        Assert.Equal(OldWorkspaces.Current, OldWorkspaces.Ask(Database, "PRAGMA user_version"));
    }
}

public sealed class WorkspaceUpgradeTests : OldWorkspaceTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task EveryVersionIsReadInFullAndASecondTimeTheSame(int version)
    {
        Write(version);
        var before = Files();
        for (var i = 0; i < 2; i++) await CheckAsync(await OpenAsync(), version);

        // The files from before the database stay, and so does a copy of a database as it was.
        if (version == 0) Unchanged(before);
        Assert.Equal(version is > 0 and < OldWorkspaces.Current, File.Exists(Copy));
        if (File.Exists(Copy))
        {
            Assert.Equal(version, OldWorkspaces.Ask(Copy, "PRAGMA user_version"));
            Assert.Equal(["workspace.before-upgrade.db", "workspace.db"], Files().Keys.Order());
            // It can be put back.
            File.Move(Copy, Database, overwrite: true);
            await CheckAsync(await OpenAsync(), version);
        }

        // It is trusted for where it led then, and not for what takes its place.
        var target = (await OpenAsync()).Load().Repositories[0].Target;
        RepositoryInspector.Require(Trusted.WorkTree, target);
        var other = At("other");
        Repository(other);
        Directory.Delete(Trusted.GitDirectory, recursive: true);
        File.WriteAllText(Trusted.GitDirectory, $"gitdir: {other}\n");
        Assert.Throws<RepositoryRefusedException>(() => RepositoryInspector.Require(Trusted.WorkTree, target));
    }

    // Not known to any of them, so it is off, and stays on once it was chosen.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task TheSplitViewIsRememberedAfterAnUpgrade(int version)
    {
        Write(version);
        var store = await OpenAsync();
        Assert.False(((ISettingsStore)store).Load().SplitDiffs);
        var chosen = OldWorkspaces.Settings with { SplitDiffs = true };
        await ((ISettingsStore)store).SaveAsync(chosen);
        await store.FlushAsync();
        Assert.Equal(chosen, ((ISettingsStore)await OpenAsync()).Load());
    }

    // workspace.json of 2e14a44, and of 6de99a6 with the repositories of f089220 and the tabs of ae18746.
    [Theory]
    [InlineData("""{"Theme":"Dark"}""", false)]
    [InlineData("""{"Theme":"Dark","FilesAsTree":true,"Repositories":[{"Path":PATH,"Pinned":true,"LastUsed":"2025-09-01T12:00:00+05:30"}],"OpenTabs":[PATH],"ActiveTab":PATH}""", true)]
    public async Task TheFirstFilesHeldTheThemeToo(string text, bool repositories)
    {
        await File.WriteAllTextAsync(At("workspace.json"), text.Replace("PATH", JsonSerializer.Serialize(Trusted.WorkTree)), Token);
        string[] paths = repositories ? [Trusted.WorkTree] : [];
        for (var i = 0; i < 2; i++)
        {
            var store = await OpenAsync();
            var settings = ((ISettingsStore)store).Load();
            Assert.Equal((ThemePreference.Dark, repositories), (settings.Theme, settings.FilesAsTree));
            Assert.Equal(paths, store.Load().Repositories.Where(r => r.Pinned).Select(r => r.Path));
            Assert.Equal(paths, store.Load().OpenTabs);
            Assert.Equal(paths.FirstOrDefault(), store.Load().ActiveTab);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task AFailureBeforeAnyStatementChangesNothing(int version)
    {
        Write(version);
        var before = Files();
        var stopped = 0;
        for (var done = false; !done;)
        {
            var seen = 0;
            try
            {
                await OpenAsync(_ =>
                {
                    if (seen++ == stopped) throw new IOException("Interrupted.");
                });
                done = true;
            }
            catch (IOException ex) when (ex.Message == "Interrupted.")
            {
                stopped++;
                Unchanged(before);
                if (version == 0) Assert.Equal("", Files()["workspace.db"]);
            }
        }
        Assert.InRange(stopped, 2, 100);
        await CheckAsync(await OpenAsync(), version);
    }

    // Killed before the last statement, with nobody left to take the others back.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task AnUpgradeKilledPartWayIsDoneAgainInFull(int version)
    {
        Write(version);
        var statements = 0;
        var trial = Directory.CreateDirectory(At("trial")).FullName;
        OldWorkspaces.Write(version, trial, Trusted);
        await SqliteWorkspaceStore.OpenAsync(Path.Combine(trial, "workspace.db"), new SqliteWorkspaceStore.OpenHooks(Writing: _ => statements++), Token);

        var mark = At("reached");
        using (var app = CrashedApp.Start("upgrade", Database, mark, statements.ToString()))
        {
            await app.ReachedAsync(mark, Token);
            await app.KillAsync(everything: true, Token);
        }
        // The first import is long enough for part of it to have reached the file, with the way back beside it.
        if (version == 0) Assert.True(new FileInfo(Database + "-journal").Length > 0 && new FileInfo(Database).Length > 0);
        await CheckAsync(await OpenAsync(), version);
        Assert.False(File.Exists(Database + "-journal"));
        if (version > 0) Assert.Equal(version, OldWorkspaces.Ask(Copy, "PRAGMA user_version"));
    }
}
