using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

// Which repositories are read without being asked, in what order, and when not.
public class BackgroundRefreshTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static string Folder(string name) => Path.Combine(Path.GetTempPath(), "RepoLark-tests", name);

    private static MainWindow Open(WindowTests.Reader reader, int count, params int[] tabs)
    {
        var paths = Enumerable.Range(0, count).Select(i => Folder($"repo-{i:00}")).ToArray();
        var window = new MainWindow(reader, new Store
        {
            State = new()
            {
                Repositories = [.. paths.Select(path => new SavedRepository(path, false, default) { CheckedAt = DateTimeOffset.UnixEpoch })],
                OpenTabs = [.. tabs.Select(i => paths[i])],
                ActiveTab = tabs.Length == 0 ? null : paths[tabs[^1]]
            }
        });
        window.Show();
        window.UpdateLayout();
        return window;
    }

    [Fact]
    public async Task ReadsStartWithTheActiveAndVisibleRepositories()
    {
        var operations = new RepositoryOperations();
        var visible = new RepositoryItem(Folder("visible"));
        operations.Visible = item => item == visible;
        var slots = new List<IDisposable>();
        for (var i = 0; i < 4; i++) slots.Add(await operations.ReadAsync(null, Token));
        var inactive = operations.ReadAsync(new(Folder("inactive")), Token, background: true);
        var shown = operations.ReadAsync(visible, Token, background: true);
        var active = operations.ReadAsync(new(Folder("active")) { IsActive = true }, Token, background: true);
        slots[0].Dispose();
        using var first = await active.WaitAsync(Token);
        Assert.False(shown.IsCompleted || inactive.IsCompleted);
        slots[1].Dispose();
        using var second = await shown.WaitAsync(Token);
        Assert.False(inactive.IsCompleted);
        slots[2].Dispose();
        using var third = await inactive.WaitAsync(Token);
        slots[3].Dispose();
    }

    [Fact]
    public async Task PausedReadsWaitWhileTheUsersOwnGoOn()
    {
        var operations = new RepositoryOperations { Paused = true };
        var background = Enumerable.Range(0, 6).Select(i => operations.ReadAsync(new(Folder($"{i}")), Token, background: true)).ToArray();
        Assert.True(operations.HasWaiting);
        using (await operations.ReadAsync(null, Token)) { }
        Assert.All(background, read => Assert.False(read.IsCompleted));

        operations.Paused = false;
        // No more than the four slots are handed out.
        foreach (var read in background)
        {
            using var slot = await read.WaitAsync(TimeSpan.FromSeconds(10), Token);
        }
        Assert.False(operations.HasWaiting);
    }

    [AvaloniaFact]
    public async Task RestoredTabsAreReadOnlyWhenShown()
    {
        var reader = new WindowTests.Reader { Files = [] };
        var window = Open(reader, 5, 1, 2, 3);
        try
        {
            await WindowTests.WaitFor(() => window.ActiveView?.Workspace.IsBusy == false);
            Assert.Equal(1, reader.Calls);
            Assert.Equal(4, window.Shell.Tabs.Count);
            window.Shell.ActiveTab = window.Shell.Tabs[1];
            await WindowTests.WaitFor(() => reader.Calls == 2);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task InactiveRepositoriesTakeTurnsAndTheActiveOneIsLeftOut()
    {
        var reader = new WindowTests.Reader { Files = [] };
        var window = Open(reader, 4, 2);
        try
        {
            await WindowTests.WaitFor(() => window.Shell.State.Repositories.All(r => r.Status != null));
            Assert.True(window.IsRotating);
            reader.Summaries.Clear();
            for (var i = 0; i < 6; i++) window.RefreshNext();
            Assert.Equal(["repo-00", "repo-01", "repo-03", "repo-00", "repo-01", "repo-03"], reader.Summaries);
        }
        finally { window.Close(); }
        Assert.False(window.IsRotating);
    }

    [AvaloniaFact]
    public async Task AFailedTurnKeepsTheLastStatusAndItsTime()
    {
        var reader = new WindowTests.Reader { Files = [] };
        var window = Open(reader, 1);
        try
        {
            var item = window.Shell.State.Repositories[0];
            await WindowTests.WaitFor(() => item.Status != null);
            var (status, time) = (item.Status, item.CheckedAt);
            reader.Known = []; // Every read fails now.
            window.RefreshNext();
            await WindowTests.WaitFor(() => item.Problem != null);
            Assert.Same(status, item.Status);
            Assert.Equal(time, item.CheckedAt);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task NothingIsReadWhileTheWindowIsMinimized()
    {
        var reader = new WindowTests.Reader { Files = [] };
        var window = Open(reader, 3, 0);
        try
        {
            var workspace = window.ActiveView!.Workspace;
            await WindowTests.WaitFor(() => !workspace.IsBusy && window.Shell.State.Repositories.All(r => r.Status != null));
            var (calls, summaries) = (reader.Calls, reader.Summaries.Count);

            window.WindowState = WindowState.Minimized;
            Assert.False(window.IsRotating);
            reader.Files = [new("new.txt", "??")];
            workspace.Changed(["new.txt"]);
            window.RefreshNext();
            var held = window.Shell.State.RefreshAsync(window.Shell.State.Repositories, reader, Token);
            await Task.Delay(50, Token);
            Assert.Equal((calls, summaries), (reader.Calls, reader.Summaries.Count));

            // Work the user started still runs.
            await workspace.LoadAsync(workspace.Repository!);
            Assert.Equal(calls + 1, reader.Calls);
            Assert.False(held.IsCompleted);

            reader.Files = [new("new.txt", "??"), new("newer.txt", "??")];
            window.WindowState = WindowState.Normal;
            Assert.True(window.IsRotating);
            await held.WaitAsync(TimeSpan.FromSeconds(10), Token);
            // The tab has read the active one since, so only the other two are left.
            Assert.Equal(summaries + 2, reader.Summaries.Count);
            await WindowTests.WaitFor(() => workspace.LocalCount.Text == "2");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ComingBackToTheWindowReadsTheRowsOnScreen()
    {
        var reader = new WindowTests.Reader { Files = [] };
        var window = Open(reader, 80);
        try
        {
            var all = window.Shell.State.Repositories;
            await WindowTests.WaitFor(() => all.All(r => r.Status != null));
            window.UpdateLayout();
            reader.Summaries.Clear();
            window.RefreshVisible();
            Assert.Empty(reader.Summaries); // Read a moment ago.

            foreach (var item in all) item.TriedAt = default;
            window.RefreshVisible();
            await WindowTests.WaitFor(() => !window.Shell.State.Operations.HasWaiting && reader.Summaries.Count > 0);
            Assert.Contains(window.Shell.AllRepositories.Items[0].Name, reader.Summaries);
            Assert.InRange(reader.Summaries.Count, 1, 40);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ALostEventReadsEverythingAgainAndTheLatestStatusStays()
    {
        var reader = new WindowTests.Reader { Files = [] };
        var window = Open(reader, 1, 0);
        try
        {
            var workspace = window.ActiveView!.Workspace;
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            var hold = reader.Hold = new();
            workspace.Changed(["a.txt"]); // This read is under way when the events are lost.
            var full = 0;
            workspace.StatusChanged += () => full += workspace.IsBusy ? 1 : 0;
            workspace.Changed(null);
            reader.Files = [new("a.txt", "??"), new("b.txt", "??")];
            reader.Hold = null;
            hold.SetResult();
            await WindowTests.WaitFor(() => full > 0 && !workspace.IsBusy);
            Assert.Equal("2", workspace.LocalCount.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AFullReadThatWasOvertakenByAClickStillHappens()
    {
        var reader = new WindowTests.Reader { Files = [] };
        var window = Open(reader, 1, 0);
        try
        {
            var workspace = window.ActiveView!.Workspace;
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            var hold = reader.Hold = new();
            workspace.Changed(null);
            await workspace.LoadAsync(workspace.Repository!, historyOnly: true);
            reader.Stashes = [];
            reader.Hold = null;
            hold.SetResult();
            await WindowTests.WaitFor(() => workspace.Refs!.Stashes.Count == 0);
        }
        finally { window.Close(); }
    }

    [Fact]
    public async Task ARepositoryOnHoldIsNotReadInTheBackground()
    {
        var operations = new RepositoryOperations();
        var (going, other) = (new RepositoryItem(Folder("going")), new RepositoryItem(Folder("other")));
        var generation = going.Generation;
        var running = await operations.ReadAsync(going, Token, background: true);
        var hold = operations.HoldAsync(going, Token);
        Assert.NotEqual(generation, going.Generation);
        Assert.False(hold.IsCompleted);
        var late = operations.ReadAsync(going, Token, background: true);
        // Others go on, and so does what the user asked for.
        using (await operations.ReadAsync(other, Token, background: true)) { }
        running.Dispose();
        using (await hold.WaitAsync(TimeSpan.FromSeconds(10), Token))
        {
            using (await operations.ReadAsync(going, Token)) { }
            Assert.False(late.IsCompleted);
        }
        using var after = await late.WaitAsync(TimeSpan.FromSeconds(10), Token);

        // Giving up leaves nothing on hold.
        using var stop = new CancellationTokenSource();
        var given = operations.HoldAsync(going, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => given);
        using var last = await operations.ReadAsync(going, Token, background: true).WaitAsync(TimeSpan.FromSeconds(10), Token);
    }
}
