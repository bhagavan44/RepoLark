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
            State = new() { Repositories = [new(Folder("Orchard"), true, DateTimeOffset.UnixEpoch)] }
        };
        var settings = new SettingsStore { State = new() { Theme = ThemePreference.Dark } };
        var state = new AppState(store, settings);
        Assert.True(Assert.Single(state.Repositories).IsPinned);
        Assert.Equal(0, store.Saves);

        var status = new RepositoryStatus("main", "No upstream", []);
        state.Remember(state.Get(Folder("Orchard") + Path.DirectorySeparatorChar), status);
        var added = state.Get(Folder("Meadow"));
        Assert.False(state.IsTrusted(added));
        state.Remember(added, status);
        Assert.Equal(["Orchard", "Meadow"], state.Repositories.Select(r => r.Name));
        Assert.Same(status, state.Repositories[0].Status);

        var restored = new AppState(store, settings);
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
        Assert.Equal("Folder not found", missing.ProblemTip);

        // Git's words take the tooltip while the row keeps the short text.
        reader.Missing = null;
        reader.Broken = "r3";
        await state.RefreshAsync(state.Repositories, reader, TestContext.Current.CancellationToken);
        Assert.Equal(("Cannot read status", "fatal: bad config"), (missing.Problem, missing.ProblemTip));
        reader.Broken = null;
        await state.RefreshAsync(state.Repositories, reader, TestContext.Current.CancellationToken);
        Assert.Equal((null, null, null), (missing.Problem, missing.ProblemDetail, missing.ProblemTip));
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
    public void RepositoryListSearchesFiltersAndCounts()
    {
        var state = new AppState(new Store
        {
            State = new()
            {
                Repositories = [new(Folder("orchard"), false, default), new(Folder("Meadow"), false, default), new(Folder("Zinnia"), true, default)]
            }
        });
        var list = new RepositoryListViewModel(state);
        string[] Names() => list.Items.Select(r => r.Name).ToArray();
        int[] Counts() => list.Filters.Select(f => f.Count).ToArray();
        Assert.Equal(["Zinnia", "Meadow", "orchard"], Names()); // Pinned first, then by name in any case.
        Assert.Equal([3, 1, 0], Counts());

        var rows = list.Items;
        var orchard = state.Get(Folder("orchard"));
        orchard.Status = new("feature/Sidebar", "", [new("a.txt", ".M"), new("b.txt", "??")]) { Ahead = 2, Behind = 1 };
        Assert.Same(rows, list.Items); // The same rows stay in place while statuses arrive.
        Assert.Equal([3, 1, 1], Counts());
        Assert.Equal(("2 changed", "↑2 ↓1"), (orchard.ChangesText, orchard.SyncText));
        Assert.Equal("orchard, feature/Sidebar, 2 changed, 2 ahead, 1 behind", orchard.Description);

        list.Query = " SIDEBAR ";
        Assert.Equal(["orchard"], Names());
        list.Query = "repolark-TESTS"; // Part of every path.
        Assert.Equal(3, Names().Length);
        list.Query = "meadow";
        list.Filter = list.Filters[2];
        Assert.Empty(Names());
        Assert.Equal("No repositories match \"meadow\".", list.EmptyText);
        Assert.Equal([3, 1, 1], Counts()); // Counts ignore the search.
        list.ClearQueryCommand.Execute(null);
        Assert.Equal(["orchard"], Names());
        Assert.Equal("", list.EmptyText);

        orchard.Status = new("main", "", []);
        Assert.Equal("No repositories with changes.", list.EmptyText);
        state.Get(Folder("Zinnia")).IsPinned = false;
        list.Filter = list.Filters[1];
        Assert.Equal("No pinned repositories.", list.EmptyText);
        list.Filter = list.Filters[0];
        state.Remember(state.Get(Folder("Grove")), new("main", "", [new("a.txt", ".M")]));
        Assert.Equal(["Grove", "Meadow", "orchard", "Zinnia"], Names());
        Assert.Equal([4, 0, 1], Counts());
        state.Forget(orchard);
        Assert.Equal([3, 0, 1], Counts());
    }

    [Fact]
    public void HomeListSortsBelowThePinnedRepositories()
    {
        var state = new AppState(new Store
        {
            State = new()
            {
                Repositories = [new(Folder("Birch"), false, new(2026, 1, 1, 0, 0, 0, default)), new(Folder("Aspen"), false, new(2026, 1, 3, 0, 0, 0, default)),
                    new(Folder("Cedar"), true, new(2026, 1, 2, 0, 0, 0, default)), new(Folder("Elder"), false, new(2025, 1, 1, 0, 0, 0, default))]
            }
        });
        var list = new RepositoryListViewModel(state, home: true);
        string[] Names() => list.Items.Select(r => r.Name).ToArray();
        void Read(string name, int changes, int? ahead, int? behind, string? host, int? day) => state.Get(Folder(name)).Apply(new(
            new("main", "", [.. Enumerable.Range(0, changes).Select(i => new FileChange($"{i}", ".M"))]) { Upstream = host == null ? null : "origin/main", Ahead = ahead, Behind = behind },
            host, day == null ? null : new DateTimeOffset(2026, 2, day.Value, 0, 0, 0, default)));
        Assert.Equal(["Cedar", "Aspen", "Birch", "Elder"], Names());
        Read("Birch", 1, 0, 1, "github.com", 3);
        Read("Aspen", 0, 0, 0, "gitlab.com", 1);
        Read("Elder", 5, null, null, "example.org", null);
        Assert.Equal(["All", "Pinned", "Uncommitted", "To push", "To pull", "Problems", "Conflicts", "Missing", "Stale"], list.Filters.Select(f => f.Label));
        Assert.Equal([4, 1, 2, 0, 1, 0, 0, 0, 1], list.Filters.Select(f => f.Count));
        Assert.Equal(["1 to pull", "Up to date", "Upstream gone"],
            new[] { "Birch", "Aspen", "Elder" }.Select(n => state.Get(Folder(n)).RemoteState));
        Assert.Equal(["Cedar", "Birch", "Elder", "Aspen"], Names()); // To pull, then uncommitted, then the rest.
        state.Get(Folder("Aspen")).SignInNeeded = true;
        Assert.Equal(["Cedar", "Aspen", "Birch", "Elder"], Names()); // A problem comes first.
        Assert.Equal(("Sign-in needed", 1), (state.Get(Folder("Aspen")).RemoteState, list.Filters[5].Count));
        state.Get(Folder("Aspen")).SignInNeeded = false;
        Assert.Equal(["1 file", "None", "5 files", "Unknown"], new[] { "Birch", "Aspen", "Elder", "Cedar" }.Select(n => state.Get(Folder(n)).FilesText));

        list.Sort = "Name";
        Assert.Equal(["Cedar", "Aspen", "Birch", "Elder"], Names());
        list.Sort = "Most changes";
        Assert.Equal(["Cedar", "Elder", "Birch", "Aspen"], Names());
        list.Sort = "Last commit";
        Assert.Equal(["Cedar", "Birch", "Aspen", "Elder"], Names()); // Without a commit, last.
        list.Sort = "Recently used";
        state.Remember(state.Get(Folder("Elder")), new("main", "", []));
        Assert.Equal(["Cedar", "Elder", "Aspen", "Birch"], Names());
        list.Query = "GITLAB";
        Assert.Equal(["Aspen"], Names());
        Assert.Empty(new RepositoryListViewModel(state) { Query = "gitlab" }.Items); // The sidebar does not show remotes.
    }

    [Fact]
    public void TheHomeListTicksSeveralRepositories()
    {
        var state = new AppState(new Store
        {
            State = new() { Repositories = [new(Folder("Aspen"), false, default), new(Folder("Birch"), false, default)] }
        });
        var list = new RepositoryListViewModel(state, home: true);
        Assert.Equal((0, false), (list.SelectedCount, list.AllShownSelected));
        state.Get(Folder("Birch")).IsSelected = true;
        Assert.Equal((1, null, "1 selected"), (list.SelectedCount, list.AllShownSelected, list.SelectionText));
        list.Query = "aspen"; // The ticked one stays ticked while hidden.
        Assert.Equal((1, false), (list.SelectedCount, list.AllShownSelected));
        list.SelectShownCommand.Execute(null);
        Assert.Equal((2, true), (list.SelectedCount, list.AllShownSelected));
        list.SelectShownCommand.Execute(null);
        Assert.Equal(["Birch"], list.Selected.Select(r => r.Name));
        list.ClearSelectionCommand.Execute(null);
        Assert.Empty(list.Selected);
    }

    [Fact]
    public void ReportsAFailedSave()
    {
        var state = new AppState(settings: new SettingsStore { Fail = true });
        var failures = 0;
        state.SaveFailed += () => failures++;
        state.Theme = ThemePreference.Light;
        Assert.Equal(1, failures);
        Assert.Equal(ThemePreference.Light, state.Theme);
    }

    [Fact]
    public async Task ADelayedSummaryCannotReplaceTheTabStatus()
    {
        var state = new AppState();
        var item = state.Get(Folder("late"));
        state.Remember(item, new("old", "", []));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new SummaryReader { BeforeRead = () => { started.SetResult(); return release.Task; } };
        var token = TestContext.Current.CancellationToken;
        var pending = state.RefreshAsync([item], reader, token);
        await started.Task.WaitAsync(token);
        state.Remember(item, new("new", "", []));
        release.SetResult();
        await pending;
        Assert.Equal("new", item.Status!.Branch);
    }

    [Fact]
    public async Task ActiveTabGetsNextSlotAndCanceledRequestsDoNotLeakSlots()
    {
        var operations = new RepositoryOperations();
        var token = TestContext.Current.CancellationToken;
        var slots = new List<IDisposable>();
        for (var i = 0; i < 4; i++) slots.Add(await operations.ReadAsync(null, token));
        using var close = new CancellationTokenSource();
        var waiting = operations.ReadAsync(new(Folder("waiting")), close.Token);
        var active = operations.ReadAsync(new(Folder("active")) { IsActive = true }, token);
        Assert.False(active.IsCompleted);
        slots[0].Dispose();
        using var first = await active.WaitAsync(token);
        Assert.False(waiting.IsCompleted);
        close.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        foreach (var slot in slots) slot.Dispose();
        using var next = await operations.ReadAsync(null, token);
    }

    [Fact]
    public async Task LinkedWritesQueueButAnUnrelatedWorktreeCanProgress()
    {
        var operations = new RepositoryOperations();
        var token = TestContext.Current.CancellationToken;
        RepositoryItem Tree(string path, string common) => new(Folder(path))
        {
            Target = new(Folder(path), Folder(path + "-git"), Folder(common))
        };
        var a = Tree("one", "shared");
        var b = Tree("two", "shared");
        using var first = await operations.WriteAsync(a, () => true, token, token);
        using var close = new CancellationTokenSource();
        var canceled = operations.WriteAsync(b, () => true, close.Token, token);
        var trusted = true;
        var waiting = operations.WriteAsync(b, () => trusted, token, token);
        using var other = await operations.WriteAsync(Tree("third", "independent"), () => true, token, token);
        Assert.False(waiting.IsCompleted);
        close.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        trusted = false;
        first.Dispose();
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => waiting);
        using var last = await operations.WriteAsync(b, () => true, token, token);
        Assert.Equal(1, b.Generation);
    }

    private sealed class SummaryReader : IRepositoryReader
    {
        public Task<ConflictState?> ConflictsAsync(Repository trustedRoot, CancellationToken token) =>
            throw new NotSupportedException();
        private int _active;
        public Func<Task>? BeforeRead { get; init; }
        public int Calls;
        public int MostAtOnce;
        public string? Missing { get; set; }
        public string? Broken { get; set; }

        public async Task<RepositorySummary> SummaryAsync(Repository trustedRoot, CancellationToken token)
        {
            if (BeforeRead != null) await BeforeRead();
            Interlocked.Increment(ref Calls);
            var active = Interlocked.Increment(ref _active);
            lock (this) MostAtOnce = Math.Max(MostAtOnce, active);
            await Task.Delay(5, token);
            Interlocked.Decrement(ref _active);
            if (trustedRoot.Name == Missing) throw new DirectoryNotFoundException();
            if (trustedRoot.Name == Broken) throw new GitException("Git command failed.", "fatal: bad config");
            return new(new("main", "origin/main  +2 -0", []) { Upstream = "origin/main", Ahead = 2, Behind = 0 }, "github.com", null);
        }

        public Task<string> WorkingDiffAsync(Repository r, FileChange f, bool s, CancellationToken t, bool i = false) => throw new NotSupportedException();
        public Task<BranchReport> BranchesAsync(Repository trustedRoot, CancellationToken token) => throw new NotSupportedException();
        public Task<RepositoryRefs> RefsAsync(Repository r, CancellationToken t) => throw new NotSupportedException();
        public Task<string> CommitDiffAsync(Repository r, Commit c, FileChange f, CancellationToken t, string? b = null, bool i = false) => throw new NotSupportedException();
        public Task<IReadOnlyList<FileChange>> CommitFilesAsync(Repository r, Commit c, CancellationToken t, string? b = null) => throw new NotSupportedException();
        public Task<HistoryPage> HistoryAsync(Repository r, string h, int s, CancellationToken t) => throw new NotSupportedException();
        public Task<IReadOnlyList<Commit>> IncomingAsync(Repository r, string h, string u, CancellationToken t) =>
            throw new NotSupportedException();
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

internal sealed class SettingsStore : ISettingsStore
{
    public AppSettings State { get; set; } = new();
    public int Saves { get; private set; }
    public bool Fail { get; set; }
    public AppSettings Load() => State;

    public Task SaveAsync(AppSettings settings)
    {
        if (Fail) return Task.FromException(new IOException());
        State = settings;
        Saves++;
        return Task.CompletedTask;
    }
}
