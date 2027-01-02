using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class RefTests
{
    private static readonly string Main = new('a', 40), Old = new('b', 40), Mine = new('c', 40), Object = new('d', 40);

    private static LocalBranch Branch(string name, string tip, int ahead = 0) => new(name, tip) { BaseAhead = ahead, BaseBehind = 0 };

    // Changes what the reader lists, the way Git would.
    private sealed class Editor(WindowTests.Reader reader) : IRefEditor, ITagReader
    {
        public Exception? Error { get; set; }
        public string? Note { get; set; }
        public TagDetails? Tag { get; set; }
        public TaskCompletionSource? Hold { get; set; }

        private void Write(string name)
        {
            reader.Writes.Add(name);
            if (Error != null) throw Error;
        }

        private void Rename(string from, string to)
        {
            reader.Report = reader.Report! with
            {
                Branches = reader.Report.Branches.Select(b => b.Name == from ? b with { Name = to } : b).ToArray()
            };
            if (reader.Current == from) reader.Current = to;
        }

        public Task<RenamedBranch> RenameBranchAsync(Repository trustedRoot, BranchRename request, CancellationToken token)
        {
            Write($"rename {request.Name} {request.To} at {request.Tip[..8]}");
            Rename(request.Name, request.To);
            return Task.FromResult(new RenamedBranch(request.Name, request.To, request.Tip) { Problem = Note });
        }

        public Task UndoRenameBranchAsync(Repository trustedRoot, RenamedBranch renamed, CancellationToken token)
        {
            Write($"rename back {renamed.Name} {renamed.From}");
            Rename(renamed.Name, renamed.From);
            return Task.CompletedTask;
        }

        public Task<DeletedBranch> DeleteMissingAsync(Repository trustedRoot, string baseRef, string baseTip,
            LocalBranch branch, CancellationToken token)
        {
            Assert.Equal(Main, baseTip);
            return DeleteBranchAsync(trustedRoot, baseRef, branch, token);
        }

        public Task<DeletedBranch> DeleteBranchAsync(Repository trustedRoot, string baseRef, LocalBranch branch, CancellationToken token)
        {
            Write($"delete {branch.Name} at {branch.Tip[..8]} on {baseRef}");
            reader.Report = reader.Report! with { Branches = reader.Report.Branches.Where(b => b != branch).ToArray() };
            return Task.FromResult(new DeletedBranch(branch.Name, branch.Tip, []));
        }

        public Task<string> CreateTagAsync(Repository trustedRoot, TagRequest request, CancellationToken token)
        {
            Write($"tag {request.Name} at {request.Start.Commit[..8]}{(request.Message == null ? "" : $" saying {request.Message}")}");
            Set(request.Name, request.Start.Commit);
            return Task.FromResult(Object);
        }

        public Task DeleteTagAsync(Repository trustedRoot, string name, string holds, CancellationToken token)
        {
            Write($"delete tag {name} holding {holds[..8]}");
            reader.Tags = reader.Tags.Where(tag => tag != name).ToArray();
            reader.RefCommits.Remove("refs/tags/" + name);
            return Task.CompletedTask;
        }

        public Task RestoreTagAsync(Repository trustedRoot, string name, string holds, CancellationToken token)
        {
            Write($"restore tag {name} holding {holds[..8]}");
            Set(name, Main);
            return Task.CompletedTask;
        }

        private void Set(string name, string commit)
        {
            reader.Tags = [name, .. reader.Tags];
            reader.RefCommits["refs/tags/" + name] = commit;
        }

        public async Task<TagDetails?> TagAsync(Repository trustedRoot, string name, CancellationToken token)
        {
            if (Hold != null) await Hold.Task;
            return Tag;
        }
    }

    private static WindowTests.Reader Repository() => new()
    {
        Files = [new("src/a.cs", ".M")],
        Report = new("refs/remotes/origin/main", "main",
        [
            Branch("main", Main) with { Upstream = "origin/main", Ahead = 0, Behind = 0 },
            Branch("feat/small-windows", Mine, 2) with { Upstream = "origin/feat/small-windows", Ahead = 1, Behind = 0 },
            Branch("done", Old) with { Upstream = "origin/done", Ahead = 0, Behind = 0 },
            Branch("mine", Mine, 1) with { Upstream = "done" },
            Branch("elsewhere", Old) with { Worktree = "C:/other" }
        ]),
        RefCommits = new() { ["refs/remotes/origin/main"] = Main, ["refs/tags/v1.2.4"] = Main },
        Compare = (ours, theirs, _) => Task.FromResult(ours == Mine
            ? new BranchComparison(ours, theirs)
            {
                Ahead = 1, OnlyOurs = [new(Mine, [Old], "Avery Chen", "2026-06-12", "Try a wider sidebar")],
                Base = new(Old, [], "Avery Chen", "2026-06-11", "Tidy the toolbar")
            }
            : new BranchComparison(ours, theirs) { Behind = 1, Base = new(ours, [], "Avery Chen", "2026-06-11", "Tidy the toolbar") })
    };

    [AvaloniaFact]
    public async Task MissingUpstreamsAreFilteredAndReviewedBeforeDeletion()
    {
        var reader = Repository();
        reader.Report = reader.Report! with
        {
            Branches = reader.Report.Branches.Select(b => b.Name == "done"
                ? b with { Ahead = null, Behind = null } : b).ToArray()
        };
        using var screen = new Screen(reader);
        await screen.OpenAsync(2);
        var view = screen.Workspace.Branches;
        Assert.False(view.Cleanup.IsVisible);
        view.MissingOnly.IsChecked = true;
        screen.Window.UpdateLayout();
        Assert.Equal(["done", "mine"], BranchTests.Rows(view.Locals).Select(row => row.Name));
        screen.Capture("missing-upstreams");
        var review = view.Locals.GetVisualDescendants().OfType<Button>().Single(b =>
            b.Content is "Review deletion…" && b.DataContext is BranchRow { Name: "done" });
        await screen.ClickAsync(review);
        Assert.Equal("Delete done?", screen.Workspace.BranchDelete.Title.Text);
        Assert.Empty(reader.Writes);
        await screen.ClickAsync(screen.Workspace.BranchDelete.Delete);
        Assert.Equal("delete done at bbbbbbbb on refs/remotes/origin/main", reader.Writes[^1]);
    }

    [AvaloniaFact]
    public async Task MissingUpstreamWithExtraCommitsSaysSoBeforeDeletion()
    {
        var reader = Repository();
        using var screen = new Screen(reader);
        await screen.OpenAsync(2);
        var review = screen.Workspace.BranchDelete;
        await screen.ChooseAsync("mine", "Delete…");
        Assert.Contains("1 commit is not in origin/main", review.EffectText.Text);
        Assert.False(review.Details.IsVisible);
        Assert.True(review.Delete.IsEnabled);
        screen.Capture("missing-upstream-review");
        await screen.ClickAsync(review.Cancel);
        Assert.False(review.IsVisible);
        Assert.Empty(reader.Writes);
        await screen.ChooseAsync("mine", "Delete…");
        await screen.ClickAsync(review.Delete);
        Assert.Equal("delete mine at cccccccc on refs/remotes/origin/main", reader.Writes[^1]);
    }

    private sealed class Screen : IDisposable
    {
        public Screen(WindowTests.Reader reader, ThemePreference theme = ThemePreference.Light)
        {
            Window = new MainWindow(reader, settings: new SettingsStore { State = new() { Theme = theme } });
            Git = new(reader);
            Window.Show();
        }

        public MainWindow Window { get; }
        public Editor Git { get; }
        public WorkspaceView Workspace { get; private set; } = null!;

        public async Task OpenAsync(int view)
        {
            await Window.OpenAsync(new("Projects/Orchard"));
            Workspace = Window.ActiveView!.Workspace;
            (Workspace.RefEditor, Workspace.TagReader) = (Git, Git);
            Workspace.Nav.SelectedIndex = view;
            await IdleAsync();
        }

        public async Task IdleAsync()
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await WindowTests.WaitFor(() => !Workspace.IsBusy);
            Window.UpdateLayout();
        }

        public async Task ClickAsync(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await IdleAsync();
        }

        public Button More(string name) => Workspace.Branches.GetVisualDescendants().OfType<Button>()
            .Single(b => AutomationProperties.GetName(b) == $"More actions for {name}");

        public async Task ChooseAsync(string name, string item)
        {
            More(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await PickAsync(item);
        }

        public async Task PickAsync(string item)
        {
            var menu = Workspace.Branches.RowMenu!;
            menu.Items.Cast<MenuItem>().Single(i => (string)i.Header! == item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
            await IdleAsync();
        }

        public void Capture(string name) => WindowTests.Capture(Window, name);
        public void Dispose() => Window.Close();
    }

    [AvaloniaTheory]
    [InlineData("main", "refs/heads/main", "aaaaaaaa")]
    [InlineData("done", "refs/heads/done", "bbbbbbbb")]
    [InlineData("origin/main", "refs/remotes/origin/main", "aaaaaaaa")]
    [InlineData("v1.2.4", "refs/tags/v1.2.4", "aaaaaaaa")]
    public async Task CreatesAnIndependentBranchFromTheRowMenu(string name, string reference, string tip)
    {
        var reader = Repository();
        using var screen = new Screen(reader);
        await screen.OpenAsync(2);
        await screen.ChooseAsync(name, "New branch…");
        var form = screen.Workspace.NewBranch;
        Assert.Equal(reference, form.Start?.Ref);
        Assert.True(form.NameBox.IsFocused);
        Assert.True(string.IsNullOrEmpty(form.NameBox.Text));
        Assert.Equal(name == "origin/main", form.FollowBox.IsVisible);
        Assert.False(form.FollowBox.IsChecked);
        form.NameBox.Text = "feature/new";
        await screen.ClickAsync(form.Create);
        Assert.Equal($"create feature/new at {tip} from {name} switching", reader.Writes[^1]);
    }

    private static string[] Facts(WorkspaceView workspace) =>
        workspace.RefReview.Facts.Items.Cast<RefFact>().Select(fact => fact.Automation).ToArray();

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task RenamesABranchFromItsMenu(ThemePreference theme)
    {
        var reader = Repository();
        using var screen = new Screen(reader, theme);
        await screen.OpenAsync(2);
        var (workspace, window) = (screen.Workspace, screen.Window);
        var form = workspace.RefForm;

        // The keyboard reaches the menu, and what it opens.
        var more = screen.More("done");
        more.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(["New branch…", "Rename…", "New tag…", "Delete…"], workspace.Branches.RowMenu!.Items.Cast<MenuItem>().Select(i => i.Header));
        window.UpdateLayout();
        screen.Capture($"{theme}-ref-menu");
        await screen.PickAsync("Rename…");
        Assert.True(form.NameBox.IsFocused);
        Assert.Equal(("Rename done", "done"), (form.Title.Text, form.NameBox.Text));
        Assert.False(form.Accept.IsEnabled);
        Assert.False(form.NameProblem.IsVisible);
        Assert.False(form.MessageBox.IsVisible);
        Assert.Equal("It keeps following origin/done, so Pull and Push still use that name. Nothing changes on the remote. "
            + "mine follows it under the old name, and will be without an upstream until you set it again.", form.EffectText.Text);
        form.NameBox.Text = "main";
        Assert.Equal("A branch named main already exists.", form.NameProblem.Text);
        window.UpdateLayout();
        screen.Capture($"{theme}-ref-rename");

        // A refusal keeps the name that was typed.
        screen.Git.Error = new RefusedException("done has moved.");
        form.NameBox.Text = "finished";
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await screen.IdleAsync();
        Assert.Equal(("done has moved.", "finished"), (form.Problem.Text, form.NameBox.Text));
        screen.Git.Error = null;
        await screen.ClickAsync(form.Accept);
        Assert.Equal("rename done finished at bbbbbbbb", reader.Writes[^1]);
        Assert.False(form.IsVisible);
        Assert.Equal("Renamed done to finished. It still follows origin/done.", workspace.BarText.Text);
        Assert.Contains(BranchTests.Rows(workspace.Branches.Locals), row => row.Name == "finished");
        await screen.ClickAsync(workspace.BarAction);
        Assert.Equal("rename back finished done", reader.Writes[^1]);
        Assert.Equal("The branch is named done again.", workspace.BarText.Text);

        await screen.ChooseAsync("feat/small-windows", "Rename…");
        Assert.StartsWith("You are on this branch, and stay on it.", form.EffectText.Text);
        // Only one question is open at a time, and Escape closes it.
        workspace.AskForBranch(new(Main), null, null);
        Assert.False(form.IsVisible);
        await screen.ChooseAsync("elsewhere", "Rename…");
        Assert.False(workspace.NewBranch.IsVisible);
        Assert.StartsWith("It is checked out in C:/other, which stays on it under the new name. It follows no other branch", form.EffectText.Text);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(form.IsVisible);

        screen.Git.Note = "could not lock config file";
        await screen.ChooseAsync("done", "Rename…");
        form.NameBox.Text = "finished";
        await screen.ClickAsync(form.Accept);
        Assert.Equal("done is now finished, but Git could not finish the rename. Check what the branch follows.", workspace.Problem.Text);
        Assert.Equal("could not lock config file", workspace.Problem.Detail);
        Assert.Equal("Renamed done to finished.", workspace.BarText.Text);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task AsksBeforeDeletingABranch(ThemePreference theme)
    {
        var reader = Repository();
        reader.Report = reader.Report! with
        {
            Branches = reader.Report.Branches.Select(b => b.Name == "mine" ? b with { Upstream = null } : b).ToArray()
        };
        using var screen = new Screen(reader, theme);
        await screen.OpenAsync(2);
        var workspace = screen.Workspace;
        var review = workspace.BranchDelete;

        await screen.ChooseAsync("done", "Delete…");
        Assert.Equal(("Delete done?", "Every commit on it is in origin/main. Only the branch on this computer is deleted. "
            + "Any copy on a remote stays."), (review.Title.Text, review.EffectText.Text));
        Assert.False(review.Details.IsVisible);
        Assert.True(review.Cancel.IsFocused);
        Assert.True(review.Delete.IsEnabled);
        Assert.Empty(reader.Writes);
        screen.Capture($"{theme}-ref-delete");
        await screen.ClickAsync(review.Delete);
        Assert.Equal("delete done at bbbbbbbb on refs/remotes/origin/main", reader.Writes[^1]);
        Assert.False(review.IsVisible);
        Assert.Equal("Deleted done from this computer.", workspace.BarText.Text);
        Assert.DoesNotContain(BranchTests.Rows(workspace.Branches.Locals), row => row.Name == "done");
        await screen.ClickAsync(workspace.BarAction);
        Assert.Equal("restore branches done", reader.Writes[^1]);

        async Task Blocked(string name, string reason)
        {
            await screen.ChooseAsync(name, "Delete…");
            Assert.Equal(reason, review.Blocked.Text);
            Assert.False(review.Delete.IsVisible || review.Delete.IsEnabled || review.EffectText.IsVisible);
        }
        await Blocked("mine", "1 commit on mine is not in origin/main. This branch must be merged before deletion.");
        screen.Capture($"{theme}-ref-delete-blocked");
        await Blocked("feat/small-windows", "You are on feat/small-windows. Switch to another branch first.");
        await Blocked("elsewhere", "elsewhere is checked out in another working tree, so it cannot be deleted.");
        await Blocked("main", "main is the default branch, so it is not deleted.");
        // Escape gives the focus back to the row.
        screen.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(review.IsVisible);
        Assert.True(screen.More("main").IsFocused);
    }

    [AvaloniaFact]
    public async Task ARefusedDeletionClosesTheDialogAndIsSaidInTheView()
    {
        var reader = Repository();
        using var screen = new Screen(reader);
        await screen.OpenAsync(2);
        screen.Git.Error = new RefusedException("done has moved.");
        await screen.ChooseAsync("done", "Delete…");
        await screen.ClickAsync(screen.Workspace.BranchDelete.Delete);
        Assert.False(screen.Workspace.BranchDelete.IsVisible);
        Assert.Equal("done has moved.", screen.Workspace.Branches.Problem.Text);
    }

    [AvaloniaFact]
    public async Task ABranchThatMovesWhileItIsReviewedCannotBeDeleted()
    {
        var reader = Repository();
        using var screen = new Screen(reader);
        await screen.OpenAsync(2);
        await screen.ChooseAsync("done", "Delete…");
        reader.Report = reader.Report! with { Branches = reader.Report.Branches.Select(b => b.Name == "done" ? b with { Tip = Mine } : b).ToArray() };
        screen.Workspace.Reload();
        await screen.IdleAsync();
        Assert.Equal("done or the default branch changed since this was read. Close this and look again.", screen.Workspace.BranchDelete.Blocked.Text);
        Assert.False(screen.Workspace.BranchDelete.Delete.IsEnabled);

        // Without a default branch nothing counts as merged.
        reader.Report = reader.Report with { Base = null, BaseName = null };
        screen.Workspace.Reload();
        await screen.IdleAsync();
        await screen.ChooseAsync("done", "Delete…");
        Assert.StartsWith("The remote does not record a default branch", screen.Workspace.BranchDelete.Blocked.Text);
        Assert.Empty(reader.Writes);
    }

    [AvaloniaFact]
    public async Task AWorkflowStageIsKeptAndSaysSoWhenRenamed()
    {
        var reader = Repository();
        var workflow = new Workflow("flow", "Test environments", [new("s0", "do*", 14), new("s1", "main", 14)]);
        using var screen = new Screen(reader);
        screen.Window.Shell.State.SetWorkflows([workflow]);
        await screen.OpenAsync(2);
        screen.Window.Shell.State.Assign(screen.Window.Shell.State.Repositories[0], workflow.Id);
        await screen.IdleAsync();
        await screen.ChooseAsync("done", "Delete…");
        Assert.Equal("done is a stage of the workflow Test environments, so it is not deleted.", screen.Workspace.BranchDelete.Blocked.Text);
        Assert.False(screen.Workspace.BranchDelete.Delete.IsEnabled);
        await screen.ChooseAsync("done", "Rename…");
        screen.Workspace.RefForm.NameBox.Text = "finished";
        Assert.Contains("done is a stage of the workflow Test environments, which does not know it by another name.",
            screen.Workspace.RefForm.EffectText.Text);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task TagsACommitFromTheHistory(ThemePreference theme)
    {
        var reader = Repository();
        using var screen = new Screen(reader, theme);
        await screen.OpenAsync(1);
        var workspace = screen.Workspace;
        var (details, form) = (workspace.HistoryView.Details, workspace.RefForm);
        workspace.HistoryView.History.SelectedIndex = 1;
        await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
        var commit = (Commit)details.DataContext!;

        await screen.ClickAsync(details.TagButton);
        Assert.Equal(($"New tag at {commit.ShortId}", commit.Subject), (form.Title.Text, form.AtText.Text));
        Assert.StartsWith("A lightweight tag", form.EffectText.Text);
        form.NameBox.Text = "v1.2.4";
        Assert.Equal("A tag named v1.2.4 already exists.", form.NameProblem.Text);
        Assert.False(form.Accept.IsEnabled);
        form.NameBox.Text = "v2.0.0";
        form.MessageBox.Text = "Version 2";
        Assert.StartsWith("An annotated tag", form.EffectText.Text);
        Assert.EndsWith("RepoLark does not push tags.", form.EffectText.Text);
        screen.Window.UpdateLayout();
        screen.Capture($"{theme}-ref-tag");
        screen.Window.Width = screen.Window.MinWidth;
        screen.Window.Height = screen.Window.MinHeight;
        screen.Window.UpdateLayout();
        screen.Capture($"{theme}-ref-tag-small");
        Assert.True(form.Accept.IsEffectivelyVisible);

        var pages = reader.HistoryCalls;
        await screen.ClickAsync(form.Accept);
        Assert.Equal($"tag v2.0.0 at {commit.ShortId} saying Version 2", reader.Writes[^1]);
        Assert.Equal($"Created the tag v2.0.0 at {commit.ShortId}.", workspace.BarText.Text);
        // The labels on the graph come with the first page, which was read again.
        Assert.True(reader.HistoryCalls > pages);
        Assert.Contains("v2.0.0", workspace.Refs!.Tags);
        await screen.ClickAsync(workspace.BarAction);
        Assert.Equal("delete tag v2.0.0 holding dddddddd", reader.Writes[^1]);
        Assert.DoesNotContain("v2.0.0", workspace.Refs!.Tags);

        // Comparing two commits leaves no one commit to tag.
        workspace.HistoryView.History.SelectedIndex = 1;
        await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
        await screen.ClickAsync(workspace.HistoryView.CompareFrom);
        workspace.HistoryView.History.SelectedIndex = 3;
        await WindowTests.WaitFor(() => !workspace.IsBusy && details.IsVisible);
        Assert.False(details.TagButton.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ShowsWhereATagPointsBeforeDeletingIt(ThemePreference theme)
    {
        var reader = Repository();
        using var screen = new Screen(reader, theme);
        await screen.OpenAsync(2);
        var workspace = screen.Workspace;
        var review = workspace.RefReview;
        screen.Git.Tag = new("v1.2.4", Object, Main)
        {
            Commit = new(Main, [], "Avery Chen", "2026-06-12", "Release 1.2.4"), Tagger = "Avery Chen", Subject = "Version 1.2.4"
        };

        // From the row itself with the keyboard.
        var row = workspace.Branches.Refs.GetVisualDescendants().OfType<TreeViewItem>().Single(i => i.DataContext is RefNode { Name: "v1.2.4" });
        Assert.Equal("aaaaaaaa", ((RefNode)row.DataContext!).TargetText);
        row.BringIntoView();
        workspace.Branches.Refs.SelectedItem = row.DataContext;
        row.Focus();
        screen.Window.UpdateLayout();
        screen.Capture($"{theme}-ref-tags");
        screen.Window.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
        await screen.PickAsync("Delete tag…");
        Assert.Equal(["Kind: Annotated", $"Tag object: {Object} · Version 1.2.4", $"Points at: {Main} · Release 1.2.4", "Tagged by: Avery Chen"],
            Facts(workspace));
        Assert.True(review.Cancel.IsFocused);
        Assert.Contains("A remote that has the tag keeps it", review.EffectText.Text);
        Assert.Empty(reader.Writes);
        screen.Capture($"{theme}-ref-tag-delete");
        await screen.ClickAsync(review.Delete);
        Assert.Equal("delete tag v1.2.4 holding dddddddd", reader.Writes[^1]);
        Assert.Equal("Deleted the tag v1.2.4 from this computer.", workspace.BarText.Text);
        Assert.DoesNotContain("v1.2.4", workspace.Refs!.Tags);
        await screen.ClickAsync(workspace.BarAction);
        Assert.Equal("restore tag v1.2.4 holding dddddddd", reader.Writes[^1]);
        Assert.Equal("Restored the tag v1.2.4.", workspace.BarText.Text);

        // A tag that is on no commit has only its deletion, and one that is gone says so.
        screen.More("v1.0.0").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["Delete tag…"], workspace.Branches.RowMenu!.Items.Cast<MenuItem>().Select(i => i.Header));
        screen.Git.Tag = null;
        await screen.PickAsync("Delete tag…");
        Assert.False(review.IsVisible);
        Assert.Equal("There is no tag named v1.0.0 any more. Refresh to update the list.", workspace.Branches.Problem.Text);

        // An answer that comes after something else was asked is dropped.
        screen.Git.Tag = new("v1.2.4", Main, Main);
        var hold = screen.Git.Hold = new();
        await screen.ChooseAsync("v1.2.4", "Delete tag…");
        await screen.ChooseAsync("done", "Rename…");
        hold.SetResult();
        await screen.IdleAsync();
        Assert.False(review.IsVisible);
        Assert.True(workspace.RefForm.IsVisible);
    }

    [AvaloniaFact]
    public async Task ATagFollowsTheBranchItWasAskedForUntilItIsMade()
    {
        var reader = Repository();
        using var screen = new Screen(reader);
        await screen.OpenAsync(2);
        var form = screen.Workspace.RefForm;
        await screen.ChooseAsync("origin/main", "New tag…");
        form.NameBox.Text = "v3";
        reader.RefCommits["refs/remotes/origin/main"] = Old;
        screen.Workspace.Reload();
        await screen.IdleAsync();
        Assert.Equal("origin/main has moved since you chose it. The tag is now made where it is.", form.Problem.Text);
        Assert.Equal(("v3", "At commit bbbbbbbb"), (form.NameBox.Text, form.AtText.Text));
        await screen.ClickAsync(form.Accept);
        Assert.Equal("tag v3 at bbbbbbbb", reader.Writes[^1]);
    }
}
