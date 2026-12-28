using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class BranchTests
{
    internal static IEnumerable<BranchRow> Rows(TreeView tree)
    {
        static IEnumerable<BranchRow> Leaves(RefNode node) =>
            node.Local is { } row ? [row] : node.Children.SelectMany(Leaves);
        return tree.Items.Cast<RefNode>().SelectMany(Leaves);
    }

    private static LocalBranch Branch(string name, int ahead, int behind) => new(name, name) { BaseAhead = ahead, BaseBehind = behind };

    private static BranchReport Report => new("refs/remotes/origin/main", "main",
    [
        Branch("main", 0, 0) with { Upstream = "origin/main", Ahead = 0, Behind = 0 },
        Branch("feat/small-windows", 2, 0) with { Upstream = "origin/feat/small-windows", Ahead = 2, Behind = 1 },
        Branch("done", 0, 3), Branch("old/spike", 0, 9), Branch("open", 1, 4),
        Branch("elsewhere", 0, 1) with { Worktree = "C:/other" }
    ]);

    [Fact]
    public void RowsCompareWithWhatTheBranchFollowsOrWithTheBase()
    {
        var rows = Report.Branches.ToDictionary(b => b.Name,
            b => BranchRow.Create(b, Report, "feat/small-windows").Comparison);
        Assert.Equal("2 ahead, 1 behind origin/feat/small-windows", rows["feat/small-windows"]);
        Assert.Equal("Up to date with origin/main", rows["main"]);
        Assert.Equal("3 behind main", rows["done"]);
        Assert.Equal("1 ahead, 4 behind main", rows["open"]);
        // Without a default branch, only what a branch follows can be said.
        Assert.Equal("No upstream", BranchRow.Create(Branch("open", 1, 4), Report with { BaseName = null }, null).Comparison);
        Assert.Equal(["done", "old/spike"], Report.Merged("feat/small-windows").Select(b => b.Name));
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task SwitchesAndDeletesMergedBranchesWithUndo(ThemePreference theme)
    {
        var reader = new WindowTests.Reader { Files = [new("src/a.cs", ".M")], Report = Report };
        var window = new MainWindow(reader, settings: new SettingsStore { State = new() { Theme = theme } });
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var view = workspace.Branches;
            async Task Click(Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WindowTests.WaitFor(() => !workspace.IsBusy);
                window.UpdateLayout();
            }
            Button Switch(string name) => view.Locals.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Classes.Contains("small") && ((BranchRow)b.DataContext!).Name == name);

            workspace.Nav.SelectedIndex = 2;
            window.UpdateLayout();
            Assert.Equal("feat/small-windows", Rows(view.Locals).Single(row => row.IsCurrent).Name);
            Assert.False(Switch("feat/small-windows").IsVisible);
            var start = view.Locals.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Classes.Contains("iconButton") && b.DataContext is BranchRow { IsCurrent: true } &&
                Avalonia.Automation.AutomationProperties.GetName(b) == "New branch from feat/small-windows");
            view.RefFilter.Focus();
            for (var i = 0; i < 15 && !start.IsFocused; i++)
            {
                window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            }
            Assert.True(start.IsFocused);
            Assert.False(Switch("elsewhere").IsEffectivelyEnabled);
            Assert.Equal("2 local branches are already merged into main.", view.MergedText.Text);
            Assert.Equal("done, old/spike", view.MergedNames.Text);
            WindowTests.Capture(window, $"{theme}-branches-list");

            await Click(Switch("open"));
            Assert.Equal("switch open", reader.Writes[^1]);
            Assert.Equal("Switched to open. Your 1 changed file came with you.", workspace.BarText.Text);
            await Click(workspace.BarAction);
            Assert.Equal("switch back feat/small-windows", reader.Writes[^1]);
            Assert.Equal("Back on feat/small-windows.", workspace.BarText.Text);

            reader.SwitchError = new GitException("Git command failed.", "would be overwritten");
            await Click(Switch("open"));
            Assert.Equal("Cannot switch to open. Nothing was changed.", view.Problem.Text);
            reader.SwitchError = null;

            await Click(view.DeleteMerged);
            Assert.Equal("delete done old/spike on refs/remotes/origin/main", reader.Writes[^1]);
            Assert.False(view.Cleanup.IsVisible);
            Assert.Equal(4, Rows(view.Locals).Count());
            Assert.Equal("Deleted 2 merged local branches.", workspace.BarText.Text);
            WindowTests.Capture(window, $"{theme}-branches-deleted");
            // An undo pressed while the repository is being read again is not lost.
            reader.Hold = new();
            workspace.Reload();
            Assert.True(workspace.IsBusy);
            var writes = reader.Writes.Count;
            workspace.BarAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(writes, reader.Writes.Count);
            var hold = reader.Hold;
            reader.Hold = null;
            hold.SetResult();
            await WindowTests.WaitFor(() => !workspace.IsBusy && reader.Writes.Count > writes
                && workspace.BarText.Text!.StartsWith("Restored", StringComparison.Ordinal));
            Assert.Equal("restore branches done old/spike", reader.Writes[^1]);
            Assert.Equal("Restored the deleted branches.", workspace.BarText.Text);

            // The filter covers local branches too.
            view.RefFilter.Text = "spike";
            window.UpdateLayout();
            Assert.Equal(0, view.Locals.ItemCount);
            view.RefFilter.Text = "OPEN";
            Assert.Equal("open", Assert.Single(Rows(view.Locals)).Name);
            window.Width = window.MinWidth;
            view.RefFilter.Text = null;
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-branches-list-small");
        }
        finally
        {
            window.Close();
        }
    }
}
