using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class ListVirtualizationTests(ITestOutputHelper output)
{
    private static RepositoryRefs Stashes(int count) => RepositoryRefs.Empty with
    {
        Stashes = Enumerable.Range(0, count).Select(i => $"stash@{{{i}}}: Work on repo-{i:D4}").ToArray()
    };

    [Fact]
    public void FilteringReusesRowsUntilRefsRefresh()
    {
        var model = new RefsViewModel();
        model.Update("sample", Stashes(20), BranchReport.Empty);
        var original = model.Stashes[10];
        model.StashQuery = " REPO-0010 ";
        Assert.Same(original, Assert.Single(model.Stashes));
        model.Update("sample", RepositoryRefs.Empty with { Stashes = ["stash@{0}: New repo-0010"] }, BranchReport.Empty);
        Assert.Equal("New repo-0010", Assert.Single(model.Stashes).Message);
        model.StashQuery = null;
        Assert.Equal("stash@{0}", Assert.Single(model.Stashes).Name);
    }

    [Fact]
    public void MeasureStashFiltering()
    {
        var model = new RefsViewModel();
        model.Update("sample", Stashes(2000), BranchReport.Empty);
        void Cycle()
        {
            model.StashQuery = "work";
            model.StashQuery = "repo-1";
            model.StashQuery = "repo-1999";
            model.StashQuery = "missing";
            model.StashQuery = null;
        }
        Cycle();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < 100; i++) Cycle();
        var elapsed = Stopwatch.GetElapsedTime(start);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        output.WriteLine($"500 stash queries: {elapsed.TotalMilliseconds:F2} ms, {bytes:N0} bytes");
        Assert.Equal(2000, model.Stashes.Count);
    }

    [AvaloniaFact]
    public async Task ActiveTabIsRevealedWithoutTakingFocus()
    {
        var store = new Store { State = new()
        {
            Repositories = [.. Enumerable.Range(0, 100).Select(i =>
                new SavedRepository(Path.Combine(Path.GetTempPath(), $"repo-{i:D4}"), false, default))]
        } };
        var window = new MainWindow(new WindowTests.Reader { Files = [] }, store);
        window.Show();
        try
        {
            var sidebar = window.Sidebar;
            var items = window.Shell.Repositories.Items;
            window.Shell.Open(items[0].Path);
            window.UpdateLayout();
            Assert.Null(sidebar.List.ContainerFromItem(items[^1]));
            window.Shell.Open(items[^1].Path);
            await WindowTests.WaitFor(() => sidebar.List.ContainerFromItem(items[^1]) != null);
            var button = sidebar.List.ContainerFromItem(items[^1])!.GetVisualDescendants().OfType<Button>().Single();
            Assert.Contains("active", button.Classes);
            Assert.Equal(items[^1].Path, ToolTip.GetTip(button));
            sidebar.Search.Focus();
            sidebar.Search.Text = "repo-0000";
            window.UpdateLayout();
            Assert.Single(sidebar.List.Items);
            sidebar.Search.Text = "";
            await WindowTests.WaitFor(() => sidebar.List.ContainerFromItem(items[^1]) != null);
            Assert.True(sidebar.Search.IsFocused);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void TabEntersTheListAfterItsRowsAreRecycled()
    {
        var store = new Store { State = new()
        {
            Repositories = [.. Enumerable.Range(0, 200).Select(i =>
                new SavedRepository(Path.Combine(Path.GetTempPath(), $"repo-{i:D4}"), false, default))]
        } };
        var shell = new ShellViewModel(new AppState(store));
        var side = new SidebarView { DataContext = shell, Width = 264 };
        var after = new Button { Content = "After" };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Children = { side, after } };
        var window = new Window { Content = panel, Width = 400, Height = 600 };
        window.Show();
        try
        {
            void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPressQwerty(key, modifiers);
                window.KeyReleaseQwerty(key, modifiers);
                window.UpdateLayout();
            }
            void Focused(int index) => Assert.Same(shell.Repositories.Items[index],
                Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).DataContext);
            void TabIn()
            {
                Assert.True(side.Filters.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab));
                Press(PhysicalKey.Tab);
            }
            void Scroll(int index)
            {
                side.List.ScrollIntoView(index);
                window.UpdateLayout();
            }

            window.UpdateLayout();
            Scroll(100); // Before any row has had focus.
            TabIn();
            Focused(0);
            for (var i = 0; i < 20; i++) Press(PhysicalKey.ArrowDown);

            Scroll(199); // The focused row's button is gone.
            TabIn();
            Focused(20);
            Press(PhysicalKey.Tab);
            Assert.True(after.IsFocused);
            Scroll(199);
            Press(PhysicalKey.Tab, RawInputModifiers.Shift);
            Focused(20);

            side.Search.Text = "repo-01"; // The focused repository is filtered out.
            window.UpdateLayout();
            Scroll(99);
            TabIn();
            Focused(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(100)]
    [InlineData(2000)]
    public void ListsRealizeOnlyVisibleRows(int count)
    {
        var store = new Store { State = new()
        {
            Repositories = [.. Enumerable.Range(0, count).Select(i =>
                new SavedRepository(Path.Combine(Path.GetTempPath(), $"repo-{i:D4}"), false, default))]
        } };
        var shell = new ShellViewModel(new AppState(store));
        var model = new RefsViewModel();
        model.Update("sample", Stashes(count), BranchReport.Empty);
        var side = new SidebarView { DataContext = shell, Width = 264 };
        var stashes = new StashesView { DataContext = model };
        var panel = new Grid { ColumnDefinitions = new ColumnDefinitions("264,*") };
        Grid.SetColumn(stashes, 1);
        panel.Children.Add(side);
        panel.Children.Add(stashes);
        var window = new Window { Content = panel, Width = 960, Height = 600 };
        window.Show();
        try
        {
            void CheckRow(int index)
            {
                var row = side.List.ContainerFromIndex(index)!;
                var button = row.GetVisualDescendants().OfType<Button>().Single();
                var item = shell.Repositories.Items[index];
                Assert.Same(item, button.DataContext);
                Assert.Equal(item.IsActive, button.Classes.Contains("active"));
                Assert.Equal(item.Description, AutomationProperties.GetName(button));
                Assert.Equal(item.Path, ToolTip.GetTip(button));
                var stash = stashes.StashList.ContainerFromIndex(index)!;
                var border = stash.GetVisualDescendants().OfType<Border>().Single(b => ToolTip.GetTip(b) != null);
                Assert.Equal(model.Stashes[index].Full, AutomationProperties.GetName(border));
                Assert.Equal(model.Stashes[index].Full, ToolTip.GetTip(border));
            }

            void Measure(string step)
            {
                window.UpdateLayout();
                foreach (var list in new ItemsControl[] { side.List, stashes.StashList })
                {
                    var rows = list.GetRealizedContainers().Count();
                    // Both row templates are at least 44 units tall. Allow overscan on both sides.
                    if (list.ItemCount == 0) Assert.Equal(0, rows);
                    else Assert.InRange(rows, 1, 2 * (int)Math.Ceiling(window.Height / 44));
                }
                output.WriteLine($"{count} {step}: {side.List.GetRealizedContainers().Count()} repositories, {stashes.StashList.GetRealizedContainers().Count()} stashes");
            }
            Measure("open");
            CheckRow(0);
            side.List.ScrollIntoView(count - 1);
            stashes.StashList.ScrollIntoView(count - 1);
            Measure("last");
            CheckRow(count - 1);
            side.List.ScrollIntoView(0);
            stashes.StashList.ScrollIntoView(0);
            Measure("first");
            CheckRow(0);
            side.Search.Text = stashes.StashFilter.Text = "repo-00";
            Measure("filtered");
            Assert.Equal(100, side.List.ItemCount);
            Assert.Equal(100, stashes.StashList.ItemCount);
            side.Search.Text = stashes.StashFilter.Text = "missing";
            Measure("empty");
            Assert.True(side.Empty.IsEffectivelyVisible);
            Assert.True(stashes.NoStashes.IsEffectivelyVisible);
            side.Search.Text = stashes.StashFilter.Text = "";
            Measure("cleared");
            Assert.Equal(count, side.List.ItemCount);
            Assert.Equal(count, stashes.StashList.ItemCount);
            CheckRow(0);

            var first = side.List.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>().Single();
            Assert.True(first.Focus(NavigationMethod.Tab));
            for (var i = 1; i <= 30; i++)
            {
                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                window.UpdateLayout();
                Assert.Same(shell.Repositories.Items[i], Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).DataContext);
            }
            Assert.Single(shell.Tabs);
        }
        finally { window.Close(); }
    }
}
