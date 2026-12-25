using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class CommitTests
{
    private static RepositoryStatus Status(string? upstream = "origin/main", int? ahead = 0, int? behind = 0) =>
        new("main", "", [], "0000") { Upstream = upstream, Ahead = ahead, Behind = behind };

    [Fact]
    public void CommitAndPushIsOffWhenThePushWouldFail()
    {
        Assert.Equal((true, "Commit, then push"), SyncStep.AfterCommit(Status(), false));
        Assert.Equal((true, "Commit, then push it with 2 commits not pushed yet"), SyncStep.AfterCommit(Status(ahead: 2), false));
        Assert.True(SyncStep.AfterCommit(Status(upstream: null, ahead: null, behind: null), false).Allowed);
        Assert.False(SyncStep.AfterCommit(Status(behind: 1), false).Allowed);
        Assert.False(SyncStep.AfterCommit(Status(ahead: null, behind: null), false).Allowed);
        Assert.False(SyncStep.AfterCommit(Status(), true).Allowed);
    }

    private static async Task Click(WorkspaceView workspace, Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WindowTests.WaitFor(() => !workspace.IsBusy);
    }

    [AvaloniaFact]
    public async Task UnconfirmedHeadMovementKeepsTheDraftAndDoesNotRepeatTheWrite()
    {
        var reader = new WindowTests.Reader { Files = [new("file", "M.")], CancelAfterCommit = true };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var view = workspace.LocalView;
            view.CommitSubject.Text = "Only once";
            await Click(workspace, view.CommitButton);
            Assert.Single(reader.Writes);
            Assert.Equal("Only once", view.CommitSubject.Text);
            Assert.StartsWith("Commit outcome unknown", view.CommitProblem.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task CommitsWithATypeAndCanBeUndone(ThemePreference theme)
    {
        var reader = new WindowTests.Reader { Files = [new("src/a.cs", "M.")] };
        var settings = new SettingsStore { State = new() { Theme = theme } };
        var window = new MainWindow(reader, settings: settings);
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var view = workspace.LocalView;
            Assert.False(view.CommitType.IsVisible);
            window.UpdateLayout();
            Assert.Equal("72", view.Left.Text);
            // Nothing to push with.
            view.CommitSubject.Text = "Grow the tree";
            Assert.False(view.CommitPushButton.IsEnabled);

            window.Shell.State.Settings = window.Shell.State.Settings with { CommitTitles = CommitTitles.Conventional };
            Assert.True(view.CommitType.IsVisible);
            Assert.Equal("feat", view.CommitType.SelectedItem);
            Assert.Equal("53", view.Left.Text);
            view.CommitType.SelectedItem = "fix";
            Assert.Equal("54", view.Left.Text);
            view.CommitSubject.Text = new string('a', 70);
            Assert.Contains("over", view.Left.Classes);
            view.CommitSubject.Text = "Grow the tree";
            view.CommitDescription.Text = "Roots first.";
            Assert.Equal("Commit 1 file to feat/small-windows", view.Model.CommitText);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-commit-typed");

            await Click(workspace, view.CommitButton);
            Assert.Equal("commit fix: Grow the tree\n\nRoots first.", reader.Writes[^1]);
            Assert.Null(view.CommitSubject.Text);
            Assert.Equal("Committed 1 file to feat/small-windows.", workspace.BarText.Text);
            Assert.Equal("Undo", workspace.BarAction.Content);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-commit-undo");

            await Click(workspace, workspace.BarAction);
            Assert.Equal("undo 11111111", reader.Writes[^1]);
            Assert.Equal("Commit undone. Its changes are staged again.", workspace.BarText.Text);
            Assert.Equal("Grow the tree", view.CommitSubject.Text);
            Assert.Equal("Roots first.", view.CommitDescription.Text);
            Assert.Equal("fix", view.CommitType.SelectedItem);
            Assert.Equal("Commit 1 file to feat/small-windows", view.Model.CommitText);

            // A refusal says why.
            await Click(workspace, view.CommitButton);
            reader.UndoError = new UndoRefusedException("The commit has already been pushed, so it was left as it is.");
            await Click(workspace, workspace.BarAction);
            Assert.Equal("The commit has already been pushed, so it was left as it is.", view.CommitProblem.Text);
            Assert.False(workspace.Bar.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("push")]
    [InlineData("not now")]
    [InlineData("moved")]
    [InlineData("switched")]
    public async Task CommitAndPushShowsWhatItSendsAndSendsNothingElse(string then)
    {
        var reader = new WindowTests.Reader
        {
            Files = [new("src/a.cs", "M.")], Current = "main", BranchMoves = true,
            Branch = new("main", "", [], "00000000") { Upstream = "origin/main", Ahead = 1, Behind = 0 },
            Incoming = [new(new string('1', 40), [], "Avery Chen", "2026-06-12", "Grow the tree"),
                new(new string('2', 40), [], "Avery Chen", "2026-06-11", "Plant it")]
        };
        var sync = new RemoteWorkTests.Sync { Head = "11111111" };
        var window = new MainWindow(reader, settings: new SettingsStore()) { RemoteSync = sync };
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var view = workspace.LocalView;
            view.CommitSubject.Text = "Grow the tree";
            reader.Branch = reader.Branch with { Ahead = 2 };
            await Click(workspace, view.CommitPushButton);
            await WindowTests.WaitFor(() => workspace.Bar.IsVisible);
            Assert.Equal("Committed 1 file to main. Push 2 commits to origin/main?\n11111111 Grow the tree\n22222222 Plant it",
                workspace.BarText.Text);
            Assert.Equal(("Push", "Not now"), (workspace.BarAction.Content, workspace.BarKeep.Content));
            window.UpdateLayout();
            WindowTests.Capture(window, "commit-push-preview");

            if (then == "moved") reader.Head = "33333333";
            if (then == "switched") reader.Branch = reader.Branch with { Branch = "other" };
            await Click(workspace, then == "not now" ? workspace.BarKeep : workspace.BarAction);
            await WindowTests.WaitFor(() => workspace.BarDismiss.IsVisible);
            Assert.Equal(then == "push" ? 1 : 0, sync.Pushes);
            Assert.Single(reader.Writes);
            Assert.Equal(then == "push" ? "Committed 1 file and pushed to main." : "Committed 1 file to main, but did not push.",
                workspace.BarText.Text);
            if (then is "moved" or "switched") Assert.Contains("Nothing was pushed", workspace.Problem.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommitAndPushOffersUndoOnlyWhenThePushFails(bool refused)
    {
        var reader = new WindowTests.Reader { Files = [new("src/a.cs", "M.")] };
        var sync = new RemoteWorkTests.Sync
        {
            PushError = refused ? new SyncException(SyncFailure.Refused, "! [rejected]") : null
        };
        var window = new MainWindow(reader, settings: new SettingsStore()) { RemoteSync = sync };
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var view = workspace.LocalView;
            view.CommitSubject.Text = "Grow the tree";
            // The fake's repository has no upstream, so the branch is published.
            Assert.True(view.CommitPushButton.IsEnabled);
            await Click(workspace, view.CommitPushButton);
            await WindowTests.WaitFor(() => workspace.Bar.IsVisible);
            Assert.Equal("commit Grow the tree", reader.Writes[^1]);
            Assert.Equal("Committed 1 file to feat/small-windows. Publish feat/small-windows to origin/feat/small-windows?", workspace.BarText.Text);
            Assert.Equal(0, sync.Published);
            await Click(workspace, workspace.BarAction);
            await WindowTests.WaitFor(() => workspace.BarDismiss.IsVisible);
            Assert.Equal(1, sync.Published);
            if (refused)
            {
                Assert.Equal("Committed 1 file to feat/small-windows, but did not push.", workspace.BarText.Text);
                Assert.Equal("origin refused the push", workspace.Refused.Title.Text);
                Assert.True(workspace.Refused.IsVisible);
                Assert.Null(workspace.Problem.Text);
                Assert.True(workspace.BarAction.IsVisible);
            }
            else
            {
                Assert.Equal("Committed 1 file and pushed to feat/small-windows.", workspace.BarText.Text);
                Assert.False(workspace.BarAction.IsVisible);
            }
        }
        finally
        {
            window.Close();
        }
    }
}
