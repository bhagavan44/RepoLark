using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using static RepoLark.Desktop.Tests.AccessibilitySample;

namespace RepoLark.Desktop.Tests;

// A repository that is read again by itself while the user is in the middle of something.
public class AutomaticRefreshTests
{
    private static int _branches;

    // Another program makes a branch, so everything is read again. Typing goes on meanwhile, and nothing else is touched.
    private static async Task ChangeAsync(AccessibilitySample sample, MainWindow window, Control focused, string typed = "")
    {
        var workspace = window.ActiveView!.Workspace;
        await IdleAsync(window);
        Assert.True(focused.IsFocused, $"{focused.Name} did not have the focus before, but {window.FocusManager!.GetFocusedElement()}");
        var name = $"elsewhere-{Interlocked.Increment(ref _branches)}";
        sample.Git(sample.Local, "branch", name);
        workspace.Changed(null);
        for (var i = 0; i < typed.Length; i++)
        {
            await Until(() => workspace.IsBusy || i > 0, "nothing was read");
            window.KeyTextInput(typed[i].ToString());
        }
        await Until(() => !workspace.IsBusy && workspace.Branches.Locals.Items.Cast<BranchRow>().Any(row => row.Name == name), "the new branch does not show");
        await Until(() => focused.IsFocused, $"{focused.Name} lost the focus to {window.FocusManager!.GetFocusedElement()}");
        await IdleAsync(window);
        Assert.True(focused.IsFocused);
    }

    private static async Task CommitAsync(MainWindow window, int index)
    {
        var workspace = window.ActiveView!.Workspace;
        workspace.Nav.SelectedIndex = 1;
        await IdleAsync(window);
        var history = workspace.HistoryView;
        await Until(() => history.History.ItemCount > index);
        history.History.SelectedIndex = index;
        await Until(() => history.Details.IsVisible && !workspace.IsBusy);
        await IdleAsync(window);
    }

    private static void Type(MainWindow window, TextBox box, string text)
    {
        box.Focus(NavigationMethod.Tab);
        box.SelectAll();
        window.KeyTextInput(text);
        Assert.Equal(text, box.Text);
    }

