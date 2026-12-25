using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;
using static RepoLark.Desktop.Tests.AccessibilitySample;

namespace RepoLark.Desktop.Tests;

// Where one view leads to another, or holds a part that others have too.
public class CombinedViewsTests
{
    private static async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(AccessibilitySample sample, SettingsStore settings)
    {
        var window = await ShowAsync(settings: settings);
        (window.Width, window.Height) = (1600, 900);
        await window.OpenAsync(new(sample.Local));
        await IdleAsync(window);
        return (window, window.ActiveView!.Workspace);
    }

    private static async Task GoAsync(MainWindow window, int view)
    {
        window.ActiveView!.Workspace.Nav.SelectedIndex = view;
        await IdleAsync(window);
    }

    private static async Task OpenFileAsync(MainWindow window, CommitView details, int index = 0)
    {
        details.CommitFiles.SelectedIndex = index;
        await Until(() => details.CommitDiff is { IsVisible: true, HasContent: true });
        await IdleAsync(window);
    }

    [AvaloniaFact]
    public async Task TheDiffOfAStashCanBeSplit()
    {
        using var sample = new AccessibilitySample();
        var settings = new SettingsStore();
        var (window, workspace) = await OpenAsync(sample, settings);
        try
        {
            await GoAsync(window, 3);
            var details = workspace.Stashes.Details;
            workspace.Stashes.StashList.SelectedIndex = 0;
            await Until(() => details.IsVisible);
            await OpenFileAsync(window, details);
            var diff = details.CommitDiff;
            Assert.DoesNotContain(diff.DiffLines.Items, row => row is SplitRow);
            diff.SplitLines.IsChecked = true;
            diff.SplitLines.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await IdleAsync(window);
            Assert.True(settings.State.SplitDiffs);
            Assert.Contains(diff.DiffLines.Items, row => row is SplitRow);
            WindowTests.Capture(window, "stash-split");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ThePreviewOfASplitDiffHasNoScrollBarForItsLines()
    {
        using var sample = new AccessibilitySample();
        var path = Path.Combine(sample.Local, "model.bin");
        File.WriteAllBytes(path, FileContentTests.Pointer([1, 2, 3]));
        sample.Git(sample.Local, "add", "model.bin");
        sample.Git(sample.Local, "commit", "--quiet", "-m", "Add a model");
        File.WriteAllBytes(path, FileContentTests.Pointer([1, 2, 3, 4]));
        var (window, workspace) = await OpenAsync(sample, new() { State = new() { SplitDiffs = true, WrapLines = false } });
        try
        {
            var changes = workspace.LocalView;
            var diff = changes.WorkingDiff;
            changes.Select(changes.Model.Files.Single(entry => entry.File.Path == "model.bin"));
            await Until(() => diff is { HasContent: true, ShowsContent: true, Contents.IsReading: false });
            await IdleAsync(window);
            Assert.False(diff.Sideways.IsVisible);
            void Toggle()
            {
                diff.ContentToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
            }
            Toggle();
            Assert.Contains(diff.DiffLines.Items, row => row is SplitRow);
            Assert.True(diff.Sideways.IsVisible);
            Toggle();
            Assert.True(diff.ShowsContent);
            Assert.False(diff.Sideways.IsVisible);
            // Another size fits the lines again, which are not on screen.
            window.Width = 1500;
            window.UpdateLayout();
            Assert.False(diff.Sideways.IsVisible);
        }
        finally { window.Close(); }
    }

    private static Commit Of(object row) => row is SearchRow found ? found.Row.Commit : ((LineRow)row).Commit;

    // From Branches, where the history was not read yet, and from History.
    [AvaloniaTheory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    public async Task AFileOfARecoveredCommitLeadsToItsHistoryAndItsLines(bool lines, int from)
    {
        using var sample = new AccessibilitySample(changes: false);
        var (window, workspace) = await OpenAsync(sample, new());
        try
        {
            var history = workspace.HistoryView;
            await GoAsync(window, from);
            await Press(window, from == 2 ? workspace.Branches.RecoverButton : history.RecoverLink, () => history.Recover.IsEffectivelyVisible);
            await Until(() => history.Recover.Entries.ItemCount > 1);
            var lost = sample.Git(sample.Local, "rev-parse", "feature/login");
            var row = history.Recover.Entries.Items.Cast<RecoverRow>().First(row => row.Id == lost);
            history.Recover.Entries.SelectedItem = row;
            await Until(() => history.Details.IsVisible && !workspace.IsBusy);
            await OpenFileAsync(window, history.Details);
            await Press(window, lines ? workspace.CommitLineAuthors : workspace.CommitFileHistory, () => history.Top != null);
            var list = (Control)history.Top!;
            await Until(() => list is HistorySearchView { Model.Searching: false } or LineAuthorsView { Model.Reading: false });
            await IdleAsync(window);
            Assert.True(list.IsEffectivelyVisible);
            Assert.False(history.Recovering);
            await Until(() => list.IsKeyboardFocusWithin, $"the focus is on {window.FocusManager!.GetFocusedElement()}");

            // Its commits are ordinary ones again, and the way back is the history.
            var (results, back) = list is HistorySearchView search ? (search.Results, search.BackButton) : (((LineAuthorsView)list).Lines, ((LineAuthorsView)list).BackButton);
            Assert.Equal("← History", back.Content);
            results.SelectedIndex = results.SelectedIndex == 0 ? 1 : 0;
            await Until(() => history.Details.IsVisible && !workspace.IsBusy);
            await IdleAsync(window);
            Assert.Null(history.Details.BaseId);
            Assert.True(history.Details.BranchButton.IsEffectivelyVisible && history.Details.ResetButton.IsEffectivelyVisible);
            await Press(window, back, () => history.Top == null);
            await Until(() => history.History.IsEffectivelyVisible && history.History.ItemCount > 0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActionsOnACommitOfAFileMeanThatCommit(bool lines)
    {
        using var sample = new AccessibilitySample();
        // Everything is offered from a clean working tree.
        sample.Git(sample.Local, "add", "--all");
        sample.Git(sample.Local, "commit", "--quiet", "-m", "Write ideas down");
        var (window, workspace) = await OpenAsync(sample, new());
        try
        {
            await GoAsync(window, 1);
            var (history, details) = (workspace.HistoryView, workspace.HistoryView.Details);
            await Until(() => history.History.ItemCount > 0);
            history.History.SelectedIndex = 0;
            await Until(() => details.IsVisible && !workspace.IsBusy);
            await OpenFileAsync(window, details, details.CommitFiles.Items.Cast<object>().ToList().FindIndex(file => file.ToString()!.Contains("Sidebar.cs")));
            await Press(window, lines ? workspace.CommitLineAuthors : workspace.CommitFileHistory, () => history.Top != null);
            await Until(() => history.Top is HistorySearchView { Model.Searching: false } or LineAuthorsView { Model.Reading: false });
            await IdleAsync(window);

            var expected = sample.Git(sample.Local, "log", "--format=%H", "--grep=Add the sidebar");
            var results = history.Top is HistorySearchView search ? search.Results : ((LineAuthorsView)history.Top!).Lines;
            results.SelectedItem = results.Items.Cast<object>().First(row => Of(row).Id == expected);
            await Until(() => details.IsVisible && !workspace.IsBusy && (details.DataContext as Commit)?.Id == expected);
            await IdleAsync(window);

            await Press(window, details.BranchButton, () => workspace.NewBranch.IsVisible);
            Assert.Equal(expected, workspace.NewBranch.Start!.Commit);
            await Press(window, details.TagButton, () => workspace.RefForm.IsVisible);
            Assert.Contains(expected[..8], workspace.RefForm.GetText());
            await Press(window, details.ResetButton, () => workspace.ResetReview.IsVisible);
            Assert.Contains(expected[..8], workspace.ResetReview.GetText());
            await Press(window, details.EditButton, () => workspace.EditCommits.IsVisible);
            Assert.Equal(expected, workspace.EditCommits.Steps[0].Commit);
            await Press(window, workspace.EditCommits.Cancel, () => !workspace.EditCommits.IsVisible);
            Commit? asked = null;
            details.CherryPickRequested += (commit, _, _) => asked = commit;
            ((MenuFlyout)details.CherryPickButton.Flyout!).Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(expected, asked?.Id);
            await IdleAsync(window);

            // Without a writer, nothing is offered that writes.
            workspace.Writer = null;
            var other = results.Items.Cast<object>().First(row => Of(row).Id != expected);
            results.SelectedItem = other;
            await Until(() => details.IsVisible && !workspace.IsBusy && details.DataContext is Commit commit && commit.Id != expected);
            Assert.All(new Control[] { details.BranchButton, details.TagButton, details.ResetButton, details.EditButton, details.CherryPickButton, details.RevertButton },
                button => Assert.False(button.IsEffectivelyVisible));
        }
        finally { window.Close(); }
    }
}

file static class Texts
{
    public static string GetText(this Control view) => string.Join('\n', Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(view)
        .OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(AccessibilityAudit.TextOf));
}
