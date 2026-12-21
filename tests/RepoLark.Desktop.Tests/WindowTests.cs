using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Desktop.Tests;

[assembly: AvaloniaTestApplication(typeof(WindowTests))]

namespace RepoLark.Desktop.Tests;

public class WindowTests
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            UseHeadlessDrawing = false
        });

    [AvaloniaFact]
    public async Task StartupFindsInstalledGitAndCanSwitchThemes()
    {
        var window = new MainWindow();
        window.Show();
        try
        {
            for (var i = 0; i < 200 && !window.Open.IsEnabled; i++)
                await Task.Delay(50, TestContext.Current.CancellationToken);

            Assert.True(window.Open.IsEnabled, window.Message.Text);
            Assert.StartsWith("Git ", window.VersionLabel.Text);
            window.ThemePicker.SelectedIndex = 2;
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            window.ThemePicker.SelectedIndex = 1;
            Assert.Equal(ThemeVariant.Light, window.ActualThemeVariant);
            window.ThemePicker.SelectedIndex = 0;
            Assert.Equal(ThemeVariant.Default, window.RequestedThemeVariant);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ThemeIsRestoredAndToggleSavesTheChoice()
    {
        var store = new Store { State = new() { Theme = ThemePreference.Dark } };
        var window = new MainWindow(new Reader(), store);
        window.Show();
        try
        {
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            Assert.Equal(0, store.Saves);
            var toggle = window.AppHeader.GetVisualDescendants().OfType<Button>().First();
            Assert.Equal("Switch to light mode", ToolTip.GetTip(toggle));
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(ThemeVariant.Light, window.ActualThemeVariant);
            Assert.Equal("Switch to dark mode", ToolTip.GetTip(toggle));
            Assert.Equal(ThemePreference.Light, store.State.Theme);
            window.ThemePicker.SelectedIndex = 0;
            Assert.Equal(ThemePreference.System, store.State.Theme);
            Assert.Equal(2, store.Saves);
            store.Fail = true;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.StartsWith("Cannot save the theme", window.Message.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("UiFont", "Inter", FontWeight.Normal)]
    [InlineData("UiFont", "Inter", FontWeight.Medium)]
    [InlineData("UiFont", "Inter", FontWeight.SemiBold)]
    [InlineData("UiFont", "Inter", FontWeight.Bold)]
    [InlineData("CodeFont", "JetBrains Mono", FontWeight.Normal)]
    public void BundledFontsLoad(string key, string family, FontWeight weight)
    {
        Assert.True(Application.Current!.TryGetResource(key, null, out var font));
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface((FontFamily)font!, weight: weight), out var glyphs));
        Assert.StartsWith(family, glyphs.FamilyName);
        Assert.Equal(weight, glyphs.Weight);
    }

    // Fluent sets its own colors for each state, so a missing override shows up as a stock color.
    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void ControlsUseTokensInEveryState(int mode)
    {
        var normal = new Button { Content = "Fetch" };
        var primary = new Button { Content = "Commit", Classes = { "primary" } };
        var disabled = new Button { Content = "Push", IsEnabled = false };
        var disabledPrimary = new Button { Content = "Stage files to commit", Classes = { "primary" }, IsEnabled = false };
        var split = new SplitButton { Content = "Commit and Push" };
        var toggle = new ToggleButton { Content = new LineIcon { Data = Icons.Eye }, Classes = { "iconButton" }, IsChecked = true };
        var input = new TextBox { PlaceholderText = "Search", Width = 200 };
        var picker = new ComboBox { ItemsSource = new[] { "Name", "Last commit" }, SelectedIndex = 0, Width = 200 };
        var check = new CheckBox { Content = "Amend", IsChecked = true };
        var uncheck = new CheckBox { Content = "Sign off" };
        var tree = new TreeView { ItemsSource = new[] { new TreeViewItem { Header = "Branches", MinHeight = 26, ItemsSource = new[] { "main" } } } };
        var list = new ListBox { ItemsSource = new[] { "Selected", "Hovered", "Normal" }, SelectedIndex = 0 };
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 10 };
        panel.Children.AddRange([normal, primary, disabled, disabledPrimary, split, toggle, input, picker, check, uncheck, tree, list]);
        var window = new Window
        {
            Width = 360, Height = 640, Content = panel,
            RequestedThemeVariant = mode == 1 ? ThemeVariant.Light : ThemeVariant.Dark
        };
        window.Show();
        try
        {
            window.UpdateLayout();
            IBrush Token(string key) => Assert.IsAssignableFrom<IBrush>(window.FindResource(window.ActualThemeVariant, key));
            static ContentPresenter Face(Visual control) => control.GetVisualDescendants().OfType<ContentPresenter>().First();
            void Hover(Visual control) => window.MouseMove(control.TranslatePoint(new Point(6, 6), window)!.Value);

            Assert.Equal(Token("ButtonBg"), Face(normal).Background);
            Assert.Equal(Token("Accent"), Face(primary).Background);
            Assert.Equal(Token("Panel2"), Face(disabled).Background);
            Assert.Equal(Token("Faint"), Face(disabled).Foreground);
            Assert.Equal(Token("Panel2"), Face(disabledPrimary).Background);
            Assert.Equal(Token("Selection"), Face(toggle).Background);
            Assert.Equal(Token("AccentFg"), Face(toggle).Foreground);
            Assert.Equal(Token("Selection"), Face(list.ContainerFromIndex(0)!).Background);
            static Border Part(Visual control, string name) => control.GetVisualDescendants().OfType<Border>().Single(b => b.Name == name);
            Assert.Equal(Token("Accent"), Part(check, "NormalRectangle").Background);
            Assert.Equal(Token("Input"), Part(uncheck, "NormalRectangle").Background);
            Assert.Equal(26, Part(tree, "PART_LayoutRoot").Bounds.Height);
            var placeholder = input.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_Placeholder");
            Assert.Equal(1, placeholder.Opacity);
            Assert.Equal(Token("Faint"), placeholder.Foreground);
            picker.IsDropDownOpen = true;
            window.UpdateLayout();
            var popup = picker.GetVisualDescendants().OfType<Popup>().Single();
            Assert.Equal(Token("Panel"), Assert.IsType<Border>(popup.Child).Background);
            picker.IsDropDownOpen = false;
            Assert.Equal(new CornerRadius(8, 0, 0, 8), Face(split).CornerRadius);

            Hover(normal);
            Assert.Equal(Token("ButtonHover"), Face(normal).Background);
            Hover(primary);
            Assert.Equal(Token("AccentHover"), Face(primary).Background);
            Assert.Equal(Token("OnAccent"), Face(primary).Foreground);
            Hover(split);
            Assert.Equal(Token("ButtonHover"), Face(split).Background);
            Hover(list.ContainerFromIndex(1)!);
            Assert.Equal(Token("Hover"), Face(list.ContainerFromIndex(1)!).Background);

            Assert.True(input.Focus(NavigationMethod.Tab));
            var outline = Part(input, "PART_BorderElement");
            Assert.Equal(Token("FocusRing"), outline.BorderBrush);
            Assert.Equal(new Thickness(2), outline.BorderThickness);
            Assert.True(normal.Focus(NavigationMethod.Tab));
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose(); // The ring takes its size from the first frame it appears in.
            window.UpdateLayout();
            var ring = AdornerLayer.GetAdornerLayer(normal)!.GetVisualDescendants().OfType<Border>()
                .Single(border => border.BorderBrush == Token("FocusRing"));
            Assert.Equal(normal.Bounds.Width + 6, ring.Bounds.Width);
            using (var frame = window.CaptureRenderedFrame())
            {
                // Two units left of the button is outside it, where only the ring can be.
                var point = normal.TranslatePoint(new Point(-2, normal.Bounds.Height / 2), window)!.Value;
                Assert.Equal(((ISolidColorBrush)Token("FocusRing")).Color, PixelAt(frame!, point));
            }
            Capture(window, $"{window.ActualThemeVariant.Key}-controls");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TrustStatusAndRefreshInEachTheme(int mode)
    {
        var reader = new Reader();
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            var theme = mode == 1 ? ThemeVariant.Light : ThemeVariant.Dark;
            Assert.Equal(theme, window.ActualThemeVariant);
            Assert.Equal(mode == 1 ? "#fff4f5f7" : "#ff0e1014",
                Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color.ToString().ToLowerInvariant());
            Capture(window, $"{theme.Key}-welcome");
            var repository = new Repository("Projects/Orchard");
            window.ConfirmFolder(repository.RootPath);
            Assert.True(window.Trust.IsVisible);
            Assert.Equal(0, reader.Calls);
            Capture(window, $"{theme.Key}-trust");
            var approve = window.Trust.GetVisualDescendants().OfType<Button>().First();
            approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.Workspace.IsVisible);
            Assert.Equal(1, reader.Calls);
            Assert.Equal("1 staged    2 unstaged    1 untracked    0 conflicts", ToolTip.GetTip(window.LocalNav));
            Assert.Equal("3", window.LocalCount.Text);
            Assert.Equal("feature/sidebar", window.Branch.Text);
            Assert.Equal("Orchard", window.Project.Text);
            Capture(window, $"{theme.Key}-workspace");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme.Key}-small");
            Assert.True(window.Unstaged.Bounds.Height >= 2 * 28, window.Unstaged.Bounds.ToString());
            Assert.True(window.Staged.Bounds.Height >= 28, window.Staged.Bounds.ToString());
            var lastRefresh = window.Message.Text;
            Assert.StartsWith("Last refresh ", lastRefresh);
            var refresh = window.LoadAsync(repository);
            Assert.True(window.Cancel.IsVisible);
            window.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await refresh;
            Assert.StartsWith("Canceled", window.Message.Text);
            Assert.EndsWith(lastRefresh, window.Message.Text);
            Assert.True(window.Refresh.IsEnabled);
            await window.LoadAsync(repository);
            Assert.StartsWith("Cannot read status", window.Message.Text);
            Assert.EndsWith(lastRefresh, window.Message.Text);
            Capture(window, $"{theme.Key}-refresh-error");
            Assert.Equal(3, window.Unstaged.ItemCount);
            Assert.Equal(1, window.Staged.ItemCount);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task VirtualizedHistoryKeepsMergeLanesAcrossPages(int mode)
    {
        var reader = new Reader();
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            await window.LoadAsync(new("Projects/Orchard"));
            Assert.Equal(0, reader.HistoryCalls);
            Toggle(window);
            Assert.Equal(200, window.History.ItemCount);
            Assert.True(window.More.IsVisible);
            window.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(203, window.History.ItemCount);
            Assert.False(window.More.IsVisible);
            window.UpdateLayout();
            window.History.ScrollIntoView(202);
            window.UpdateLayout();
            var theme = window.ActualThemeVariant.Key;
            Capture(window, $"{theme}-history");
            var cells = window.History.GetVisualDescendants().OfType<GraphCell>().ToArray();
            Assert.InRange(cells.Length, 4, 30);
            var rows = cells.Select(c => c.DataContext).OfType<GraphRow>().ToArray();
            Assert.Equal([0, 1], rows.Single(r => r.Commit.ShortId == "000000c7").Targets);
            var side = rows.Single(r => r.Commit.ShortId == "000000c8");
            Assert.Equal(1, side.Incoming);
            Assert.Equal("Branch feature/sidebar", side.Commit.Labels);
            Assert.Contains(window.History.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == side.Commit.Labels);
            Assert.Equal([0], side.Continuing);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose(); // Apply the resized viewport before scrolling.
            var scroll = window.History.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(scroll.Viewport.Height >= 2 * 48, scroll.Viewport.ToString());
            scroll.Offset = new Vector(0, scroll.Extent.Height - scroll.Viewport.Height - 2 * cells[0].Bounds.Height);
            window.UpdateLayout();
            Capture(window, $"{theme}-history-small");
            Toggle(window);
            Assert.True(window.LocalView.IsVisible);
            Toggle(window);
            Assert.Equal(2, reader.HistoryCalls);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task InspectMergeAndReturnToPagedHistory(int mode)
    {
        var reader = new Reader { FailFiles = true };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            await window.LoadAsync(new("Projects/Orchard"));
            Toggle(window);
            window.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.History.SelectedIndex = 199;
            Assert.StartsWith("Cannot read changed files", window.Message.Text);
            Assert.Equal(-1, window.History.SelectedIndex);
            reader.FailFiles = false;
            window.History.SelectedIndex = 199;
            Assert.True(window.Details.IsVisible);
            Assert.Equal("Branch main · Remote origin/main · Tag v1.0", window.CommitLabels.Text);
            Assert.True(window.CommitLabels.IsVisible);
            Assert.Contains("first parent 000000c9", window.Comparison.Text);
            Assert.Equal(3, window.CommitFiles.ItemCount);
            window.UpdateLayout();
            Assert.True(window.Back.IsVisible);
            var theme = window.ActualThemeVariant.Key;
            Capture(window, $"{theme}-details");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            Capture(window, $"{theme}-details-small");
            Assert.True(window.CommitFiles.Bounds.Height > 32);
            window.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.History.IsVisible);
            Assert.Equal(203, window.History.ItemCount);
            Assert.Equal(2, reader.HistoryCalls);
            window.History.SelectedIndex = 202;
            Assert.False(window.CommitLabels.IsVisible);
            Assert.Contains("Root commit", window.Comparison.Text);
            Toggle(window);
            Assert.True(window.LocalView.IsVisible);
            Assert.False(window.Details.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SplitWorkingChangesIntoStagedAndUnstagedLists(int mode)
    {
        var reader = new Reader
        {
            Files = [new("src/Sidebar.cs", "MM"), new("src/components/navigation/commands/context/Menu.cs", ".M"),
                new("icons/leaf.svg", "??"), new("src/Tree.cs", "UU"),
                new("docs/guide.md", "R.", "Old/Intro.md")]
        };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.LoadAsync(repository);
            Assert.EndsWith("1 conflict", (string)ToolTip.GetTip(window.LocalNav)!);
            Assert.Equal("5", window.LocalCount.Text);
            // A file edited after staging has a row in each list. Conflicts and new files are unstaged work.
            Assert.Equal(4, window.Unstaged.ItemCount);
            Assert.Equal(2, window.Staged.ItemCount);
            Assert.Equal("4", window.UnstagedCount.Text);
            Assert.Equal("2", window.StagedCount.Text);
            var unstaged = window.Unstaged.Items.Cast<ChangeEntry>().ToArray();
            Assert.Equal(["M", "M", "U", "!"], unstaged.Select(e => e.Badge));
            Assert.Equal("Conflict: src/Tree.cs", unstaged[3].Description);
            var staged = window.Staged.Items.Cast<ChangeEntry>().ToArray();
            Assert.Equal(["M", "R"], staged.Select(e => e.Badge));
            Assert.Equal("Renamed: Old/Intro.md → docs/guide.md", staged[1].Description);
            Assert.True(staged[0].File.Unstaged);
            Assert.False(window.StageAll.IsEnabled);
            Assert.False(window.UnstageAll.IsEnabled);
            Assert.False(window.CommitButton.IsEnabled);
            Capture(window, $"{theme}-working");

            window.PathFilter.Text = "SRC/";
            Assert.Equal(3, window.Unstaged.ItemCount);
            Assert.Equal(1, window.Staged.ItemCount);
            Assert.Equal("3 of 4", window.UnstagedCount.Text);
            Assert.Equal("1 of 2", window.StagedCount.Text);
            Assert.True(window.ClearFilters.IsEffectivelyVisible);
            Capture(window, $"{theme}-filtered");
            window.PathFilter.Text = "intro";
            Assert.Equal(0, window.Unstaged.ItemCount);
            Assert.Equal(reader.Files[4], Assert.Single(window.Staged.Items.Cast<ChangeEntry>()).File);
            Assert.True(window.NoUnstaged.IsEffectivelyVisible);
            Assert.Equal("No files match the filter", window.NoUnstaged.Text);
            Assert.False(window.NoStaged.IsEffectivelyVisible);
            window.PathFilter.Text = "missing";
            Assert.True(window.NoStaged.IsEffectivelyVisible);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-empty");
            var point = window.ClearFilters.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(4, window.Unstaged.ItemCount);
            Assert.Equal(2, window.Staged.ItemCount);
            Assert.False(window.ClearFilters.IsEffectivelyVisible);
            Capture(window, $"{theme}-working-small");

            var row = window.Unstaged.ContainerFromIndex(1)!.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Inlines?.Count > 0);
            Assert.Equal("Menu.cs", ((Avalonia.Controls.Documents.Run)row.Inlines![0]).Text);

            window.UntrackedToggle.IsChecked = false;
            Assert.Equal(3, window.Unstaged.ItemCount);
            Assert.Equal("3", window.UnstagedCount.Text);
            window.UntrackedToggle.IsChecked = true;
            Assert.Equal(4, window.Unstaged.ItemCount);

            // Filters survive a refresh and reset for another repository.
            window.PathFilter.Text = "tree";
            await window.LoadAsync(repository);
            Assert.Equal(1, window.Unstaged.ItemCount);
            Assert.Equal(0, window.Staged.ItemCount);
            Assert.True(window.NoStaged.IsEffectivelyVisible);
            reader.Files = [new("src/Tree.cs", "M."), new("README.md", "UU")];
            await window.LoadAsync(new("Projects/Meadow"));
            Assert.Null(window.PathFilter.Text);
            Assert.Equal(1, window.Unstaged.ItemCount);
            Assert.Equal(1, window.Staged.ItemCount);
            reader.Files = [];
            await window.LoadAsync(new("Projects/Meadow"));
            Assert.Equal("No unstaged changes", window.NoUnstaged.Text);
            Assert.Equal("No staged changes", window.NoStaged.Text);
            Assert.Equal("Working tree clean", window.WorkingHint.Text);
            Assert.False(window.LocalBadge.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReviewWorkingDiffsAndKeepOneSideOpen(int mode)
    {
        var reader = new Reader { Files = [new("src/Sidebar.cs", "MM"), new("icons/leaf.svg", "??")] };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.LoadAsync(repository);
            Assert.True(window.WorkingEmpty.IsVisible);
            Assert.False(window.WorkingDiff.IsVisible);
            Assert.Equal("Select a file to review its changes", window.WorkingHint.Text);
            Capture(window, $"{theme}-no-selection");

            window.Unstaged.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            Assert.False(reader.WorkingStaged);
            Assert.Equal("src/Sidebar.cs", window.WorkingDiff.DiffPath.Text);
            Assert.Equal("+2", window.WorkingDiff.AddedCount.Text);
            Assert.False(window.WorkingEmpty.IsVisible);
            Assert.False(window.WorkingDiff.CloseButton.IsVisible);
            Capture(window, $"{theme}-working-diff");

            window.Staged.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            Assert.True(reader.WorkingStaged);
            Assert.Equal(-1, window.Unstaged.SelectedIndex);
            Assert.Equal(2, reader.WorkingCalls);

            window.Unstaged.SelectedIndex = 1;
            await WaitForWorkingDiff(window);
            Assert.Equal("icons/leaf.svg", window.WorkingDiff.DiffPath.Text);
            Assert.Equal(-1, window.Staged.SelectedIndex);
            Assert.True(window.WorkingDiff.Notice.IsVisible);
            Assert.Contains("not tracking", window.WorkingDiff.Notice.Text);
            Assert.Equal(2, reader.WorkingCalls);
            Capture(window, $"{theme}-untracked");

            reader.FailFiles = true;
            window.Unstaged.SelectedIndex = 0;
            Assert.StartsWith("Cannot read diff", window.Message.Text);
            Assert.Equal(-1, window.Unstaged.SelectedIndex);
            Assert.True(window.WorkingEmpty.IsVisible);
            reader.FailFiles = false;

            window.Unstaged.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            await window.LoadAsync(repository);
            Assert.Equal(-1, window.Unstaged.SelectedIndex);
            Assert.True(window.WorkingEmpty.IsVisible);
            Assert.False(window.WorkingDiff.IsVisible);

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.Staged.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            Capture(window, $"{theme}-working-diff-small");
            Assert.True(window.WorkingDiff.DiffLines.Bounds.Height > 32);
            Assert.False(window.CommitDescription.IsEffectivelyVisible);
            Assert.True(window.CommitSubject.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task BrowseRefsInSidebar(int mode)
    {
        var reader = new Reader { Files = [] };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.LoadAsync(repository);
            window.UpdateLayout();
            var roots = Assert.IsAssignableFrom<IReadOnlyList<RefNode>>(window.Refs.ItemsSource);
            Assert.Equal(["Branches", "Remotes", "Tags", "Stashes", "Submodules"], roots.Select(r => r.Name));
            var branches = roots[0].Children;
            Assert.Equal(["feat", "fix", "main"], branches.Select(b => b.Name));
            Assert.Equal(["severity-colour", "small-windows"], branches[0].Children.Select(b => b.Name));
            var current = Assert.Single(branches[0].Children, b => b.IsCurrent);
            Assert.Equal("small-windows", current.Name);
            Assert.Equal("feat/small-windows", current.ToolTip);
            Assert.Equal("small-windows, current branch", current.Automation);
            Assert.All(branches[0].Children.Concat(branches[1].Children), b => Assert.Equal(RefKind.Branch, b.Kind));
            var origin = Assert.Single(roots[1].Children);
            Assert.Equal("origin", origin.Name);
            Assert.True(origin.IsExpanded);
            Assert.All(origin.Children.Where(c => c.Kind == RefKind.Folder), f => Assert.False(f.IsExpanded));
            Assert.Equal("origin/feat/small-windows", origin.Children[0].Children[1].ToolTip);
            Assert.Equal(["v1.2.4", "v1.0.0"], roots[2].Children.Select(t => t.Name));
            Assert.Equal(["stash@{0}: WIP on main"], roots[3].Children.Select(t => t.Name));
            Assert.Equal(["libs/core"], roots[4].Children.Select(t => t.Name));
            Assert.Contains(window.Refs.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "small-windows");
            Assert.DoesNotContain(window.Refs.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "main" && text.FontWeight == Avalonia.Media.FontWeight.Bold);
            Capture(window, $"{theme}-sidebar");

            // The layout the user chose survives a refresh.
            roots[2].IsExpanded = false;
            origin.Children[0].IsExpanded = true;
            await window.LoadAsync(repository);
            roots = Assert.IsAssignableFrom<IReadOnlyList<RefNode>>(window.Refs.ItemsSource);
            Assert.False(roots[2].IsExpanded);
            Assert.True(roots[1].Children[0].Children[0].IsExpanded);

            window.RefFilter.Text = "GRID";
            roots = Assert.IsAssignableFrom<IReadOnlyList<RefNode>>(window.Refs.ItemsSource);
            Assert.Equal(["Branches", "Remotes"], roots.Select(r => r.Name));
            var section = roots[0];
            Assert.True(section.IsExpanded);
            var fix = Assert.Single(section.Children);
            Assert.Equal("fix", fix.Name);
            Assert.Equal("grid-input-hardening", Assert.Single(fix.Children).Name);
            Capture(window, $"{theme}-sidebar-filter");
            window.RefFilter.Text = "v1.0";
            Assert.Equal(["Tags"], ((IReadOnlyList<RefNode>)window.Refs.ItemsSource!).Select(r => r.Name));
            window.RefFilter.Text = "nothing like this";
            Assert.True(window.NoRefs.IsEffectivelyVisible);
            window.RefFilter.Text = "";
            roots = Assert.IsAssignableFrom<IReadOnlyList<RefNode>>(window.Refs.ItemsSource);
            Assert.Equal(5, roots.Count);
            Assert.False(roots[2].IsExpanded);
            Assert.False(window.NoRefs.IsEffectivelyVisible);

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-sidebar-small");
            Assert.True(window.Refs.Bounds.Height > 80);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task InterruptedPagesPreserveHistoryAndAllowRetry()
    {
        var reader = new Reader();
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            var repository = new Repository("Projects/Orchard");
            await window.LoadAsync(repository);
            Toggle(window);
            reader.DelayHistory = true;
            var loading = window.LoadAsync(repository, historyOnly: true);
            Assert.False(window.Switch.IsEnabled);
            window.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loading;
            Assert.StartsWith("Canceled", window.Message.Text);
            Assert.Equal(200, window.History.ItemCount);
            reader.DelayHistory = false;
            reader.FailHistory = true;
            await window.LoadAsync(repository, historyOnly: true);
            Assert.StartsWith("Cannot read history", window.Message.Text);
            Assert.Equal(200, window.History.ItemCount);
            reader.FailHistory = false;
            window.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(203, window.History.ItemCount);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SearchLoadedHistoryInEachTheme(int mode)
    {
        var reader = new Reader { Files = [] };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.LoadAsync(repository);
            Toggle(window);
            window.HistoryFilter.Text = "CHEN";
            Assert.Equal(200, window.History.ItemCount);
            window.HistoryFilter.Text = "000000C7AA";
            Assert.Single(window.History.Items);
            window.HistoryFilter.Text = " selected folder ";
            Assert.Contains("Load more", window.NoHistoryMatches.Text);
            Assert.Empty(window.History.Items);
            Assert.True(window.NoHistoryMatches.IsEffectivelyVisible);
            Assert.Equal(1, reader.HistoryCalls);
            window.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.History.Items);
            window.HistoryFilter.Text = "missing";
            Assert.DoesNotContain("Load more", window.NoHistoryMatches.Text);
            Assert.Contains("Clear filters", window.NoHistoryMatches.Text);
            window.HistoryFilter.Text = "SIDEBAR";
            Assert.Equal(2, window.History.ItemCount);
            Capture(window, $"{theme}-search");
            Assert.DoesNotContain(window.History.GetVisualDescendants().OfType<GraphCell>(),
                cell => cell.IsEffectivelyVisible);
            window.History.SelectedIndex = 1;
            Assert.Equal("Branch feature/sidebar", window.CommitLabels.Text);
            window.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, window.History.ItemCount);
            await window.LoadAsync(repository);
            Assert.Single(window.History.Items);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.HistoryFilter.Text = "missing";
            Capture(window, $"{theme}-search-small");
            var point = window.ClearHistoryFilter.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(200, window.History.ItemCount);
            Assert.False(window.NoHistoryMatches.IsVisible);
            window.HistoryFilter.Text = "missing";
            Toggle(window);
            Assert.False(window.NoHistoryMatches.IsEffectivelyVisible);
            await window.LoadAsync(new("Projects/Meadow"));
            Toggle(window);
            Assert.Equal(200, window.History.ItemCount);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task FilterCommitFilesInEachTheme(int mode)
    {
        var window = new MainWindow(new Reader());
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            var theme = window.ActualThemeVariant.Key;
            await window.LoadAsync(new("Projects/Orchard"));
            window.PathFilter.Text = "src";
            Toggle(window);
            window.HistoryFilter.Text = "CHEN";
            window.History.SelectedIndex = 0;
            Assert.Equal(["All changes", "Added", "Modified", "Renamed"], window.CommitActionFilter.Items.Cast<string>());
            window.CommitPathFilter.Text = "ICONS/";
            window.CommitActionFilter.SelectedItem = "Renamed";
            Assert.Single(window.CommitFiles.Items);
            window.CommitPathFilter.Text = "IMAGES/";
            Assert.Single(window.CommitFiles.Items);
            Capture(window, $"{theme}-commit-filter");
            window.CommitActionFilter.SelectedItem = "Modified";
            Assert.Empty(window.CommitFiles.Items);
            Assert.True(window.NoCommitMatches.IsVisible);
            Assert.Contains("3 changed files", window.Comparison.Text);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-commit-empty");
            var point = window.ClearCommitFilters.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(3, window.CommitFiles.ItemCount);
            window.CommitActionFilter.SelectedItem = "Added";
            window.CommitPathFilter.Text = "readme";
            Assert.Single(window.CommitFiles.Items);
            window.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("CHEN", window.HistoryFilter.Text);
            window.History.SelectedIndex = 1;
            Assert.Equal(3, window.CommitFiles.ItemCount);
            Assert.Equal("All changes", window.CommitActionFilter.SelectedItem);
            Assert.Equal("src", window.PathFilter.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task FilterHistoryByParentCountInEachTheme(int mode)
    {
        var reader = new Reader { Files = [] };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.LoadAsync(repository);
            Toggle(window);
            window.HistoryKind.SelectedItem = "Merges";
            Assert.Single(window.History.Items);
            Assert.Equal(1, reader.HistoryCalls);
            Capture(window, $"{theme}-merges");
            Assert.DoesNotContain(window.History.GetVisualDescendants().OfType<GraphCell>(),
                cell => cell.IsEffectivelyVisible);
            window.History.SelectedIndex = 0;
            window.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.History.Items);
            window.HistoryKind.SelectedItem = "Non-merges";
            Assert.Equal(199, window.History.ItemCount);
            window.HistoryFilter.Text = "sidebar";
            Assert.True(window.NoHistoryMatches.IsEffectivelyVisible);
            window.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.History.Items);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-non-merges-small");
            window.HistoryFilter.Text = "";
            Assert.Equal(202, window.History.ItemCount);
            await window.LoadAsync(repository);
            Assert.Equal(199, window.History.ItemCount);
            window.ClearHistoryFilter.Command!.Execute(null);
            Assert.Equal(200, window.History.ItemCount);
            Assert.Equal("All commits", window.HistoryKind.SelectedItem);
            window.HistoryKind.SelectedItem = "Merges";
            await window.LoadAsync(new("Projects/Meadow"));
            Toggle(window);
            Assert.Equal(200, window.History.ItemCount);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CompareCommitsAcrossPagesInEachTheme(int mode)
    {
        var reader = new Reader();
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            await window.LoadAsync(new("Projects/Orchard"));
            Toggle(window);
            window.History.SelectedIndex = 199;
            var start = Assert.IsType<Core.Commit>(window.Details.DataContext);
            window.CompareFrom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.ComparePrompt.IsEffectivelyVisible);
            window.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.HistoryFilter.Text = "Create Orchard";
            Assert.Single(window.History.Items);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            var theme = window.ActualThemeVariant.Key;
            Assert.Contains(start.ShortId, window.CompareHint.Text);
            Capture(window, $"{theme}-choose-target");
            reader.FailFiles = true;
            window.History.SelectedIndex = 0;
            Assert.True(window.ComparePrompt.IsEffectivelyVisible);
            reader.FailFiles = false;
            window.History.SelectedIndex = 0;
            Assert.Equal(start.Id, reader.BaseId);
            Assert.Contains("000000c7 → 000000ca", window.Comparison.Text);
            window.UpdateLayout();
            Capture(window, $"{theme}-comparison");
            window.CommitActionFilter.SelectedItem = "Renamed";
            Assert.Single(window.CommitFiles.Items);
            window.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window);
            Assert.Equal(start.Id, reader.DiffBaseId);
            Assert.Equal("icons/leaf.svg → images/leaf.svg", window.CommitDiff.DiffPath.Text);
            Capture(window, $"{theme}-diff-small");
            Assert.True(window.CommitDiff.DiffLines.Bounds.Height > 32);
            Assert.False(window.CommitDiff.HunkNavigation.IsVisible);
            Assert.False(window.CommitDiff.AddedCount.IsEffectivelyVisible);
            Assert.False(window.CommitDiff.RemovedCount.IsEffectivelyVisible);
            window.CommitDiff.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.CommitFiles.Items);
            Assert.False(window.CommitDiff.IsVisible);
            window.CompareFrom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.CancelCompare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.ComparePrompt.IsVisible);
            window.History.SelectedIndex = 0;
            Assert.Null(reader.BaseId);
            Assert.Contains("Root commit", window.Comparison.Text);
            window.Width = 920;
            window.Height = 600;
            reader.FailFiles = true;
            window.CommitFiles.SelectedIndex = 0;
            Assert.Contains("Cannot read diff", window.Message.Text);
            Assert.Equal(-1, window.CommitFiles.SelectedIndex);
            reader.FailFiles = false;
            window.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window);
            Assert.Null(reader.DiffBaseId);
            var lines = window.CommitDiff.DiffLines.Items.Cast<DiffLine>().ToArray();
            Assert.False(lines[1].Removed);
            Assert.False(lines[2].Added);
            Assert.Equal(41, lines[^2].OldNumber);
            Assert.Equal(42, lines[^1].NewNumber);
            Assert.True(window.CommitDiff.HunkNavigation.IsEffectivelyVisible);
            Assert.Equal("+3", window.CommitDiff.AddedCount.Text);
            Assert.Equal("−2", window.CommitDiff.RemovedCount.Text);
            Assert.False(window.CommitDiff.PreviousHunk.IsEnabled);
            Assert.Equal("2 hunks", window.CommitDiff.HunkPosition.Text);
            window.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.CommitDiff.DiffLines.SelectedIndex);
            Assert.False(window.CommitDiff.PreviousHunk.IsEnabled);
            window.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(7, window.CommitDiff.DiffLines.SelectedIndex);
            Assert.Equal("Hunk 2 of 2", window.CommitDiff.HunkPosition.Text);
            Assert.False(window.CommitDiff.NextHunk.IsEnabled);
            Capture(window, $"{theme}-diff");
            window.Width = 640;
            window.Height = 420;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            window.CommitDiff.DiffLines.SelectedIndex = lines.Length - 1;
            window.CommitDiff.PreviousHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.CommitDiff.DiffLines.SelectedIndex);
            window.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(7, window.CommitDiff.DiffLines.SelectedIndex);
            Capture(window, $"{theme}-numbered-small");
            window.CompareFrom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(window.CommitDiff.DiffLines.ItemsSource);
            reader.Files = [];
            await window.LoadAsync(new("Projects/Orchard"));
            Assert.False(window.ComparePrompt.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReviewFilesAcrossWindowSizes(int mode)
    {
        var reader = new Reader();
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            await window.LoadAsync(new("Projects/Orchard"));
            Toggle(window);
            window.History.SelectedIndex = 0;
            window.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window);
            window.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Width = 1250;
            window.UpdateLayout();
            Capture(window, $"{window.ActualThemeVariant.Key}-wide");
            Assert.True(window.CommitFilePanel.IsEffectivelyVisible);
            Assert.True(window.CommitFilePanel.Bounds.Right <= window.CommitDiff.Bounds.Left);
            Assert.True(window.CommitDiff.Bounds.Width >= 600);
            window.Width = 1240;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            Assert.False(window.CommitFilePanel.IsVisible);
            Assert.Equal(3, window.CommitDiff.DiffLines.SelectedIndex);
            window.Width = 1300;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            window.CommitFiles.SelectedIndex = 1;
            await WaitForDiff(window, split: true);
            Assert.Contains("leaf.svg", window.CommitDiff.DiffPath.Text);
            Assert.False(window.CommitDiff.HunkNavigation.IsVisible);
            window.CommitPathFilter.Text = "src";
            Assert.False(window.CommitDiff.IsVisible);
            Assert.Single(window.CommitFiles.Items);
            window.CommitPathFilter.Text = "";
            window.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window, split: true);
            reader.FailFiles = true;
            window.CommitFiles.SelectedIndex = 1;
            Assert.False(window.CommitDiff.IsVisible);
            Assert.Equal(-1, window.CommitFiles.SelectedIndex);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Toggle(MainWindow window) => window.Nav.SelectedIndex = window.Nav.SelectedIndex == 0 ? 1 : 0;

    private static async Task WaitForWorkingDiff(MainWindow window)
    {
        for (var i = 0; i < 100 && window.Cancel.IsVisible; i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        Assert.True(window.WorkingDiff.IsEffectivelyVisible, window.Message.Text);
        Assert.True(window.WorkingDiff.HasContent);
    }

    private static async Task WaitForDiff(MainWindow window, bool split = false)
    {
        for (var i = 0; i < 100 && window.Cancel.IsVisible; i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        Assert.True(window.CommitDiff.IsEffectivelyVisible, window.Message.Text);
        Assert.Equal(split, window.CommitFilePanel.IsVisible);
        Assert.NotEmpty(window.CommitDiff.DiffLines.Items);
    }

    private static Color PixelAt(WriteableBitmap bitmap, Point point)
    {
        using var buffer = bitmap.Lock();
        var pixel = new byte[4];
        Marshal.Copy(buffer.Address + (int)point.Y * buffer.RowBytes + (int)point.X * 4, pixel, 0, 4);
        return buffer.Format == Avalonia.Platform.PixelFormat.Rgba8888
            ? Color.FromRgb(pixel[0], pixel[1], pixel[2]) : Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    private static void Capture(Window window, string name)
    {
        using var bitmap = window.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        if (Environment.GetEnvironmentVariable("REPOLARK_SCREENSHOTS") is { } folder)
            bitmap.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private sealed class Store : IWorkspaceStore
    {
        public WorkspaceState State { get; set; } = new();
        public int Saves { get; private set; }
        public bool Fail { get; set; }
        public WorkspaceState Load() => State;

        public Task SaveAsync(WorkspaceState state)
        {
            if (Fail) return Task.FromException(new IOException());
            State = state;
            Saves++;
            return Task.CompletedTask;
        }
    }

    private sealed class Reader : IRepositoryReader
    {
        public bool FailFiles { get; set; }

        public string? BaseId { get; private set; }
        public string? DiffBaseId { get; private set; }

        public Task<string> CommitDiffAsync(Repository trustedRoot, Commit commit, FileChange file,
            CancellationToken token, string? baseId = null)
        {
            DiffBaseId = baseId;
            if (FailFiles) throw new IOException();
            return Task.FromResult(file.OriginalPath != null
                ? $"similarity index 100%\nrename from {file.OriginalPath}\nrename to {file.Path}\n"
                : $"diff --git a/{file.Path} b/{file.Path}\n--- a/{file.Path}\n+++ b/{file.Path}\n@@ -1 +1,2 @@\n-using Tree;\n+using Orchard;\n+using Orchard.Trees;\n@@ -41 +42 @@\n-Title = \"Tree\";\n+Title = \"Orchard\";\n");
        }

        public Task<IReadOnlyList<FileChange>> CommitFilesAsync(Repository trustedRoot, Commit commit,
            CancellationToken token, string? baseId = null)
        {
            BaseId = baseId;
            if (FailFiles) throw new IOException();
            return Task.FromResult<IReadOnlyList<FileChange>>([
                new("src/Sidebar.cs", "M."), new("images/leaf.svg", "R.", "icons/leaf.svg"), new("README.md", "A.")]);
        }

        public bool WorkingStaged { get; private set; }
        public int WorkingCalls { get; private set; }

        public Task<string> WorkingDiffAsync(Repository trustedRoot, FileChange file, bool staged, CancellationToken token)
        {
            WorkingCalls++;
            WorkingStaged = staged;
            if (FailFiles) throw new IOException();
            return Task.FromResult($"diff --git a/{file.Path} b/{file.Path}\n--- a/{file.Path}\n+++ b/{file.Path}\n@@ -1 +1,3 @@\n-using Tree;\n+using Orchard;\n+using Orchard.Trees;\n using System;\n");
        }

        public Task<RepositoryRefs> RefsAsync(Repository trustedRoot, CancellationToken token) =>
            Task.FromResult(new RepositoryRefs(
                ["feat/severity-colour", "feat/small-windows", "fix/grid-input-hardening", "main"], "feat/small-windows",
                [new("origin", "feat/severity-colour"), new("origin", "feat/small-windows"), new("origin", "fix/grid-input-hardening"),
                    new("origin", "main")], ["v1.2.4", "v1.0.0"], ["stash@{0}: WIP on main"], ["libs/core"]));

        public bool DelayHistory { get; set; }
        public bool FailHistory { get; set; }
        public int HistoryCalls { get; private set; }

        public Task<HistoryPage> HistoryAsync(Repository trustedRoot, string head, int skip, CancellationToken token)
        {
            HistoryCalls++;
            if (FailHistory) throw new IOException();
            if (DelayHistory) return WaitForCancel(token);
            static string Id(int index) => index.ToString("x8").PadRight(40, 'a');
            var commits = Enumerable.Range(skip, skip == 0 ? 200 : 3).Select(i =>
            {
                string[] parents = i switch
                {
                    199 => [Id(201), Id(200)],
                    200 or 201 => [Id(202)],
                    202 => [],
                    _ => [Id(i + 1)]
                };
                return new Commit(Id(i), parents, "Avery Chen", "2026-06-12", i switch
                {
                    199 => "Merge branch 'feature/sidebar'",
                    200 => "Remember the selected folder",
                    201 => "Update keyboard shortcuts",
                    202 => "Create Orchard workspace",
                    _ => $"Refine navigation layout #{200 - i}"
                });
            }).ToArray();
            return Task.FromResult(new HistoryPage(commits, skip == 0)
            {
                LabelsById = skip == 0 ? new Dictionary<string, string>
                {
                    [Id(199)] = "Branch main · Remote origin/main · Tag v1.0",
                    [Id(200)] = "Branch feature/sidebar"
                } : null
            });
        }

        private static async Task<HistoryPage> WaitForCancel(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }

        public int Calls { get; private set; }
        public IReadOnlyList<FileChange>? Files { get; set; }

        public async Task<RepositoryStatus> ReadAsync(Repository trustedRoot, CancellationToken token)
        {
            Calls++;
            if (Files != null) return new("main", "No upstream", Files, "00000000");
            if (Calls == 2) await Task.Delay(Timeout.Infinite, token);
            if (Calls > 2) throw new IOException();
            return new("feature/sidebar", "origin/feature/sidebar  +2 -0",
                [new("src/Sidebar.cs", "MM"), new("README.md", ".M"), new("icons/leaf.svg", "??")], "00000000");
        }
    }
}
