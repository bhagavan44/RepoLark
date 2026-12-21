using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class AppStateTests
{
    private static string Folder(string name) => Path.Combine(Path.GetTempPath(), "RepoLark-tests", name);

    [Fact]
    public void RemembersTrustedRepositoriesOnceAndKeepsPinsAndTheme()
    {
        var store = new Store
        {
            State = new() { Theme = ThemePreference.Dark, Repositories = [new(Folder("Orchard"), true, DateTimeOffset.UnixEpoch)] }
        };
        var state = new AppState(store);
        Assert.True(Assert.Single(state.Repositories).IsPinned);
        Assert.Equal(0, store.Saves);

        var status = new RepositoryStatus("main", "No upstream", []);
        state.Remember(state.Get(Folder("Orchard") + Path.DirectorySeparatorChar), status);
        var added = state.Get(Folder("Meadow"));
        Assert.False(state.IsTrusted(added));
        state.Remember(added, status);
        Assert.Equal(["Orchard", "Meadow"], state.Repositories.Select(r => r.Name));
        Assert.Same(status, state.Repositories[0].Status);

        var restored = new AppState(store);
        Assert.Equal(ThemePreference.Dark, restored.Theme);
        Assert.Equal([true, false], restored.Repositories.Select(r => r.IsPinned));
        Assert.All(restored.Repositories, r => Assert.True(r.LastUsed > DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public async Task RefreshReadsAFewAtATimeAndKeepsTheLastStatusOnFailure()
    {
        var store = new Store
        {
            State = new() { Repositories = [.. Enumerable.Range(0, 12).Select(i => new SavedRepository(Folder($"r{i}"), false, default))] }
        };
        var state = new AppState(store);
        var reader = new SummaryReader();
        await state.RefreshAsync(state.Repositories, reader, TestContext.Current.CancellationToken);
        Assert.Equal(12, reader.Calls);
        Assert.InRange(reader.MostAtOnce, 1, 4);
        Assert.All(state.Repositories, r => Assert.Equal(("GitHub", 2, null), (r.Remote, r.Status!.Ahead, r.Problem)));

        reader.Missing = "r3";
        await state.RefreshAsync(state.Repositories, reader, TestContext.Current.CancellationToken);
        var missing = Assert.Single(state.Repositories, r => r.Problem != null);
        Assert.Equal(("r3", "Folder not found", 2), (missing.Name, missing.Problem, missing.Status!.Ahead));
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void TabsFocusExistingRepositoriesCloseToTheLeftAndRestore()
    {
        var store = new Store();
        var shell = new ShellViewModel(new(store));
        var status = new RepositoryStatus("main", "No upstream", []);
        var tabs = new[] { "Orchard", "Meadow", "Grove" }.Select(name => shell.Open(Folder(name))).ToArray();
        Assert.Empty(store.State.OpenTabs); // Nothing is trusted yet.
        foreach (var tab in tabs[..2]) shell.State.Remember(tab.Item, status);
        shell.Save();
        Assert.Equal([Folder("Orchard"), Folder("Meadow")], store.State.OpenTabs);
        Assert.Null(store.State.ActiveTab);

        Assert.Same(tabs[0], shell.Open(Folder("Orchard")));
        Assert.Equal(4, shell.Tabs.Count);
        shell.Step(-1);
        Assert.Same(shell.Home, shell.ActiveTab);
        shell.Step(-1);
        Assert.Same(tabs[2], shell.ActiveTab);
        shell.Close(tabs[2]);
        Assert.Same(tabs[1], shell.ActiveTab);
        shell.Close(tabs[0]);
        Assert.Same(tabs[1], shell.ActiveTab);

        var restored = new ShellViewModel(new(store));
        restored.Restore();
        Assert.Equal("Meadow", Assert.IsType<RepositoryTab>(restored.ActiveTab).Item.Name);
        restored.Forget(((RepositoryTab)restored.ActiveTab).Item);
        Assert.Same(restored.Home, restored.ActiveTab);
        Assert.Empty(store.State.OpenTabs);
        Assert.Equal(["Orchard"], store.State.Repositories.Select(r => Path.GetFileName(r.Path)));
        Assert.False(restored.State.IsTrusted(restored.State.Get(Folder("Meadow"))));
    }

    [Fact]
    public void ReportsAFailedSave()
    {
        var state = new AppState(new Store { Fail = true });
        var failures = 0;
        state.SaveFailed += () => failures++;
        state.Theme = ThemePreference.Light;
        Assert.Equal(1, failures);
        Assert.Equal(ThemePreference.Light, state.Theme);
    }

    private sealed class SummaryReader : IRepositoryReader
    {
        private int _active;
        public int Calls;
        public int MostAtOnce;
        public string? Missing { get; set; }

        public async Task<RepositorySummary> SummaryAsync(Repository trustedRoot, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            var active = Interlocked.Increment(ref _active);
            lock (this) MostAtOnce = Math.Max(MostAtOnce, active);
            await Task.Delay(5, token);
            Interlocked.Decrement(ref _active);
            if (trustedRoot.Name == Missing) throw new DirectoryNotFoundException();
            return new(new("main", "origin/main  +2 -0", []) { Upstream = "origin/main", Ahead = 2, Behind = 0 }, "github.com", null);
        }

        public Task<string> WorkingDiffAsync(Repository r, FileChange f, bool s, CancellationToken t) => throw new NotSupportedException();
        public Task<RepositoryRefs> RefsAsync(Repository r, CancellationToken t) => throw new NotSupportedException();
        public Task<string> CommitDiffAsync(Repository r, Commit c, FileChange f, CancellationToken t, string? b = null) => throw new NotSupportedException();
        public Task<IReadOnlyList<FileChange>> CommitFilesAsync(Repository r, Commit c, CancellationToken t, string? b = null) => throw new NotSupportedException();
        public Task<HistoryPage> HistoryAsync(Repository r, string h, int s, CancellationToken t) => throw new NotSupportedException();
        public Task<RepositoryStatus> ReadAsync(Repository r, CancellationToken t) => throw new NotSupportedException();
    }
}

internal sealed class Store : IWorkspaceStore
{
    public WorkspaceState State { get; set; } = new();
    public int Saves { get; private set; }
    public bool Fail { get; set; }
    public WorkspaceState Load() => State;

    public Task SaveAsync(WorkspaceState state)
    {
        if (Fail) return Task.FromException(new IOException());
        State = state;
        Saves++;
        return Task.CompletedTask;
    }
}
