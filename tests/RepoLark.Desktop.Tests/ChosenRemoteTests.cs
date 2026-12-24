using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop.Tests;

public sealed class ChosenRemoteTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-remotes-");

    public void Dispose() => _root.Delete(recursive: true);

    private static GitRemote Remote(string name, string url, bool chosen = false) =>
        new(name, [RemoteAddress.Parse(url)], [RemoteAddress.Parse(url)]) { IsDefault = chosen };

    private static readonly GitRemote[] Several =
    [
        Remote("my_fork", "https://me:s3cret@github.com/me/orchard.git"),
        Remote("origin", "git@github.com:acme/orchard.git", chosen: true),
        Remote("script", "ext::sh -c s3cret")
    ];

    // Two worktrees of one repository.
    private (string Main, string Linked) Worktrees()
    {
        var git = Path.Combine(_root.FullName, "main", ".git");
        var data = Path.Combine(git, "worktrees", "linked");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(data, "HEAD"), "ref: refs/heads/side\n");
        File.WriteAllText(Path.Combine(data, "commondir"), "../..\n");
        var linked = Path.Combine(_root.FullName, "linked");
        Directory.CreateDirectory(linked);
        File.WriteAllText(Path.Combine(linked, ".git"), $"gitdir: {data}\n");
        File.WriteAllText(Path.Combine(data, "gitdir"), Path.Combine(linked, ".git") + "\n");
        return (Path.Combine(_root.FullName, "main"), linked);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static MenuItem[] Open(MainWindow window)
    {
        var workspace = window.ActiveView!.Workspace;
        // A menu does not show beside a button that was never laid out.
        window.UpdateLayout();
        Click(workspace.FetchFrom);
        window.UpdateLayout();
        return workspace.RemoteMenu!.Items.OfType<MenuItem>().ToArray();
    }

    private static string Said(MenuItem item) => AutomationProperties.GetName(item)!;

    private static async Task Choose(MainWindow window, int index)
    {
        var workspace = window.ActiveView!.Workspace;
        Open(window)[index].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        workspace.RemoteMenu!.Hide();
        await WindowTests.WaitFor(() => !workspace.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ARemoteIsChosenFromTheMenuAndOnlyItsTimeChanges(ThemePreference theme)
    {
        var (main, _) = Worktrees();
        var reader = new WindowTests.Reader { Files = [], Remotes = Several };
        var sync = new RemoteWorkTests.Sync();
        var window = new MainWindow(reader, new Store(), new SettingsStore { State = new() { Theme = theme } }) { RemoteSync = sync };
        window.Show();
        try
        {
            await window.OpenAsync(new(main));
            var workspace = window.ActiveView!.Workspace;
            Assert.True(workspace.FetchFrom.IsVisible && workspace.FetchFrom.IsEnabled);
            var items = Open(window);
            Assert.Equal(["my_fork, github.com/me/orchard, Not fetched yet", "origin, github.com/acme/orchard, Not fetched yet",
                "script, ext::…, Its address runs a helper program."], items.Select(Said));
            Assert.Equal([true, true, false], items.Select(item => item.IsEnabled));
            workspace.RemoteMenu!.Hide();

            // Another remote says nothing about the one the button fetches.
            await Choose(window, 0);
            Assert.EndsWith(" my_fork", Assert.Single(sync.RemotesFetched));
            Assert.Empty(sync.Fetches);
            Assert.StartsWith("Fetched my_fork.", window.StatusBar.Message.Text);
            Assert.False(workspace.FetchedText.IsVisible);
            Assert.Null(window.Shell.State.Get(main).FetchedAt);

            Click(workspace.Fetch);
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.Single(sync.Fetches);
            Assert.Equal("Just now", workspace.FetchedText.Text);
            items = Open(window);
            Assert.All(items[..2], item => Assert.EndsWith("Fetched just now", Said(item)));
            Assert.True(items[0].IsEffectivelyVisible && items[0].Bounds.Width > 0);
            WindowTests.Capture(window, $"{theme}-fetch-remotes");
            workspace.RemoteMenu!.Hide();

            // The keyboard does the same. The menu opens on its first item.
            workspace.FetchFrom.Focus();
            foreach (var key in new[] { PhysicalKey.Enter, PhysicalKey.ArrowDown, PhysicalKey.Enter })
            {
                window.KeyPressQwerty(key, RawInputModifiers.None);
                window.KeyReleaseQwerty(key, RawInputModifiers.None);
                window.UpdateLayout();
            }
            await WindowTests.WaitFor(() => sync.RemotesFetched.Count == 2 && !workspace.IsBusy);
            Assert.EndsWith(" origin", sync.RemotesFetched[1]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OneRemoteLeavesTheHeaderAsItWas()
    {
        var window = new MainWindow(new WindowTests.Reader { Files = [], Remotes = [Several[1]] }) { RemoteSync = new RemoteWorkTests.Sync() };
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            Assert.False(window.ActiveView!.Workspace.FetchFrom.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(SyncFailure.SignIn, "Cannot fetch. Sign-in is needed.")]
    [InlineData(SyncFailure.Offline, "Cannot fetch. The remote cannot be reached.")]
    [InlineData(null, null)]
    public async Task AFailedOrStoppedFetchLeavesNoTime(SyncFailure? kind, string? said)
    {
        var (main, _) = Worktrees();
        var sync = new RemoteWorkTests.Sync
        {
            OnFetch = () => throw (kind is { } failure ? new SyncException(failure, "") : new OperationCanceledException())
        };
        var window = new MainWindow(new WindowTests.Reader { Files = [], Remotes = Several }, new Store()) { RemoteSync = sync };
        window.Show();
        try
        {
            await window.OpenAsync(new(main));
            var workspace = window.ActiveView!.Workspace;
            await Choose(window, 0);
            Click(workspace.Fetch);
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.Equal(said, workspace.Problem.Text);
            Assert.False(workspace.FetchedText.IsVisible);
            Assert.Null(window.Shell.State.Fetches.Latest(window.Shell.State.Get(main)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ALinkedTabCatchesUpAndTheTimeIsBackAfterARestartWithoutAFetch()
    {
        var (main, linked) = Worktrees();
        var database = Path.Combine(_root.FullName, "workspace.db");
        var store = await SqliteWorkspaceStore.OpenAsync(database, TestContext.Current.CancellationToken);
        var branch = new RepositoryStatus("main", "", [], "0000") { Upstream = "origin/main", Ahead = 0, Behind = 0 };
        var reader = new WindowTests.Reader { Files = [], Remotes = Several, Branch = branch };
        // The remote has more than was last seen.
        var sync = new RemoteWorkTests.Sync { OnFetch = () => reader.Branch = branch with { Behind = 3 } };
        var window = new MainWindow(reader, store, store) { RemoteSync = sync };
        window.Show();
        try
        {
            await window.OpenAsync(new(linked));
            var sibling = window.ActiveView!.Workspace;
            await window.OpenAsync(new(main));
            var workspace = window.ActiveView!.Workspace;
            Assert.NotSame(sibling, workspace);
            Assert.Equal("Up to date", sibling.SyncText.Text);
            await Choose(window, 1);
            Assert.Equal("Pull 3 commits", workspace.SyncText.Text);
            window.OpenFolder(linked);
            await WindowTests.WaitFor(() => sibling.SyncText.Text == "Pull 3 commits" && !sibling.IsBusy);
            Assert.Equal("Just now", sibling.FetchedText.Text);
            await store.FlushAsync();
        }
        finally
        {
            window.Close();
        }

        store = await SqliteWorkspaceStore.OpenAsync(database, TestContext.Current.CancellationToken);
        Assert.Equal("origin", Assert.Single(store.FetchTimes).Remote);
        sync = new();
        window = new MainWindow(reader, store, store) { RemoteSync = sync };
        window.Show();
        try
        {
            await window.OpenAsync(new(linked));
            var workspace = window.ActiveView!.Workspace;
            await WindowTests.WaitFor(() => workspace.FetchedText.Text == "Just now");
            Assert.Empty(sync.Fetches);
            Assert.Empty(sync.RemotesFetched);
            // Fetched all at once too, and for every worktree.
            Click(window.Home.FetchAll);
            await WindowTests.WaitFor(() => !window.Work.IsRunning && !workspace.IsBusy);
            Assert.Single(sync.Fetches);
        }
        finally
        {
            window.Close();
        }
        await store.FlushAsync();
        var bytes = await File.ReadAllTextAsync(database, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("github.com", bytes);
        Assert.DoesNotContain("s3cret", bytes);
    }
}
