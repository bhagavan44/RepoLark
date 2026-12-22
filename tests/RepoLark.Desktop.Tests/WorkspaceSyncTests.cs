using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class WorkspaceSyncTests
{
    private static RepositoryStatus Status(string? upstream = "origin/main", int? ahead = 0, int? behind = 0, string? head = "0000") =>
        new("main", "", [], head) { Upstream = upstream, Ahead = ahead, Behind = behind };

    [Fact]
    public void TheSyncButtonNamesTheNextStep()
    {
        (string, SyncKind) Step(RepositoryStatus status, bool detached = false) =>
            (SyncStep.For(status, detached).Label, SyncStep.For(status, detached).Kind);
        Assert.Equal(("Pull 3 commits", SyncKind.Pull), Step(Status(behind: 3)));
        Assert.Equal(("Push 1 commit", SyncKind.Push), Step(Status(ahead: 1)));
        Assert.Equal(("Pull 1, then push 2", SyncKind.Integrate), Step(Status(ahead: 2, behind: 1)));
        Assert.Equal(("Pull 1, then push 2", SyncKind.None),
            Step(Status(ahead: 2, behind: 1) with { Files = [new("a", ".M")] }));
        Assert.Equal(("Pull 1, then push 2", SyncKind.Integrate),
            Step(Status(ahead: 2, behind: 1) with { Files = [new("a", "??")] }));
        Assert.Equal(("Up to date", SyncKind.None), Step(Status()));
        Assert.Equal(("Publish branch", SyncKind.Publish), Step(Status(upstream: null, ahead: null, behind: null)));
        Assert.Equal(("Publish branch", SyncKind.None), Step(Status(upstream: null, head: null)));
        Assert.Equal(("Upstream gone", SyncKind.None), Step(Status(ahead: null, behind: null)));
        Assert.Equal(("No branch", SyncKind.None), Step(Status(), detached: true));
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task<(MainWindow, RemoteWorkTests.Sync, WindowTests.Reader, WorkspaceView)> Open(
        ThemePreference theme = ThemePreference.Light)
    {
        var reader = new WindowTests.Reader { Files = [new("src/a.cs", ".M")] };
        var sync = new RemoteWorkTests.Sync();
        var window = new MainWindow(reader, new Store(), new SettingsStore { State = new() { Theme = theme } }) { RemoteSync = sync };
        window.Show();
        await window.OpenAsync(new("Projects/Orchard"));
        window.UpdateLayout();
        return (window, sync, reader, window.ActiveView!.Workspace);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task FetchShowsWhenItLastRanAndAFailureStaysInTheHeader(ThemePreference theme)
    {
        var (window, sync, _, workspace) = await Open(theme);
        try
        {
            Assert.False(workspace.FetchedText.IsVisible);
            Click(workspace.Fetch);
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.Equal((true, true), Assert.Single(sync.Fetches) is var fetch ? (fetch.Prune, fetch.Interactive) : default);
            Assert.True(workspace.FetchedText.IsVisible);
            Assert.StartsWith("Fetched.", window.StatusBar.Message.Text);
            WindowTests.Capture(window, $"{theme}-workspace");

            sync.SignIn = "Orchard";
            Click(workspace.Fetch);
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.Equal("Cannot fetch. Sign-in is needed.", workspace.Problem.Text);
            Assert.Equal("fatal: Authentication failed", workspace.Problem.Detail);
            Assert.True(window.Shell.State.Get("Projects/Orchard").SignInNeeded);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-workspace-failed");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ChangesFromOutsideShowWithoutRefreshing()
    {
        var (window, _, reader, workspace) = await Open();
        try
        {
            var history = reader.HistoryCalls;
            reader.Files = [new("src/a.cs", ".M"), new("new.txt", "??")];
            workspace.Changed(["new.txt"]);
            await WindowTests.WaitFor(() => workspace.LocalCount.Text == "2");

            // While another tab shows, nothing is read until it is back.
            window.Shell.ActiveTab = window.Shell.Home;
            reader.Files = [];
            workspace.Changed(null);
            Assert.Equal("2", workspace.LocalCount.Text);
            window.Shell.ActiveTab = window.Shell.Tabs.OfType<RepositoryTab>().Single();
            await WindowTests.WaitFor(() => workspace.LocalCount.Text == "0");
            Assert.Equal(history, reader.HistoryCalls);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RefsItHasAlreadyReadDoNotReadEverythingAgain()
    {
        var root = Directory.CreateTempSubdirectory("repolark-refs-");
        var branch = Path.Combine(root.FullName, ".git", "refs", "heads", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(branch)!);
        File.WriteAllText(branch, "0000");
        File.SetLastWriteTimeUtc(branch, DateTime.UtcNow.AddMinutes(-1));
        var reader = new WindowTests.Reader { Files = [] };
        var window = new MainWindow(reader, new Store(), new SettingsStore());
        window.Show();
        try
        {
            await window.OpenAsync(new(root.FullName));
            var workspace = window.ActiveView!.Workspace;
            var reloads = 0;
            workspace.StatusChanged += () => reloads += workspace.IsBusy ? 1 : 0;
            workspace.Changed([".git/refs/heads/main"]);
            Assert.Equal(0, reloads);

            File.SetLastWriteTimeUtc(branch, DateTime.UtcNow.AddSeconds(1)); // Moved since.
            workspace.Changed([".git/refs/heads/main"]);
            await WindowTests.WaitFor(() => reloads > 0 && !workspace.IsBusy);
        }
        finally
        {
            window.Close();
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task TheSidebarFoldsToAStripAndStaysSo(ThemePreference theme)
    {
        var (window, _, _, _) = await Open(theme);
        try
        {
            var sidebar = window.Sidebar;
            Click(sidebar.Collapse);
            window.UpdateLayout();
            Assert.Equal(48, sidebar.Bounds.Width);
            Assert.True(window.Shell.State.Settings.SidebarCollapsed);
            Assert.True(sidebar.Expand.IsFocused);
            Assert.False(sidebar.Search.IsEffectivelyVisible);
            WindowTests.Capture(window, $"{theme}-workspace-rail");
            Click(sidebar.Expand);
            window.UpdateLayout();
            Assert.Equal(264, sidebar.Bounds.Width);
            Assert.False(window.Shell.State.Settings.SidebarCollapsed);
        }
        finally
        {
            window.Close();
        }
    }
}
