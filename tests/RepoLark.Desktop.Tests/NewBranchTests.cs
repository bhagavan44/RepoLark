using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class NewBranchTests
{
    private static readonly string Tip = new('a', 40);
    private static readonly string Moved = new('b', 40);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static WindowTests.Reader Repository() => new()
    {
        Files = [new("src/a.cs", ".M"), new("src/b.cs", ".M")],
        RefCommits = new()
        {
            ["refs/remotes/origin/feat/severity-colour"] = Tip, ["refs/remotes/origin/main"] = Tip, ["refs/tags/v1.2.4"] = Tip
        }
    };

    private static Button Named(Visual inside, string name) => inside.GetVisualDescendants().OfType<Button>()
        .Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == name);

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task MakesABranchFromTheHistory(ThemePreference theme)
    {
        var reader = Repository();
        var window = new MainWindow(reader, settings: new SettingsStore { State = new() { Theme = theme } });
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var (history, form) = (workspace.HistoryView, workspace.NewBranch);
            async Task Idle()
            {
                await WindowTests.WaitFor(() => !workspace.IsBusy);
                window.UpdateLayout();
            }
            async Task Select(int index)
            {
                history.History.SelectedIndex = index;
                await WindowTests.WaitFor(() => !workspace.IsBusy && history.Details.IsVisible);
                window.UpdateLayout();
            }

            workspace.Nav.SelectedIndex = 1;
            await Idle();
            await Select(1);
            var commit = (Commit)history.Details.DataContext!;
            Click(history.Details.BranchButton);
            window.UpdateLayout();
            Assert.True(form.NameBox.IsFocused);
            Assert.Equal($"New branch from {commit.ShortId}", form.Title.Text);
            Assert.Equal(commit.Subject, form.StartText.Text);
            Assert.False(form.FollowBox.IsVisible);
            Assert.False(form.Create.IsEnabled);
            Assert.StartsWith("You are on feat/small-windows. Your 2 changed files come with you.", form.EffectText.Text);

            window.KeyTextInput("main");
            Assert.Equal("A branch named main already exists.", form.NameProblem.Text);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Empty(reader.Writes);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-new-branch-history");

            form.NameBox.Text = "feature/tidy";
            Assert.False(form.NameProblem.IsVisible);
            // A refusal is said in the form, which keeps the name.
            reader.SwitchError = new GitException("Git command failed.", "src/a.cs would be overwritten");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Idle();
            Assert.Equal("src/a.cs would be overwritten", form.Problem.Detail);
            Assert.True(form.Problem.IsEffectivelyVisible);
            Assert.Equal("feature/tidy", form.NameBox.Text);
            WindowTests.Capture(window, $"{theme}-new-branch-refused");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-new-branch-small");
            Assert.True(form.Create.IsEffectivelyVisible);

            reader.SwitchError = null;
            Click(form.Create);
            await Idle();
            Assert.Equal($"create feature/tidy at {commit.ShortId} from {commit.ShortId} switching", reader.Writes[^1]);
            Assert.False(form.IsVisible);
            Assert.Equal($"Created feature/tidy from {commit.ShortId} and switched to it. Your 2 changed files came with you.",
                workspace.BarText.Text);
            Click(workspace.BarAction);
            await Idle();
            Assert.Equal("create undone feature/tidy", reader.Writes[^1]);
            Assert.Equal("Back on main. feature/tidy was removed.", workspace.BarText.Text);

            // Comparing two commits leaves no one commit to start at.
            await Select(1);
            Click(history.CompareFrom);
            await Select(3);
            Assert.False(history.Details.BranchButton.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ChecksOutARemoteBranchWithAChoiceToFollowIt(ThemePreference theme)
    {
        var reader = Repository();
        var window = new MainWindow(reader, settings: new SettingsStore { State = new() { Theme = theme } });
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var (view, form) = (workspace.Branches, workspace.NewBranch);
            async Task Idle()
            {
                await WindowTests.WaitFor(() => !workspace.IsBusy);
                window.UpdateLayout();
            }

            workspace.Nav.SelectedIndex = 2;
            window.UpdateLayout();
            // The remote branch has a local one of its name already, which is said at once.
            var open = Named(view.Refs, "Check out origin/main");
            open.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.UpdateLayout();
            Assert.Equal("main", form.NameBox.Text);
            Assert.Equal("A branch named main already exists.", form.NameProblem.Text);
            Assert.Equal("Follow origin/main, so Pull and Push use it", form.FollowText.Text);
            Assert.True(form.FollowBox.IsChecked);
            WindowTests.Capture(window, $"{theme}-new-branch-remote");
            // Escape works from any control and gives the focus back.
            form.FollowBox.Focus();
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(form.IsVisible);
            Assert.True(open.IsFocused);

            Click(open);
            form.NameBox.Text = "main-2";
            Click(form.Create);
            await Idle();
            Assert.Equal("create main-2 at aaaaaaaa from origin/main switching following", reader.Writes[^1]);

            Click(Named(view.Refs, "Check out origin/main"));
            form.NameBox.Text = "main-3";
            (form.FollowBox.IsChecked, form.SwitchBox.IsChecked) = (false, false);
            Assert.Equal("You are on feat/small-windows, and stay there.", form.EffectText.Text);
            Assert.Equal("Create branch", form.Create.Content);
            Click(form.Create);
            await Idle();
            Assert.Equal("create main-3 at aaaaaaaa from origin/main", reader.Writes[^1]);
            Assert.Equal("Created main-3 from origin/main.", workspace.BarText.Text);
            Click(workspace.BarAction);
            await Idle();
            Assert.Equal("main-3 was removed.", workspace.BarText.Text);

            // From a tag with the keyboard, and from a local branch.
            var tag = view.Refs.GetVisualDescendants().OfType<TreeViewItem>().Single(i => i.DataContext is RefNode { Name: "v1.2.4" });
            tag.Focus();
            tag.BringIntoView();
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-branches-start");
            tag.BringIntoView();
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-branches-start");
            view.Refs.SelectedItem = tag.DataContext;
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal("New branch from v1.2.4", form.Title.Text);
            Assert.False(form.FollowBox.IsVisible);
            Click(form.Cancel);
            Click(Named(view.Locals, "New branch from main"));
            Assert.Equal(new BranchStart("0", "refs/heads/main"), form.Start);
            Assert.Equal("", form.NameBox.Text ?? "");
            // A tag that is not at a commit has nothing to start from.
            Assert.DoesNotContain(view.Refs.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible
                && Avalonia.Automation.AutomationProperties.GetName(b) == "New branch from v1.0.0");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReadsEverythingAgainWhenItIsCanceledOrTheStartMoves()
    {
        var reader = Repository();
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var form = workspace.NewBranch;
            const string start = "refs/remotes/origin/feat/severity-colour";
            workspace.Nav.SelectedIndex = 1;
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            workspace.AskForBranch(new(Tip, start), null, null);
            form.NameBox.Text = "mine";

            // Git got as far as switching before it was stopped.
            reader.DelayWrite = true;
            Click(form.Create);
            await WindowTests.WaitFor(() => reader.Writes.Count == 1);
            Assert.False(form.Create.IsEnabled);
            var pages = reader.HistoryCalls;
            (reader.Current, reader.Head) = ("mine", "33333333");
            reader.RefCommits[start] = Moved;
            workspace.Cancel();
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.StartsWith("Canceled.", workspace.Message);
            Assert.True(reader.HistoryCalls > pages);
            Assert.Equal("mine", workspace.Refs!.CurrentBranch);
            Assert.Single(reader.Writes);

            // The form says that what it starts from is no longer what was picked, and uses what it shows.
            Assert.Equal(new BranchStart(Moved, start), form.Start);
            Assert.Equal("origin/feat/severity-colour has moved since you chose it. The branch now starts where it is.",
                form.Problem.Text);
            Assert.Equal("Starts at commit bbbbbbbb", form.StartText.Text);

            reader.DelayWrite = false;
            reader.CreateNote = "no fetch rule";
            form.NameBox.Text = "mine-2";
            Click(form.Create);
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.Equal("mine-2 was created, but it does not follow origin/feat/severity-colour.", workspace.Problem.Text);
            Assert.Equal("no fetch rule", workspace.Problem.Detail);

            // HEAD moved after it was shown, so the write is not even started.
            workspace.AskForBranch(new(Moved, start), null, null);
            form.NameBox.Text = "mine-3";
            var writes = reader.Writes.Count;
            reader.Head = "44444444";
            Click(form.Create);
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.Equal(writes, reader.Writes.Count);
            Assert.Equal("The branch or index changed. Review the refreshed files first.", form.Problem.Text);
        }
        finally
        {
            window.Close();
        }
    }
}
