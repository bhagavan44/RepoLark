using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop.Tests;

public class ActivityTests
{
    private const string Secret = "t0ken-5ecret";

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static ActivityViewModel Activity(MainWindow window) => (ActivityViewModel)window.StatusBar.Activity.DataContext!;

    private static async Task<(MainWindow, WindowTests.Reader, RemoteWorkTests.Sync)> Open(ThemePreference theme, params string[] paths)
    {
        var reader = new WindowTests.Reader { Files = [new("src/a.cs", ".M")] };
        var sync = new RemoteWorkTests.Sync();
        var window = new MainWindow(reader, new Store(), new SettingsStore { State = new() { Theme = theme } }) { RemoteSync = sync };
        window.Show();
        foreach (var path in paths) await window.OpenAsync(new(path));
        window.UpdateLayout();
        return (window, reader, sync);
    }

    private static RepositoryTab Tab(MainWindow window, string name) =>
        window.Shell.Tabs.OfType<RepositoryTab>().Single(tab => tab.Item.Name == name);

    // The box above the files stages them all.
    private static void Stage(WorkspaceView workspace) => Click(workspace.LocalView.CheckAll);

    private static void Press(MainWindow window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        window.UpdateLayout();
    }

    // Everything the open list says, to people and to screen readers.
    private static string Shown(MainWindow window)
    {
        var controls = window.StatusBar.ActivityList.GetVisualDescendants().Concat(window.StatusBar.GetVisualDescendants()).OfType<Control>();
        return string.Join('\n', controls.SelectMany(control => new[]
        {
            (control as TextBlock)?.Text, (control as TextBlock)?.Inlines?.Text, AutomationProperties.GetName(control), ToolTip.GetTip(control) as string
        }));
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task EachCancelStopsItsOwnOperationWhicheverTabIsOpen(ThemePreference theme)
    {
        var (window, reader, sync) = await Open(theme, "Projects/Orchard", "Projects/Meadow");
        try
        {
            var activity = Activity(window);
            Assert.Equal("Activity", window.StatusBar.Activity.Content);
            window.Shell.ActiveTab = Tab(window, "Orchard");
            await WindowTests.WaitFor(() => !window.ActiveView!.Workspace.IsBusy);
            var orchard = window.ActiveView!.Workspace;
            reader.DelayWrite = true;
            Stage(orchard);
            await WindowTests.WaitFor(() => reader.Writes.Count == 1);
            Assert.Equal("Staging…", window.StatusBar.Message.Text);

            window.Shell.ActiveTab = Tab(window, "Meadow");
            await WindowTests.WaitFor(() => !window.ActiveView!.Workspace.IsBusy);
            Assert.False(window.StatusBar.Cancel.IsVisible);
            Assert.Equal("1 running", window.StatusBar.Activity.Content);
            var meadow = window.ActiveView!.Workspace;
            sync.Wait = new();
            Click(meadow.Fetch);
            await WindowTests.WaitFor(() => window.StatusBar.Message.Text == "Fetching: receiving objects, 7 of 12");
            Assert.Equal("2 running", window.StatusBar.Activity.Content);

            // By keyboard: Enter opens the list, Tab goes to the first Cancel, Escape closes it.
            window.StatusBar.Activity.Focus();
            Press(window, PhysicalKey.Enter);
            Assert.True(window.StatusBar.ActivityFlyout.IsOpen);
            var list = window.StatusBar.ActivityList;
            Assert.True(list.IsFocused);
            WindowTests.Capture(window, $"{theme}-activity-running");
            Press(window, PhysicalKey.Tab);
            var cancel = list.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible);
            Assert.Equal("Cancel stage in Orchard", AutomationProperties.GetName(cancel));
            Assert.True(cancel.IsFocused);
            Press(window, PhysicalKey.Enter);

            await WindowTests.WaitFor(() => !orchard.IsBusy);
            var stopped = Assert.Single(activity.Finished);
            Assert.Equal(("Stage", "Orchard", "Outcome unknown"), (stopped.Title, stopped.Name, stopped.State));
            Assert.Contains("Check which files are staged", stopped.Advice);
            // The other one goes on, and nothing is tried again.
            Assert.True(meadow.IsBusy);
            Assert.Equal("Meadow", Assert.Single(activity.Running).Name);
            Assert.Single(reader.Writes);

            Press(window, PhysicalKey.Escape);
            Assert.False(window.StatusBar.ActivityFlyout.IsOpen);
            Click(window.StatusBar.Cancel);
            await WindowTests.WaitFor(() => !meadow.IsBusy);
            Assert.Equal("Canceled", activity.Finished[0].State);
            Assert.StartsWith("Canceled.", window.StatusBar.Message.Text);

            sync.Wait = null;
            sync.SignIn = "Meadow";
            Click(meadow.Fetch);
            await WindowTests.WaitFor(() => !meadow.IsBusy);
            window.StatusBar.ActivityFlyout.ShowAt(window.StatusBar.Activity);
            window.UpdateLayout();
            // Beside the action too.
            Assert.Equal("Cannot fetch. Sign-in is needed.", meadow.Problem.Text);
            Assert.Equal((3, "Failed"), (activity.Finished.Count, activity.Finished[0].State));
            Assert.StartsWith("Sign in through Git", activity.Finished[0].Advice);
            sync.SignIn = null;
            window.StatusBar.ActivityFlyout.Hide();
            Click(meadow.Fetch);
            await WindowTests.WaitFor(() => !meadow.IsBusy);
            window.StatusBar.ActivityFlyout.ShowAt(window.StatusBar.Activity);
            window.UpdateLayout();
            Assert.Contains("Outcome unknown", Shown(window));
            WindowTests.Capture(window, $"{theme}-activity-finished");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AClosedTabLetsAWriteFinishAndDropsOneThatWaits()
    {
        var (window, reader, sync) = await Open(ThemePreference.Light, "Projects/Orchard");
        try
        {
            var activity = Activity(window);
            var workspace = window.ActiveView!.Workspace;
            sync.Wait = new();
            Click(workspace.Fetch);
            await WindowTests.WaitFor(() => activity.Running.Count == 1);
            window.Shell.Close(Tab(window, "Orchard"));
            Assert.Null(window.ActiveView);
            Assert.Equal("1 running", window.StatusBar.Activity.Content);
            sync.Wait.SetResult();
            await WindowTests.WaitFor(() => activity.Finished.Count == 1);
            Assert.Equal(("Fetch", "Done"), (activity.Finished[0].Title, activity.Finished[0].State));
            Assert.Single(sync.Fetches);

            // A bulk fetch has the repository, so the tab's own write waits for it.
            sync.Wait = new();
            var bulk = window.Work.FetchAsync([window.Shell.State.Get("Projects/Orchard")], interactive: false);
            await WindowTests.WaitFor(() => activity.Running is [{ State: "Running" }]);
            window.Shell.Open("Projects/Orchard");
            workspace = window.ActiveView!.Workspace;
            await WindowTests.WaitFor(() => workspace is { Repository: not null, IsBusy: false });
            Stage(workspace);
            await WindowTests.WaitFor(() => activity.Running.Count == 2);
            Assert.Equal("Waiting", activity.Running[1].State);
            window.Shell.Close(Tab(window, "Orchard"));
            await WindowTests.WaitFor(() => activity.Finished.Count == 2);
            Assert.Equal(("Stage", "Canceled"), (activity.Finished[0].Title, activity.Finished[0].State));
            Assert.Equal("It had not started. Nothing was changed.", activity.Finished[0].Advice);
            Assert.Empty(reader.Writes);
            sync.Wait.SetResult();
            await bulk;
            Assert.Equal("Activity", window.StatusBar.Activity.Content);
        }
        finally
        {
            window.Close();
        }
    }

    // A commit that was stopped is looked for afterwards, unless the tab is gone.
    [AvaloniaTheory]
    [InlineData(false, false, "Canceled")]
    [InlineData(false, true, "Outcome unknown")]
    [InlineData(true, false, "Outcome unknown")]
    public async Task AStoppedCommitIsOnlyCanceledWhenItIsKnownNotToExist(bool made, bool close, string expected)
    {
        var (window, reader, _) = await Open(ThemePreference.Light, "Projects/Orchard");
        try
        {
            var activity = Activity(window);
            var workspace = window.ActiveView!.Workspace;
            Stage(workspace);
            await WindowTests.WaitFor(() => !workspace.IsBusy && reader.Files![0].Staged);
            (reader.CancelAfterCommit, reader.DelayWrite) = (made, !made);
            workspace.LocalView.CommitSubject.Text = "Only once";
            Click(workspace.LocalView.CommitButton);
            await WindowTests.WaitFor(() => reader.Writes.Count == 2);
            if (close) window.Shell.Close(Tab(window, "Orchard"));
            if (!made) activity.Running.Single().CancelCommand.Execute(null);
            await WindowTests.WaitFor(() => activity.Finished.Count == 2);
            Assert.Equal(("Commit", expected), (activity.Finished[0].Title, activity.Finished[0].State));
            Assert.Equal(2, reader.Writes.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARefusedPushAndTheFetchAfterItAreTwoOperations()
    {
        var (window, reader, sync) = await Open(ThemePreference.Light, "Projects/Orchard");
        try
        {
            var workspace = window.ActiveView!.Workspace;
            reader.Branch = new("main", "origin/main", [], "a") { Upstream = "origin/main", Ahead = 1, Behind = 0 };
            await workspace.LoadAsync(workspace.Repository!);
            sync.Refusals.Enqueue(new SyncException(SyncFailure.Refused, "! [rejected]"));
            Click(workspace.SyncButton);
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.Equal([("Fetch", "Done"), ("Push", "Failed")], Activity(window).Finished.Select(row => (row.Title, row.State)));
            Assert.True(workspace.Refused.IsVisible);
            Assert.Equal(1, sync.Pushes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneRepositoryCanLeaveABulkRun(bool pull)
    {
        var (window, _, sync) = await Open(ThemePreference.Light, "Projects/Orchard", "Projects/Meadow", "Projects/Valley");
        try
        {
            var activity = Activity(window);
            sync.Wait = new();
            var items = window.Shell.State.Repositories.ToArray();
            var work = pull ? window.Work.PullAsync(items) : window.Work.FetchAsync(items, interactive: false);
            await WindowTests.WaitFor(() => activity.Running.Count == 3 && activity.Running[0].Last.Progress != null);
            activity.Running[0].CancelCommand.Execute(null);
            await WindowTests.WaitFor(() => activity.Finished.Count == 1);
            Assert.Equal(("Canceled", items[0].Name), (activity.Finished[0].State, activity.Finished[0].Name));
            sync.Wait.SetResult();
            await work;
            Assert.Equal(3, activity.Finished.Count);
            Assert.Equal(["Done", "Done", "Canceled"], activity.Finished.Select(row => row.State));
            Assert.Equal([pull ? "Not pulled" : "Not fetched"], window.Work.Rows.Where(row => !row.IsDone).Select(row => row.State));
            Assert.Equal(2, sync.Fetches.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SecretsStayOutOfTheListTheStatusBarAndTheLog()
    {
        var logs = Directory.CreateTempSubdirectory("RepoLark-log-");
        var (window, reader, sync) = await Open(ThemePreference.Light, $"Projects/{Secret}/Orchard");
        try
        {
            var log = new OperationLog(logs.FullName);
            window.Shell.State.Activity.Changed += log.Record;
            var workspace = window.ActiveView!.Workspace;
            var said = $"remote: https://{Secret}:{Secret}@host/x?key={Secret} hook says {Secret} (1/2)";

            var status = new List<string?>();
            window.StatusBar.Message.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty) status.Add(window.StatusBar.Message.Text);
            };
            sync.Line = said;
            sync.SignIn = "Orchard";
            Click(workspace.Fetch);
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            reader.WriteError = new GitException("Git command failed.", said) { ExitCode = 7 };
            Stage(workspace);
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            // The clone's address and folder.
            sync.CloneFails = true;
            window.Cloning.Open();
            (window.Cloning.Url, window.Cloning.Parent, window.Cloning.Name) =
                ($"ssh://{Secret}@host/meadow.git", Path.Combine(Path.GetTempPath(), Secret), "meadow");
            await window.Cloning.CloneCommand.ExecuteAsync(null);

            var activity = Activity(window);
            Assert.Equal(["Clone", "Stage", "Fetch"], activity.Finished.Select(row => row.Title));
            Assert.All(activity.Finished, row => Assert.Equal("Failed", row.State));
            window.StatusBar.ActivityFlyout.ShowAt(window.StatusBar.Activity);
            window.UpdateLayout();
            var shown = Shown(window);
            Assert.Contains("meadow", shown);
            Assert.Contains("Check which files are staged", shown);
            Assert.DoesNotContain(Secret, shown);
            Assert.Contains("Fetching…", status);
            Assert.DoesNotContain(status, text => text?.Contains(Secret) == true || text?.Contains("hook") == true);
            Assert.Single(reader.Writes); // Looking at what failed does not try it again.

            await log.CloseAsync();
            var written = string.Concat(logs.EnumerateFiles().Select(file => Encoding.UTF8.GetString(File.ReadAllBytes(file.FullName))));
            Assert.Contains("\"exit\":7", written);
            foreach (var leak in new[] { Secret, "host", "hook", "Orchard", "meadow", "Projects", "a.cs" })
                Assert.DoesNotContain(leak, written);
        }
        finally
        {
            window.Close();
            logs.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public void TheListKeepsTheLatest()
    {
        var feed = new OperationFeed();
        var activity = new ActivityViewModel(feed);
        feed.Changed += activity.Take;
        Assert.True(activity.IsEmpty);
        for (var i = 0; i < ActivityViewModel.Kept + 20; i++) feed.Start(OperationKind.Fetch, $"r{i}", $"/{i}", () => { }).Succeed();
        Assert.Equal((ActivityViewModel.Kept, "r119"), (activity.Finished.Count, activity.Finished[0].Name));
        Assert.False(activity.IsEmpty);
    }

    [Fact]
    public void EveryOperationHasWordsOfItsOwn()
    {
        var start = new OperationEvent(1, default, "orchard", 1, OperationState.Running, default, default) { Began = true };
        foreach (var kind in Enum.GetValues<OperationKind>())
        {
            Assert.NotEmpty(OperationText.Title(kind));
            Assert.EndsWith("…", OperationText.Progress(start with { Kind = kind }));
            Assert.Contains("before trying again", OperationText.Advice(start with { Kind = kind, State = OperationState.Uncertain }));
            Assert.NotNull(OperationText.Advice(start with { Kind = kind, State = OperationState.Failed, Cause = OperationCause.Git }));
        }
    }
}
