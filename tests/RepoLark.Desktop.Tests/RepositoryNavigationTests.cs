using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class RepositoryNavigationTests
{
    private static MainWindow Open(IEnumerable<string> paths)
    {
        var store = new Store { State = new()
        {
            Repositories = [.. paths.Select(path => new SavedRepository(path, false, default))]
        } };
        var window = new MainWindow(new WindowTests.Reader { Files = [] }, store) { Width = 960, Height = 600 };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static void Press(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        window.UpdateLayout();
    }

    [Fact]
    public void DuplicateFoldersIncludeTheRootWhenNeeded()
    {
        if (!OperatingSystem.IsWindows()) return;
        var state = new AppState();
        var first = new RepositoryItem(@"C:\team\api");
        var second = new RepositoryItem(@"D:\team\api");
        state.Restore(first);
        state.Restore(second);
        Assert.Equal(@"C:\team", first.Location);
        Assert.Equal(@"D:\team", second.Location);
    }

    [AvaloniaTheory]
    [InlineData(960)]
    [InlineData(1100)]
    public void DuplicateNamesRemainDistinctAcrossFilteringPinningAndOpening(int width)
    {
        var root = Path.Combine(Path.GetTempPath(), "a-long-shared-parent-folder-that-would-hide-the-difference");
        string Repo(string team) => Path.Combine(root, team, "services", "api");
        var window = Open([Repo("team-a"), Repo("team-b"), Path.Combine(root, "unique")]);
        try
        {
            window.Width = width;
            if (width == 1100) window.Height = 680;
            window.UpdateLayout();
            var state = window.Shell.State;
            var first = state.Get(Repo("team-a"));
            var second = state.Get(Repo("team-b"));
            Assert.Null(state.Repositories[2].Location);
            var home = window.Home;
            Button[] Actions(RepositoryItem item) => home.List.ContainerFromItem(item)!.GetVisualDescendants().OfType<Button>().ToArray();
            foreach (var item in new[] { first, second })
            {
                Assert.StartsWith(item == first ? "team-a" : "team-b", item.Folder);
                Assert.Contains(item.Folder, item.Description);
                Assert.Equal(4, Actions(item).Length);
                Assert.All(Actions(item), action => Assert.Contains(item.Folder, AutomationProperties.GetName(action)));
            }
            WindowTests.Capture(window, $"home-duplicates-{width}");
            state.TogglePin(second);
            home.Search.Text = "team-b";
            window.UpdateLayout();
            Assert.Single(home.List.Items);
            Assert.StartsWith("team-b", second.Folder);
            WindowTests.Capture(window, $"home-duplicate-filtered-{width}");
            Actions(second).Single(b => b.Classes.Contains("open")).Focus(NavigationMethod.Tab);
            Press(window, PhysicalKey.Enter);
            Assert.Equal(second.Path, window.ActiveView!.Workspace.Repository!.RootPath);
            WindowTests.Capture(window, $"sidebar-duplicates-{width}");
            var buttons = window.Sidebar.List.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.All(buttons.Where(b => b.DataContext is RepositoryItem { Name: "api" }), b =>
                Assert.Contains(((RepositoryItem)b.DataContext!).Folder, AutomationProperties.GetName(b)));
            buttons.Single(b => b.DataContext == first).Focus(NavigationMethod.Tab);
            Press(window, PhysicalKey.Enter);
            Assert.Equal(first.Path, window.ActiveView!.Workspace.Repository!.RootPath);
            window.Shell.ShowHome();
            home.Search.Text = "";
            window.UpdateLayout();
            Assert.Contains(first.Folder, first.OpenDescription);
            state.Forget(second);
            Assert.Null(first.Location);
            Assert.Equal("api", first.ActionName);
            state.Restore(second);
            Assert.StartsWith("team-a", first.Folder);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ArrowsCrossTheViewportAndPinFollowsTheRepository()
    {
        var window = Open(Enumerable.Range(0, 80).Select(i => Path.Combine(Path.GetTempPath(), $"repo-{i:00}")));
        try
        {
            var home = window.Home;
            Button Focused() => Assert.IsAssignableFrom<Button>(window.FocusManager!.GetFocusedElement());
            void Key(PhysicalKey key) => Press(window, key);
            home.Sort.Focus(NavigationMethod.Tab);
            Key(PhysicalKey.Tab);
            Assert.True(home.SelectAll.IsFocused);
            Key(PhysicalKey.ArrowDown);
            Assert.IsType<CheckBox>(Focused());
            Key(PhysicalKey.ArrowUp);
            Assert.True(home.SelectAll.IsFocused);
            Key(PhysicalKey.ArrowDown);
            Key(PhysicalKey.ArrowRight);
            Assert.IsType<ToggleButton>(Focused());
            Key(PhysicalKey.ArrowRight);
            Assert.Contains("open", Focused().Classes);
            Key(PhysicalKey.ArrowRight);
            var more = Focused();
            Assert.NotNull(more.Flyout);
            Key(PhysicalKey.Enter);
            Assert.True(more.Flyout.IsOpen);
            Key(PhysicalKey.Escape);
            Assert.False(more.Flyout.IsOpen);
            Assert.Same(more, Focused());
            Assert.Same(home.List.Items[0], more.DataContext);
            Key(PhysicalKey.ArrowLeft);
            Assert.Contains("open", Focused().Classes);
            Key(PhysicalKey.ArrowLeft);
            Assert.Contains("pin", Focused().Classes);
            Assert.Same(home.List.Items[0], Focused().DataContext);
            for (var i = 1; i < 40; i++)
            {
                Key(PhysicalKey.ArrowDown);
                Assert.Same(home.List.Items[i], Focused().DataContext);
            }
            Key(PhysicalKey.ArrowUp);
            var item = Assert.IsType<RepositoryItem>(Focused().DataContext);
            Assert.Same(home.List.Items[38], item);
            Assert.All(window.Shell.State.Repositories, r => Assert.False(r.IsPinned || r.IsSelected));
            Assert.Single(window.Shell.Tabs);
            Key(PhysicalKey.Space);
            Assert.True(item.IsPinned);
            Assert.Same(item, home.List.Items[0]);
            Assert.Same(item, Focused().DataContext);
            Assert.Contains(":focus-visible", Focused().Classes);
            Key(PhysicalKey.Tab);
            Assert.False(home.Table.IsKeyboardFocusWithin);
            Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
            Assert.True(home.Table.IsKeyboardFocusWithin);
            Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
            Assert.True(home.Sort.IsKeyboardFocusWithin);
            var next = home.List.Items[1];
            var remove = home.List.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>().Single(b => b.Flyout != null);
            remove.Focus(NavigationMethod.Tab);
            Key(PhysicalKey.Enter);
            Key(PhysicalKey.Enter);
            Assert.True(home.RenamePanel.IsVisible);
            Assert.True(home.DisplayNameBox.IsFocused);
            home.DisplayNameBox.Text = "Canceled name";
            Key(PhysicalKey.Escape);
            Assert.False(home.RenamePanel.IsVisible);
            Assert.Null(item.DisplayName);

            remove.Focus(NavigationMethod.Tab);
            Key(PhysicalKey.Enter);
            Key(PhysicalKey.ArrowDown);
            Key(PhysicalKey.ArrowDown);
            Key(PhysicalKey.Enter);
            Assert.DoesNotContain(item, window.Shell.State.Repositories);
            Assert.Same(next, Focused().DataContext);
            Assert.NotNull(Focused().Flyout);
            home.Search.Text = "no such repository";
            window.UpdateLayout();
            Assert.Empty(home.List.Items);
            home.Sort.Focus(NavigationMethod.Tab);
            Key(PhysicalKey.Tab);
            Assert.False(home.Table.IsKeyboardFocusWithin);
        }
        finally { window.Close(); }
    }
}