    [AvaloniaFact]
    public async Task AFormKeepsWhatIsTypedAndChosenAndTheFocus()
    {
        using var sample = new AccessibilitySample();
        var (window, workspace) = await sample.OpenAsync();
        try
        {
            // A stash.
            workspace.Nav.SelectedIndex = 3;
            var stash = workspace.StashForm;
            await Press(window, workspace.Stashes.Create, () => stash.IsVisible);
            stash.UntrackedBox.IsChecked = true;
            Type(window, stash.MessageBox, "Half");
            await ChangeAsync(sample, window, stash.MessageBox, " done");
            Assert.Equal(("Half done", true), (stash.MessageBox.Text, stash.Untracked));
            Assert.True(stash.Accept.IsEffectivelyEnabled);
            await Press(window, stash.Cancel, () => !stash.IsVisible);

            // A worktree on a new branch that is not to follow the one it starts from.
            workspace.Nav.SelectedIndex = 2;
            var tree = workspace.WorktreeForm;
            await Press(window, workspace.Branches.WorktreeList.Add, () => tree.IsVisible);
            tree.Fresh.IsChecked = true;
            tree.Source.SelectedItem = tree.Source.Items.Cast<WorktreeSource>().First(source => source.Start.CanFollow);
            tree.FollowBox.IsChecked = false;
            Type(window, tree.NameBox, "min");
            var folder = Path.Combine(sample.Folder, "place");
            tree.FolderBox.Text = folder;
            await ChangeAsync(sample, window, tree.NameBox, "e");
            Assert.Equal(("mine", folder, false, true), (tree.NameBox.Text, tree.FolderBox.Text, tree.FollowBox.IsChecked, tree.Source.SelectedItem is WorktreeSource { Start.CanFollow: true }));
            tree.NameBox.Text = "";
            await ChangeAsync(sample, window, tree.NameBox);
            Assert.Equal("", tree.NameBox.Text);
            await Press(window, tree.Cancel, () => !tree.IsVisible);

            // A branch from a commit.
            await CommitAsync(window, 1);
            var details = workspace.HistoryView.Details;
            var branch = workspace.NewBranch;
            await Press(window, details.BranchButton, () => branch.IsVisible);
            branch.SwitchBox.IsChecked = false;
            Type(window, branch.NameBox, "topi");
            var start = branch.Start;
            await ChangeAsync(sample, window, branch.NameBox, "c");
            Assert.Equal(("topic", false, start), (branch.NameBox.Text, branch.SwitchBox.IsChecked, branch.Start));
            branch.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // The one way of a reset that asks twice.
            await CommitAsync(window, 1);
            var reset = workspace.ResetReview;
            await Press(window, details.ResetButton, () => reset.IsVisible);
            reset.Hard.IsChecked = true;
            reset.Confirm.IsChecked = true;
            reset.Confirm.Focus(NavigationMethod.Tab);
            await ChangeAsync(sample, window, reset.Confirm);
            Assert.Equal((ResetMode.Hard, true, true), (reset.Mode, reset.Hard.IsChecked, reset.Confirm.IsChecked));
            Assert.True(reset.IsVisible);
            await Press(window, reset.Cancel, () => !reset.IsVisible);

            // A push to another branch.
            var push = workspace.PushReview;
            await Press(window, workspace.SyncButton, () => push.IsVisible);
            Type(window, push.TargetBox, "side");
            await Until(() => push.Push.IsEffectivelyEnabled && push.Push.IsVisible, "the other branch was not read");
            push.FollowBox.IsChecked = false;
            await ChangeAsync(sample, window, push.TargetBox, "ways");
            Assert.Equal(("sideways", false), (push.TargetBox.Text, push.FollowBox.IsChecked));
            await Press(window, push.Cancel, () => !push.IsVisible);

            // A commit message, and what the history is searched for.
            workspace.Nav.SelectedIndex = 0;
            await IdleAsync(window);
            var summary = workspace.LocalView.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "CommitSubject");
            Type(window, summary, "Tidy");
            await ChangeAsync(sample, window, summary, " up");
            Assert.Equal("Tidy up", summary.Text);
            workspace.Nav.SelectedIndex = 1;
            await IdleAsync(window);
            var filter = workspace.HistoryView.HistoryFilter;
            Type(window, filter, "side");
            await ChangeAsync(sample, window, filter);
            window.KeyTextInput("b");
            Assert.Equal("sideb", filter.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AnEditOfCommitsKeepsItsOrderAndMessage()
    {
        using var sample = new AccessibilitySample();
        sample.Git(sample.Local, "add", "--all");
        sample.Git(sample.Local, "commit", "--quiet", "-m", "Write ideas down");
        var (window, workspace) = await sample.OpenAsync();
        try
        {
            await CommitAsync(window, 2);
            var edit = workspace.EditCommits;
            await Press(window, workspace.HistoryView.Details.EditButton, () => edit.IsVisible);
            edit.Order.SelectedIndex = 0;
            edit.Down.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Type(window, edit.MessageBox, "Note idea");
            var order = edit.Steps.Select(step => step.Commit).ToArray();
            await ChangeAsync(sample, window, edit.MessageBox, "s");
            Assert.True(edit.IsVisible);
            Assert.Equal(order, edit.Steps.Select(step => step.Commit));
            Assert.Equal("Note ideas", edit.MessageBox.Text);
            Assert.Contains(edit.Steps, step => step.Message == "Note ideas");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AResolutionKeepsItsChoicesAndTheTextBeingEdited()
    {
        using var sample = new AccessibilitySample(changes: false);
        sample.GitExpecting(1, sample.Local, "merge", "feature/login");
        var (window, workspace) = await sample.OpenAsync();
        try
        {
            var resolver = workspace.LocalView.Resolver;
            var here = workspace.LocalView.Conflicts.Files.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Resolve here…"));
            await Press(window, here, () => resolver.Draft != null);
            resolver.TakeMine.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var chosen = resolver.Draft!.Text();
            var row = window.FocusManager!.GetFocusedElement() as Control;
            Assert.NotNull(row);
            await ChangeAsync(sample, window, row);
            Assert.Equal((chosen, 0), (resolver.Draft.Text(), resolver.Draft.Left));
            await Press(window, resolver.Edit, () => resolver.Editing);
            Type(window, resolver.Editor, "both");
            await ChangeAsync(sample, window, resolver.Editor, " sides");
            Assert.True(resolver.Editing);
            Assert.Equal("both sides", resolver.Editor.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AStashDroppedInATerminalLeavesTheList()
    {
        using var sample = new AccessibilitySample();
        sample.Git(sample.Local, "stash", "push", "--quiet", "-m", "Newest");
        var (window, workspace) = await sample.OpenAsync();
        try
        {
            workspace.Nav.SelectedIndex = 3;
            await Until(() => workspace.IsWatching && workspace.Stashes.StashList.ItemCount == 2);
            await IdleAsync(window);
            // What was read just now is not told from a change in the same moment.
            await Task.Delay(50, TestContext.Current.CancellationToken);
            sample.Git(sample.Local, "stash", "drop", "--quiet", "stash@{1}");
            await Until(() => workspace.Stashes.StashList.ItemCount == 1, "the dropped stash is still listed");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task WhatIsTypedToSearchTheHistoryArrives()
    {
        using var sample = new AccessibilitySample();
        var (window, workspace) = await sample.OpenAsync();
        try
        {
            workspace.Nav.SelectedIndex = 1;
            await IdleAsync(window);
            var filter = workspace.HistoryView.HistoryFilter;
            Type(window, filter, "sebar");
            filter.SelectionStart = filter.SelectionEnd = filter.CaretIndex = 1;
            await ChangeAsync(sample, window, filter, "id");
            Assert.Equal(("sidebar", 3), (filter.Text, filter.CaretIndex));
            Assert.Equal(2, workspace.HistoryView.History.ItemCount);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AnOpenCommitStaysAsItIsWhileItIsListed()
    {
        using var sample = new AccessibilitySample();
        sample.Write("long.txt", string.Join('\n', Enumerable.Range(1, 300)));
        sample.Write("other.txt", "other\n");
        sample.Git(sample.Local, "add", "long.txt", "other.txt");
        sample.Git(sample.Local, "commit", "--quiet", "-m", "Count", "--", "long.txt", "other.txt");
        var (window, workspace) = await sample.OpenAsync();
        try
        {
            var history = workspace.HistoryView;
            var details = history.Details;
            string? Chosen() => (history.History.SelectedItem as HistoryRow)?.Commit.Subject;
            await CommitAsync(window, 0);

            // In the list.
            var row = history.History.ContainerFromIndex(0)!;
            row.Focus(NavigationMethod.Tab);
            var files = details.CommitFiles.ItemsSource;
            sample.Git(sample.Local, "branch", "beside");
            workspace.Changed(null);
            await Until(() => workspace.IsBusy);
            await Until(() => !workspace.IsBusy && details.CommitLabels.Items.Cast<RefChip>().Any(chip => chip.Name == "beside"), "the new branch is not among the labels");
            await IdleAsync(window);
            Assert.Same(files, details.CommitFiles.ItemsSource);
            Assert.Equal("Count", Chosen());
            Assert.True(history.History.ContainerFromIndex(0)!.IsFocused);

            // In a diff, while a commit comes in above.
            details.CommitFiles.SelectedIndex = 0;
            await Until(() => details.CommitDiff is { IsVisible: true, HasContent: true } && !workspace.IsBusy);
            await IdleAsync(window);
            var diff = details.CommitDiff;
            diff.DiffLines.SelectedIndex = 150;
            diff.DiffLines.ScrollIntoView(150);
            window.UpdateLayout();
            var line = diff.DiffLines.ContainerFromIndex(150)!;
            line.Focus(NavigationMethod.Tab);
            var place = (diff.Offset, details.CommitFiles.Open);
            Assert.True(place.Offset.Y > 0);
            sample.Git(sample.Local, "commit", "--quiet", "--allow-empty", "-m", "Later");
            await ChangeAsync(sample, window, line);
            Assert.Equal(place, (diff.Offset, details.CommitFiles.Open));
            Assert.Equal((150, "Count", 1), (diff.DiffLines.SelectedIndex, Chosen(), history.History.SelectedIndex));

            // Another file, chosen while everything is read.
            details.ClearDiff();
            sample.Git(sample.Local, "branch", "aside");
            workspace.Changed(null);
            await Until(() => workspace.IsBusy);
            details.CommitFiles.SelectedIndex = 1;
            await Until(() => diff is { IsVisible: true, HasContent: true } && !workspace.IsBusy, "the file did not open");
            Assert.Equal("other.txt", details.CommitFiles.Open?.Path);

            // Another commit.
            details.ClearDiff();
            await IdleAsync(window);
            sample.Git(sample.Local, "branch", "away");
            workspace.Changed(null);
            await Until(() => workspace.IsBusy);
            history.History.SelectedIndex = 2;
            await Until(() => !workspace.IsBusy && (details.DataContext as Commit)?.Subject == "Explain the sidebar", "the commit did not open");
            Assert.True(details.IsVisible);

            // One that is gone closes.
            await CommitAsync(window, 0);
            Assert.Equal("Later", Chosen());
            sample.Git(sample.Local, "reset", "--quiet", "--soft", "HEAD~1");
            await Until(() => !details.IsVisible && !workspace.IsBusy, "the commit is gone, and its details are not");
            Assert.Null(Chosen());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ALongHistoryKeepsItsPlace()
    {
        using var sample = new AccessibilitySample();
        for (var i = 0; i < 220; i++) sample.Git(sample.Local, "commit", "--quiet", "--allow-empty", "-m", $"Step {i}");
        var (window, workspace) = await sample.OpenAsync();
        try
        {
            workspace.Nav.SelectedIndex = 1;
            await IdleAsync(window);
            var (history, list) = (workspace.HistoryView, workspace.HistoryView.History);
            await Press(window, history.More, () => list.ItemCount > 210);
            var loaded = list.ItemCount;
            list.ScrollIntoView(205);
            await IdleAsync(window);
            list.SelectedIndex = 205;
            await Until(() => history.Details.IsVisible && !workspace.IsBusy);
            await IdleAsync(window);
            list.ContainerFromIndex(205)!.Focus(NavigationMethod.Tab);
            var (subject, y) = (((HistoryRow)list.SelectedItem!).Commit.Subject, list.Scroll!.Offset.Y);
            sample.Git(sample.Local, "commit", "--quiet", "--allow-empty", "-m", "Later");
            workspace.Changed(null);
            await Until(() => ((HistoryRow)list.Items[0]!).Commit.Subject == "Later" && !workspace.IsBusy);
            await IdleAsync(window);
            Assert.True(list.ItemCount >= loaded);
            Assert.Equal((206, subject, y + 48), (list.SelectedIndex, ((HistoryRow)list.SelectedItem!).Commit.Subject, list.Scroll.Offset.Y));
            Assert.True(history.Details.IsVisible);
            Assert.True(list.ContainerFromIndex(206)!.IsFocused);
        }
        finally { window.Close(); }
    }
}
