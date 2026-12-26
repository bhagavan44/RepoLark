using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class ConflictTests
{
    private static ConflictState Merging => new(GitOperation.Merge, "dev",
    [
        new("src/api/client.cs", true),
        new("src/auth/LoginForm.cs", false) { Markers = 2 },
        new("src/old.cs", false) { MineDeleted = true }
    ]);

    private static FileChange[] Unmerged => [new("src/api/client.cs", "M."), new("src/auth/LoginForm.cs", "UU"), new("src/old.cs", "DU")];

    private static async Task<(MainWindow, WindowTests.Reader, WorkspaceView, RemoteWorkTests.Sync)> Open(
        ThemePreference theme, WindowTests.Reader reader)
    {
        var sync = new RemoteWorkTests.Sync();
        var window = new MainWindow(reader, new Store(), new SettingsStore { State = new() { Theme = theme } }) { RemoteSync = sync };
        window.Show();
        await window.OpenAsync(new("Projects/Orchard"));
        window.UpdateLayout();
        return (window, reader, window.ActiveView!.Workspace, sync);
    }

    private static async Task Click(MainWindow window, WorkspaceView workspace, Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WindowTests.WaitFor(() => !workspace.IsBusy);
        window.UpdateLayout();
    }

    private static Button RowButton(ConflictView view, string content) => view.Files.GetVisualDescendants()
        .OfType<Button>().Single(button => Equals(button.Content, content) && button.IsEffectivelyVisible);

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ConflictsTakeThePlaceOfTheFileListUntilTheMergeIsFinished(ThemePreference theme)
    {
        var reader = new WindowTests.Reader { Files = Unmerged, Conflicts = Merging };
        var (window, _, workspace, _) = await Open(theme, reader);
        try
        {
            var changes = workspace.LocalView;
            var view = changes.Conflicts;
            Assert.True(view.IsEffectivelyVisible);
            Assert.False(changes.PathFilter.IsEffectivelyVisible);
            Assert.Equal("Merging dev: 2 of 3 files left to resolve", view.Title.Text);
            Assert.Equal(("Finish merge", false), (view.Finish.Content, view.Finish.IsEffectivelyEnabled));
            Assert.Equal("Abort merge", view.Abort.Content);
            Assert.Equal("src/auth/LoginForm.cs", view.Selected);
            Assert.Equal(("Finish first", false), (workspace.SyncText.Text, workspace.SyncButton.IsEnabled));
            await WindowTests.WaitFor(() => changes.Open?.File.Path == "src/auth/LoginForm.cs" && !workspace.IsBusy);
            window.UpdateLayout();
            var hunkButtons = changes.WorkingDiff.DiffLines.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Classes.Contains("hunkAction") || button.Classes.Contains("discard")).ToArray();
            Assert.NotEmpty(hunkButtons);
            Assert.DoesNotContain(hunkButtons, button => button.IsEffectivelyVisible);
            WindowTests.Capture(window, $"{theme}-conflicts");

            // Nothing of that name is on disk here, so there is nothing to open.
            Assert.DoesNotContain(view.Files.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, "Open in editor") && button.IsEffectivelyVisible);

            await Click(window, workspace, RowButton(view, "Take dev"));
            Assert.Equal("Theirs src/auth/LoginForm.cs", reader.Resolutions[^1]);
            Assert.Equal("src/old.cs", view.Selected);

            await Click(window, workspace, RowButton(view, "Keep mine"));
            Assert.Equal("Mine src/old.cs", reader.Resolutions[^1]);
            Assert.Equal("Merging dev: ready to finish", view.Title.Text);
            Assert.True(view.Finish.IsEffectivelyEnabled);
            WindowTests.Capture(window, $"{theme}-conflicts-resolved");

            await Click(window, workspace, view.Finish);
            Assert.Equal("Finish", reader.Resolutions[^1]);
            Assert.False(view.IsEffectivelyVisible);
            Assert.True(workspace.LocalView.PathFilter.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HandEditsAreOnlyReplacedAndAnAbortOnlyMadeAfterAsking()
    {
        var reader = new WindowTests.Reader
        {
            Files = Unmerged, Conflicts = Merging, ResolveError = new EditedException("src/auth/LoginForm.cs")
        };
        var (window, _, workspace, _) = await Open(ThemePreference.Light, reader);
        try
        {
            var view = workspace.LocalView.Conflicts;
            await Click(window, workspace, RowButton(view, "Keep mine"));
            Assert.Empty(reader.Resolutions);
            Assert.Equal("src/auth/LoginForm.cs has been edited. Taking a side replaces your edits.", workspace.BarText.Text);
            await Click(window, workspace, workspace.BarAction);
            Assert.Equal("Mine src/auth/LoginForm.cs replacing", reader.Resolutions[^1]);

            await Click(window, workspace, view.Abort);
            Assert.DoesNotContain("Abort", reader.Resolutions);
            Assert.Equal("Abort? What you resolved so far is lost.", workspace.BarText.Text);
            await Click(window, workspace, workspace.BarAction);
            Assert.Equal("Abort", reader.Resolutions[^1]);
            Assert.False(view.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(PullChoice.Merge, false)]
    [InlineData(PullChoice.Rebase, true)]
    [InlineData(PullChoice.Ask, true)]
    public async Task ADivergedBranchIsBroughtTogetherAsTheSettingSaysAndThenPushed(PullChoice choice, bool rebase)
    {
        var reader = new WindowTests.Reader
        {
            Files = [], Branch = new("main", "origin/main", [], "0000") { Upstream = "origin/main", Ahead = 1, Behind = 3 }
        };
        var (window, _, workspace, sync) = await Open(ThemePreference.Light, reader);
        try
        {
            workspace.WhenDiverged = () => choice;
            sync.Head = "0000";
            reader.Compare = (ours, theirs, _) => Task.FromResult(new BranchComparison(ours, theirs)
                { Ahead = 1, Behind = 3, Base = new("00000001", [], "Ana", "2026-12-01", "Start") });
            sync.Diverged = "Orchard";
            sync.Integrate = () =>
            {
                reader.Branch = reader.Branch! with { Ahead = 2, Behind = 0 };
                return true;
            };
            Assert.Equal("Pull 3, then push 1", workspace.SyncText.Text);
            workspace.SyncButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (choice == PullChoice.Ask)
            {
                await WindowTests.WaitFor(() => workspace.PullReview.IsVisible && !workspace.IsBusy);
                Assert.Empty(sync.Integrations);
                workspace.PullReview.Rebase.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await WindowTests.WaitFor(() => sync.Pushes == 1 && !workspace.IsBusy);
            Assert.Equal(rebase, Assert.Single(sync.Integrations));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AMergeStartedElsewhereStopsTheCommitAndKeepsTheMessage()
    {
        var reader = new WindowTests.Reader { Files = [new("notes.txt", "M.")] };
        var (window, _, workspace, _) = await Open(ThemePreference.Light, reader);
        try
        {
            var changes = workspace.LocalView;
            changes.Model.Summary = "My own change";
            reader.Conflicts = new(GitOperation.Merge, "dev", []);

            await Click(window, workspace, changes.CommitButton);
            await WindowTests.WaitFor(() => changes.Conflicts.IsEffectivelyVisible && !workspace.IsBusy);
            Assert.Empty(reader.Writes);
            Assert.Equal("Finish or abort the merge first. Your message is kept.", changes.Conflicts.Problem.Text);
            Assert.Equal("Finish or abort the merge first.", ToolTip.GetTip(workspace.SyncButton));

            // Aborted in a terminal. Coming back to the window is enough to see it.
            reader.Conflicts = null;
            workspace.Refocused();
            await WindowTests.WaitFor(() => changes.CommitButton.IsEffectivelyVisible && !workspace.IsBusy);
            Assert.Equal("My own change", changes.Model.Summary);
            Assert.True(changes.Model.CanCommit);
            Assert.Empty(reader.Resolutions);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(GitOperation.Other, "Applying patches", "git am --abort")]
    [InlineData(GitOperation.Unknown, "Git is part way through something", "git status")]
    public async Task WorkThatCannotBeFinishedHereSaysWhatToRun(GitOperation operation, string title, string command)
    {
        var reader = new WindowTests.Reader { Files = [] };
        var (window, _, workspace, _) = await Open(ThemePreference.Light, reader);
        try
        {
            reader.Conflicts = new(operation, "the other side", []);
            workspace.Refocused();
            var view = workspace.LocalView.Conflicts;
            await WindowTests.WaitFor(() => view.IsEffectivelyVisible && !workspace.IsBusy);
            Assert.Equal(title, view.Title.Text);
            Assert.Contains(command, view.Hint.Text);
            Assert.False(view.Finish.IsVisible);
            Assert.False(view.Abort.IsVisible);
            Assert.False(workspace.SyncButton.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task APullThatConflictsStopsBeforeThePush()
    {
        var reader = new WindowTests.Reader
        {
            Files = [], Branch = new("main", "origin/main", [], "0000") { Upstream = "origin/main", Ahead = 1, Behind = 3 }
        };
        var (window, _, workspace, sync) = await Open(ThemePreference.Light, reader);
        try
        {
            workspace.WhenDiverged = () => PullChoice.Merge;
            sync.Diverged = "Orchard";
            sync.Integrate = () =>
            {
                (reader.Files, reader.Conflicts) = (Unmerged, Merging);
                return false;
            };
            await Click(window, workspace, workspace.SyncButton);
            await WindowTests.WaitFor(() => workspace.LocalView.Conflicts.IsEffectivelyVisible && !workspace.IsBusy);
            Assert.Equal(0, sync.Pushes);
        }
        finally
        {
            window.Close();
        }
    }
}
