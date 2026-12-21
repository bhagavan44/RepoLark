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
            Assert.StartsWith("Cannot save your settings", window.Message.Text);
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
        var store = new Store();
        var window = new MainWindow(reader, store);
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
            Assert.Equal("1 staged    2 unstaged    1 untracked    0 conflicts", ToolTip.GetTip(window.Workspace.LocalNav));
            Assert.Equal("3", window.Workspace.LocalCount.Text);
            Assert.Equal("feature/sidebar", window.Workspace.Branch.Text);
            Assert.Equal("Orchard", window.Workspace.Project.Text);
            Assert.Equal("Pull", window.Workspace.PullText.Text);
            Assert.Equal("Push ↑2", window.Workspace.PushText.Text);
            Assert.Equal("Orchard", Assert.Single(store.State.Repositories).Path.Split('/', '\\')[^1]);
            Capture(window, $"{theme.Key}-workspace");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme.Key}-small");
            Assert.True(window.Workspace.LocalView.Unstaged.Bounds.Height >= 2 * 28, window.Workspace.LocalView.Unstaged.Bounds.ToString());
            Assert.True(window.Workspace.LocalView.Staged.Bounds.Height >= 28, window.Workspace.LocalView.Staged.Bounds.ToString());
            var lastRefresh = window.Message.Text;
            Assert.StartsWith("Last refresh ", lastRefresh);
            var refresh = window.Workspace.LoadAsync(repository);
            Assert.True(window.Cancel.IsVisible);
            window.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await refresh;
            Assert.StartsWith("Canceled", window.Message.Text);
            Assert.EndsWith(lastRefresh, window.Message.Text);
            Assert.True(window.Workspace.Refresh.IsEnabled);
            await window.Workspace.LoadAsync(repository);
            Assert.StartsWith("Cannot read status", window.Message.Text);
            Assert.EndsWith(lastRefresh, window.Message.Text);
            Capture(window, $"{theme.Key}-refresh-error");
            Assert.Equal(3, window.Workspace.LocalView.Unstaged.ItemCount);
            Assert.Equal(1, window.Workspace.LocalView.Staged.ItemCount);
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
            await window.Workspace.LoadAsync(new("Projects/Orchard"));
            Assert.Equal(0, reader.HistoryCalls);
            Toggle(window);
            Assert.Equal(200, window.Workspace.HistoryView.History.ItemCount);
            Assert.True(window.Workspace.HistoryView.More.IsVisible);
            window.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(203, window.Workspace.HistoryView.History.ItemCount);
            Assert.False(window.Workspace.HistoryView.More.IsVisible);
            window.UpdateLayout();
            window.Workspace.HistoryView.History.ScrollIntoView(202);
            window.UpdateLayout();
            var theme = window.ActualThemeVariant.Key;
            Capture(window, $"{theme}-history");
            var cells = window.Workspace.HistoryView.History.GetVisualDescendants().OfType<GraphCell>().ToArray();
            Assert.InRange(cells.Length, 4, 30);
            var rows = cells.Select(c => c.DataContext).OfType<GraphRow>().ToArray();
            Assert.Equal([0, 1], rows.Single(r => r.Commit.ShortId == "000000c7").Targets);
            var side = rows.Single(r => r.Commit.ShortId == "000000c8");
            Assert.Equal(1, side.Incoming);
            Assert.Equal("Branch feature/sidebar", side.Commit.Labels);
            Assert.Contains(window.Workspace.HistoryView.History.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == side.Commit.Labels);
            Assert.Equal([0], side.Continuing);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose(); // Apply the resized viewport before scrolling.
            var scroll = window.Workspace.HistoryView.History.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(scroll.Viewport.Height >= 2 * 48, scroll.Viewport.ToString());
            scroll.Offset = new Vector(0, scroll.Extent.Height - scroll.Viewport.Height - 2 * cells[0].Bounds.Height);
            window.UpdateLayout();
            Capture(window, $"{theme}-history-small");
            Toggle(window);
            Assert.True(window.Workspace.LocalView.IsVisible);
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
            await window.Workspace.LoadAsync(new("Projects/Orchard"));
            Toggle(window);
            window.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Workspace.HistoryView.History.SelectedIndex = 199;
            Assert.StartsWith("Cannot read changed files", window.Message.Text);
            Assert.Equal(-1, window.Workspace.HistoryView.History.SelectedIndex);
            reader.FailFiles = false;
            window.Workspace.HistoryView.History.SelectedIndex = 199;
            Assert.True(window.Workspace.HistoryView.Details.IsVisible);
            Assert.Equal("Branch main · Remote origin/main · Tag v1.0", window.Workspace.HistoryView.Details.CommitLabels.Text);
            Assert.True(window.Workspace.HistoryView.Details.CommitLabels.IsVisible);
            Assert.Contains("first parent 000000c9", window.Workspace.HistoryView.Details.Comparison.Text);
            Assert.Equal(3, window.Workspace.HistoryView.Details.CommitFiles.ItemCount);
            window.UpdateLayout();
            Assert.True(window.Workspace.HistoryView.Back.IsVisible);
            var theme = window.ActualThemeVariant.Key;
            Capture(window, $"{theme}-details");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            Capture(window, $"{theme}-details-small");
            Assert.True(window.Workspace.HistoryView.Details.CommitFiles.Bounds.Height > 32);
            window.Workspace.HistoryView.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.Workspace.HistoryView.History.IsVisible);
            Assert.Equal(203, window.Workspace.HistoryView.History.ItemCount);
            Assert.Equal(2, reader.HistoryCalls);
            window.Workspace.HistoryView.History.SelectedIndex = 202;
            Assert.False(window.Workspace.HistoryView.Details.CommitLabels.IsVisible);
            Assert.Contains("Root commit", window.Workspace.HistoryView.Details.Comparison.Text);
            Toggle(window);
            Assert.True(window.Workspace.LocalView.IsVisible);
            Assert.False(window.Workspace.HistoryView.Details.IsVisible);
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
            await window.Workspace.LoadAsync(repository);
            Assert.EndsWith("1 conflict", (string)ToolTip.GetTip(window.Workspace.LocalNav)!);
            Assert.Equal("5", window.Workspace.LocalCount.Text);
            // A file edited after staging has a row in each list. Conflicts and new files are unstaged work.
            Assert.Equal(4, window.Workspace.LocalView.Unstaged.ItemCount);
            Assert.Equal(2, window.Workspace.LocalView.Staged.ItemCount);
            Assert.Equal("4", window.Workspace.LocalView.UnstagedCount.Text);
            Assert.Equal("2", window.Workspace.LocalView.StagedCount.Text);
            var unstaged = window.Workspace.LocalView.Unstaged.Items.Cast<ChangeEntry>().ToArray();
            Assert.Equal(["M", "M", "U", "!"], unstaged.Select(e => e.Badge));
            Assert.Equal("Conflict: src/Tree.cs", unstaged[3].Description);
            var staged = window.Workspace.LocalView.Staged.Items.Cast<ChangeEntry>().ToArray();
            Assert.Equal(["M", "R"], staged.Select(e => e.Badge));
            Assert.Equal("Renamed: Old/Intro.md → docs/guide.md", staged[1].Description);
            Assert.True(staged[0].File.Unstaged);
            Assert.False(window.Workspace.LocalView.StageAll.IsEnabled);
            Assert.False(window.Workspace.LocalView.UnstageAll.IsEnabled);
            Assert.False(window.Workspace.LocalView.CommitButton.IsEnabled);
            Capture(window, $"{theme}-working");

            window.Workspace.LocalView.PathFilter.Text = "SRC/";
            Assert.Equal(3, window.Workspace.LocalView.Unstaged.ItemCount);
            Assert.Equal(1, window.Workspace.LocalView.Staged.ItemCount);
            Assert.Equal("3 of 4", window.Workspace.LocalView.UnstagedCount.Text);
            Assert.Equal("1 of 2", window.Workspace.LocalView.StagedCount.Text);
            Assert.True(window.Workspace.LocalView.ClearFilters.IsEffectivelyVisible);
            Capture(window, $"{theme}-filtered");
            window.Workspace.LocalView.PathFilter.Text = "intro";
            Assert.Equal(0, window.Workspace.LocalView.Unstaged.ItemCount);
            Assert.Equal(reader.Files[4], Assert.Single(window.Workspace.LocalView.Staged.Items.Cast<ChangeEntry>()).File);
            Assert.True(window.Workspace.LocalView.NoUnstaged.IsEffectivelyVisible);
            Assert.Equal("No files match the filter", window.Workspace.LocalView.NoUnstaged.Text);
            Assert.False(window.Workspace.LocalView.NoStaged.IsEffectivelyVisible);
            window.Workspace.LocalView.PathFilter.Text = "missing";
            Assert.True(window.Workspace.LocalView.NoStaged.IsEffectivelyVisible);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-empty");
            var point = window.Workspace.LocalView.ClearFilters.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(4, window.Workspace.LocalView.Unstaged.ItemCount);
            Assert.Equal(2, window.Workspace.LocalView.Staged.ItemCount);
            Assert.False(window.Workspace.LocalView.ClearFilters.IsEffectivelyVisible);
            Capture(window, $"{theme}-working-small");

            var row = window.Workspace.LocalView.Unstaged.ContainerFromIndex(1)!.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Inlines?.Count > 0);
            Assert.Equal("Menu.cs", ((Avalonia.Controls.Documents.Run)row.Inlines![0]).Text);

            window.Workspace.LocalView.UntrackedToggle.IsChecked = false;
            Assert.Equal(3, window.Workspace.LocalView.Unstaged.ItemCount);
            Assert.Equal("3", window.Workspace.LocalView.UnstagedCount.Text);
            window.Workspace.LocalView.UntrackedToggle.IsChecked = true;
            Assert.Equal(4, window.Workspace.LocalView.Unstaged.ItemCount);

            // Filters survive a refresh and reset for another repository.
            window.Workspace.LocalView.PathFilter.Text = "tree";
            await window.Workspace.LoadAsync(repository);
            Assert.Equal(1, window.Workspace.LocalView.Unstaged.ItemCount);
            Assert.Equal(0, window.Workspace.LocalView.Staged.ItemCount);
            Assert.True(window.Workspace.LocalView.NoStaged.IsEffectivelyVisible);
            reader.Files = [new("src/Tree.cs", "M."), new("README.md", "UU")];
            await window.Workspace.LoadAsync(new("Projects/Meadow"));
            Assert.Null(window.Workspace.LocalView.PathFilter.Text);
            Assert.Equal(1, window.Workspace.LocalView.Unstaged.ItemCount);
            Assert.Equal(1, window.Workspace.LocalView.Staged.ItemCount);
            reader.Files = [];
            await window.Workspace.LoadAsync(new("Projects/Meadow"));
            Assert.Equal("No unstaged changes", window.Workspace.LocalView.NoUnstaged.Text);
            Assert.Equal("No staged changes", window.Workspace.LocalView.NoStaged.Text);
            Assert.Equal("Working tree clean", window.Workspace.LocalView.WorkingHint.Text);
            Assert.False(window.Workspace.LocalBadge.IsVisible);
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
            await window.Workspace.LoadAsync(repository);
            Assert.True(window.Workspace.LocalView.WorkingEmpty.IsVisible);
            Assert.False(window.Workspace.LocalView.WorkingDiff.IsVisible);
            Assert.Equal("Select a file to review its changes", window.Workspace.LocalView.WorkingHint.Text);
            Capture(window, $"{theme}-no-selection");

            window.Workspace.LocalView.Unstaged.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            Assert.False(reader.WorkingStaged);
            Assert.Equal("src/Sidebar.cs", window.Workspace.LocalView.WorkingDiff.DiffPath.Text);
            Assert.Equal("+2", window.Workspace.LocalView.WorkingDiff.AddedCount.Text);
            Assert.False(window.Workspace.LocalView.WorkingEmpty.IsVisible);
            Assert.False(window.Workspace.LocalView.WorkingDiff.CloseButton.IsVisible);
            Capture(window, $"{theme}-working-diff");

            window.Workspace.LocalView.Staged.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            Assert.True(reader.WorkingStaged);
            Assert.Equal(-1, window.Workspace.LocalView.Unstaged.SelectedIndex);
            Assert.Equal(2, reader.WorkingCalls);

            window.Workspace.LocalView.Unstaged.SelectedIndex = 1;
            await WaitForWorkingDiff(window);
            Assert.Equal("icons/leaf.svg", window.Workspace.LocalView.WorkingDiff.DiffPath.Text);
            Assert.Equal(-1, window.Workspace.LocalView.Staged.SelectedIndex);
            Assert.True(window.Workspace.LocalView.WorkingDiff.Notice.IsVisible);
            Assert.Contains("not tracking", window.Workspace.LocalView.WorkingDiff.Notice.Text);
            Assert.Equal(2, reader.WorkingCalls);
            Capture(window, $"{theme}-untracked");

            reader.FailFiles = true;
            window.Workspace.LocalView.Unstaged.SelectedIndex = 0;
            Assert.StartsWith("Cannot read diff", window.Message.Text);
            Assert.Equal(-1, window.Workspace.LocalView.Unstaged.SelectedIndex);
            Assert.True(window.Workspace.LocalView.WorkingEmpty.IsVisible);
            reader.FailFiles = false;

            window.Workspace.LocalView.Unstaged.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            await window.Workspace.LoadAsync(repository);
            Assert.Equal(-1, window.Workspace.LocalView.Unstaged.SelectedIndex);
            Assert.True(window.Workspace.LocalView.WorkingEmpty.IsVisible);
            Assert.False(window.Workspace.LocalView.WorkingDiff.IsVisible);

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.Workspace.LocalView.Staged.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            Capture(window, $"{theme}-working-diff-small");
            Assert.True(window.Workspace.LocalView.WorkingDiff.DiffLines.Bounds.Height > 32);
            Assert.True(window.Workspace.LocalView.CommitDescription.IsEffectivelyVisible);
            Assert.True(window.Workspace.LocalView.CommitSubject.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task BrowseBranchesAndStashes(int mode)
    {
        var reader = new Reader { Files = [] };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.Workspace.LoadAsync(repository);
            window.UpdateLayout();
            Assert.False(window.Workspace.Branches.IsVisible);
            window.Workspace.BranchPicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, window.Workspace.Nav.SelectedIndex);
            Assert.True(window.Workspace.Branches.IsEffectivelyVisible);
            Assert.False(window.Workspace.LocalView.IsVisible);
            window.UpdateLayout();
            BranchItem[] Local() => window.Workspace.Branches.LocalBranches.Items.Cast<BranchItem>().ToArray();
            IReadOnlyList<RefNode> Roots() => Assert.IsAssignableFrom<IReadOnlyList<RefNode>>(window.Workspace.Branches.Refs.ItemsSource);
            Assert.Equal(["feat/small-windows", "feat/severity-colour", "fix/grid-input-hardening", "main"], Local().Select(b => b.Name));
            Assert.Equal("feat/small-windows, current branch", Assert.Single(Local(), b => b.IsCurrent).Automation);
            var checkouts = window.Workspace.Branches.LocalBranches.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible).ToArray();
            Assert.Equal(3, checkouts.Length);
            Assert.All(checkouts, button => Assert.False(button.IsEnabled));
            var roots = Roots();
            Assert.Equal(["Remotes", "Tags", "Submodules"], roots.Select(r => r.Name));
            var origin = Assert.Single(roots[0].Children);
            Assert.Equal("origin", origin.Name);
            Assert.True(origin.IsExpanded);
            Assert.Equal(["feat", "fix", "main"], origin.Children.Select(b => b.Name));
            Assert.All(origin.Children.Where(c => c.Kind == RefKind.Folder), f => Assert.False(f.IsExpanded));
            Assert.Equal("origin/feat/small-windows", origin.Children[0].Children[1].ToolTip);
            Assert.Equal(["v1.2.4", "v1.0.0"], roots[1].Children.Select(t => t.Name));
            Assert.Equal(["libs/core"], roots[2].Children.Select(t => t.Name));
            Capture(window, $"{theme}-branches");

            // The view and the layout the user chose survive a refresh.
            roots[1].IsExpanded = false;
            origin.Children[0].IsExpanded = true;
            window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            Assert.NotSame(roots, Roots());
            Assert.True(window.Workspace.Branches.IsVisible);
            roots = Roots();
            Assert.False(roots[1].IsExpanded);
            Assert.True(roots[0].Children[0].Children[0].IsExpanded);

            window.Workspace.Branches.RefFilter.Text = "GRID";
            Assert.Equal("fix/grid-input-hardening", Assert.Single(Local()).Name);
            var remotes = Assert.Single(Roots());
            Assert.True(remotes.IsExpanded);
            Assert.Equal("grid-input-hardening", Assert.Single(Assert.Single(Assert.Single(remotes.Children).Children).Children).Name);
            Capture(window, $"{theme}-branches-filter");
            window.Workspace.Branches.RefFilter.Text = "v1.0";
            Assert.Equal(["Tags"], Roots().Select(r => r.Name));
            Assert.Empty(Local());
            window.Workspace.Branches.RefFilter.Text = "nothing like this";
            Assert.True(window.Workspace.Branches.NoRefs.IsEffectivelyVisible);
            window.Workspace.Branches.RefFilter.Text = "";
            Assert.Equal(3, Roots().Count);
            Assert.False(Roots()[1].IsExpanded);
            Assert.False(window.Workspace.Branches.NoRefs.IsEffectivelyVisible);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-branches-small");

            window.Workspace.Nav.SelectedIndex = 3;
            window.UpdateLayout();
            Assert.False(window.Workspace.Branches.IsVisible);
            var stash = Assert.Single(window.Workspace.Stashes.StashList.Items.Cast<StashItem>());
            Assert.Equal(("stash@{0}", "WIP on main"), (stash.Name, stash.Message));
            Capture(window, $"{theme}-stashes");
            window.Workspace.Stashes.StashFilter.Text = "missing";
            Assert.Equal("No stashes match the filter.", window.Workspace.Stashes.NoStashes.Text);
            reader.Stashes = [];
            await window.Workspace.LoadAsync(new("Projects/Meadow"));
            Assert.True(window.Workspace.LocalView.IsVisible);
            window.Workspace.Nav.SelectedIndex = 3;
            Assert.Equal("No stashes in this repository.", window.Workspace.Stashes.NoStashes.Text);
            Assert.False(window.Workspace.Stashes.StashFilter.IsVisible);
            Capture(window, $"{theme}-stashes-empty");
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
            await window.Workspace.LoadAsync(repository);
            Toggle(window);
            reader.DelayHistory = true;
            var loading = window.Workspace.LoadAsync(repository, historyOnly: true);
            Assert.False(window.Switch.IsEnabled);
            window.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loading;
            Assert.StartsWith("Canceled", window.Message.Text);
            Assert.Equal(200, window.Workspace.HistoryView.History.ItemCount);
            reader.DelayHistory = false;
            reader.FailHistory = true;
            await window.Workspace.LoadAsync(repository, historyOnly: true);
            Assert.StartsWith("Cannot read history", window.Message.Text);
            Assert.Equal(200, window.Workspace.HistoryView.History.ItemCount);
            reader.FailHistory = false;
            window.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(203, window.Workspace.HistoryView.History.ItemCount);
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
            await window.Workspace.LoadAsync(repository);
            Toggle(window);
            window.Workspace.HistoryView.HistoryFilter.Text = "CHEN";
            Assert.Equal(200, window.Workspace.HistoryView.History.ItemCount);
            window.Workspace.HistoryView.HistoryFilter.Text = "000000C7AA";
            Assert.Single(window.Workspace.HistoryView.History.Items);
            window.Workspace.HistoryView.HistoryFilter.Text = " selected folder ";
            Assert.Contains("Load more", window.Workspace.HistoryView.NoHistoryMatches.Text);
            Assert.Empty(window.Workspace.HistoryView.History.Items);
            Assert.True(window.Workspace.HistoryView.NoHistoryMatches.IsEffectivelyVisible);
            Assert.Equal(1, reader.HistoryCalls);
            window.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.Workspace.HistoryView.History.Items);
            window.Workspace.HistoryView.HistoryFilter.Text = "missing";
            Assert.DoesNotContain("Load more", window.Workspace.HistoryView.NoHistoryMatches.Text);
            Assert.Contains("Clear filters", window.Workspace.HistoryView.NoHistoryMatches.Text);
            window.Workspace.HistoryView.HistoryFilter.Text = "SIDEBAR";
            Assert.Equal(2, window.Workspace.HistoryView.History.ItemCount);
            Capture(window, $"{theme}-search");
            Assert.DoesNotContain(window.Workspace.HistoryView.History.GetVisualDescendants().OfType<GraphCell>(),
                cell => cell.IsEffectivelyVisible);
            window.Workspace.HistoryView.History.SelectedIndex = 1;
            Assert.Equal("Branch feature/sidebar", window.Workspace.HistoryView.Details.CommitLabels.Text);
            window.Workspace.HistoryView.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, window.Workspace.HistoryView.History.ItemCount);
            await window.Workspace.LoadAsync(repository);
            Assert.Single(window.Workspace.HistoryView.History.Items);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.Workspace.HistoryView.HistoryFilter.Text = "missing";
            Capture(window, $"{theme}-search-small");
            var point = window.Workspace.HistoryView.ClearHistoryFilter.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(200, window.Workspace.HistoryView.History.ItemCount);
            Assert.False(window.Workspace.HistoryView.NoHistoryMatches.IsVisible);
            window.Workspace.HistoryView.HistoryFilter.Text = "missing";
            Toggle(window);
            Assert.False(window.Workspace.HistoryView.NoHistoryMatches.IsEffectivelyVisible);
            await window.Workspace.LoadAsync(new("Projects/Meadow"));
            Toggle(window);
            Assert.Equal(200, window.Workspace.HistoryView.History.ItemCount);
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
            await window.Workspace.LoadAsync(new("Projects/Orchard"));
            window.Workspace.LocalView.PathFilter.Text = "src";
            Toggle(window);
            window.Workspace.HistoryView.HistoryFilter.Text = "CHEN";
            window.Workspace.HistoryView.History.SelectedIndex = 0;
            Assert.Equal(["All changes", "Added", "Modified", "Renamed"], window.Workspace.HistoryView.Details.CommitActionFilter.Items.Cast<string>());
            window.Workspace.HistoryView.Details.CommitPathFilter.Text = "ICONS/";
            window.Workspace.HistoryView.Details.CommitActionFilter.SelectedItem = "Renamed";
            Assert.Single(window.Workspace.HistoryView.Details.CommitFiles.Items);
            window.Workspace.HistoryView.Details.CommitPathFilter.Text = "IMAGES/";
            Assert.Single(window.Workspace.HistoryView.Details.CommitFiles.Items);
            Capture(window, $"{theme}-commit-filter");
            window.Workspace.HistoryView.Details.CommitActionFilter.SelectedItem = "Modified";
            Assert.Empty(window.Workspace.HistoryView.Details.CommitFiles.Items);
            Assert.True(window.Workspace.HistoryView.Details.NoCommitMatches.IsVisible);
            Assert.Contains("3 changed files", window.Workspace.HistoryView.Details.Comparison.Text);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-commit-empty");
            var point = window.Workspace.HistoryView.Details.ClearCommitFilters.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(3, window.Workspace.HistoryView.Details.CommitFiles.ItemCount);
            window.Workspace.HistoryView.Details.CommitActionFilter.SelectedItem = "Added";
            window.Workspace.HistoryView.Details.CommitPathFilter.Text = "readme";
            Assert.Single(window.Workspace.HistoryView.Details.CommitFiles.Items);
            window.Workspace.HistoryView.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("CHEN", window.Workspace.HistoryView.HistoryFilter.Text);
            window.Workspace.HistoryView.History.SelectedIndex = 1;
            Assert.Equal(3, window.Workspace.HistoryView.Details.CommitFiles.ItemCount);
            Assert.Equal("All changes", window.Workspace.HistoryView.Details.CommitActionFilter.SelectedItem);
            Assert.Equal("src", window.Workspace.LocalView.PathFilter.Text);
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
            await window.Workspace.LoadAsync(repository);
            Toggle(window);
            window.Workspace.HistoryView.HistoryKind.SelectedItem = "Merges";
            Assert.Single(window.Workspace.HistoryView.History.Items);
            Assert.Equal(1, reader.HistoryCalls);
            Capture(window, $"{theme}-merges");
            Assert.DoesNotContain(window.Workspace.HistoryView.History.GetVisualDescendants().OfType<GraphCell>(),
                cell => cell.IsEffectivelyVisible);
            window.Workspace.HistoryView.History.SelectedIndex = 0;
            window.Workspace.HistoryView.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.Workspace.HistoryView.History.Items);
            window.Workspace.HistoryView.HistoryKind.SelectedItem = "Non-merges";
            Assert.Equal(199, window.Workspace.HistoryView.History.ItemCount);
            window.Workspace.HistoryView.HistoryFilter.Text = "sidebar";
            Assert.True(window.Workspace.HistoryView.NoHistoryMatches.IsEffectivelyVisible);
            window.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.Workspace.HistoryView.History.Items);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-non-merges-small");
            window.Workspace.HistoryView.HistoryFilter.Text = "";
            Assert.Equal(202, window.Workspace.HistoryView.History.ItemCount);
            await window.Workspace.LoadAsync(repository);
            Assert.Equal(199, window.Workspace.HistoryView.History.ItemCount);
            window.Workspace.HistoryView.ClearHistoryFilter.Command!.Execute(null);
            Assert.Equal(200, window.Workspace.HistoryView.History.ItemCount);
            Assert.Equal("All commits", window.Workspace.HistoryView.HistoryKind.SelectedItem);
            window.Workspace.HistoryView.HistoryKind.SelectedItem = "Merges";
            await window.Workspace.LoadAsync(new("Projects/Meadow"));
            Toggle(window);
            Assert.Equal(200, window.Workspace.HistoryView.History.ItemCount);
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
            await window.Workspace.LoadAsync(new("Projects/Orchard"));
            Toggle(window);
            window.Workspace.HistoryView.History.SelectedIndex = 199;
            var start = Assert.IsType<Core.Commit>(window.Workspace.HistoryView.Details.DataContext);
            window.Workspace.HistoryView.CompareFrom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.Workspace.HistoryView.ComparePrompt.IsEffectivelyVisible);
            window.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Workspace.HistoryView.HistoryFilter.Text = "Create Orchard";
            Assert.Single(window.Workspace.HistoryView.History.Items);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            var theme = window.ActualThemeVariant.Key;
            Assert.Contains(start.ShortId, window.Workspace.HistoryView.CompareHint.Text);
            Capture(window, $"{theme}-choose-target");
            reader.FailFiles = true;
            window.Workspace.HistoryView.History.SelectedIndex = 0;
            Assert.True(window.Workspace.HistoryView.ComparePrompt.IsEffectivelyVisible);
            reader.FailFiles = false;
            window.Workspace.HistoryView.History.SelectedIndex = 0;
            Assert.Equal(start.Id, reader.BaseId);
            Assert.Contains("000000c7 → 000000ca", window.Workspace.HistoryView.Details.Comparison.Text);
            window.UpdateLayout();
            Capture(window, $"{theme}-comparison");
            window.Workspace.HistoryView.Details.CommitActionFilter.SelectedItem = "Renamed";
            Assert.Single(window.Workspace.HistoryView.Details.CommitFiles.Items);
            window.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window);
            Assert.Equal(start.Id, reader.DiffBaseId);
            Assert.Equal("icons/leaf.svg → images/leaf.svg", window.Workspace.HistoryView.Details.CommitDiff.DiffPath.Text);
            Capture(window, $"{theme}-diff-small");
            Assert.True(window.Workspace.HistoryView.Details.CommitDiff.DiffLines.Bounds.Height > 32);
            Assert.False(window.Workspace.HistoryView.Details.CommitDiff.HunkNavigation.IsVisible);
            Assert.False(window.Workspace.HistoryView.Details.CommitDiff.AddedCount.IsEffectivelyVisible);
            Assert.False(window.Workspace.HistoryView.Details.CommitDiff.RemovedCount.IsEffectivelyVisible);
            window.Workspace.HistoryView.Details.CommitDiff.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.Workspace.HistoryView.Details.CommitFiles.Items);
            Assert.False(window.Workspace.HistoryView.Details.CommitDiff.IsVisible);
            window.Workspace.HistoryView.CompareFrom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Workspace.HistoryView.CancelCompare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.Workspace.HistoryView.ComparePrompt.IsVisible);
            window.Workspace.HistoryView.History.SelectedIndex = 0;
            Assert.Null(reader.BaseId);
            Assert.Contains("Root commit", window.Workspace.HistoryView.Details.Comparison.Text);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            reader.FailFiles = true;
            window.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 0;
            Assert.Contains("Cannot read diff", window.Message.Text);
            Assert.Equal(-1, window.Workspace.HistoryView.Details.CommitFiles.SelectedIndex);
            reader.FailFiles = false;
            window.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window);
            Assert.Null(reader.DiffBaseId);
            var lines = window.Workspace.HistoryView.Details.CommitDiff.DiffLines.Items.Cast<DiffLine>().ToArray();
            Assert.False(lines[1].Removed);
            Assert.False(lines[2].Added);
            Assert.Equal(41, lines[^2].OldNumber);
            Assert.Equal(42, lines[^1].NewNumber);
            Assert.True(window.Workspace.HistoryView.Details.CommitDiff.HunkNavigation.IsEffectivelyVisible);
            Assert.Equal("+3", window.Workspace.HistoryView.Details.CommitDiff.AddedCount.Text);
            Assert.Equal("−2", window.Workspace.HistoryView.Details.CommitDiff.RemovedCount.Text);
            Assert.False(window.Workspace.HistoryView.Details.CommitDiff.PreviousHunk.IsEnabled);
            Assert.Equal("2 hunks", window.Workspace.HistoryView.Details.CommitDiff.HunkPosition.Text);
            window.Workspace.HistoryView.Details.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex);
            Assert.False(window.Workspace.HistoryView.Details.CommitDiff.PreviousHunk.IsEnabled);
            window.Workspace.HistoryView.Details.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(7, window.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex);
            Assert.Equal("Hunk 2 of 2", window.Workspace.HistoryView.Details.CommitDiff.HunkPosition.Text);
            Assert.False(window.Workspace.HistoryView.Details.CommitDiff.NextHunk.IsEnabled);
            Capture(window, $"{theme}-diff");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            window.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex = lines.Length - 1;
            window.Workspace.HistoryView.Details.CommitDiff.PreviousHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex);
            window.Workspace.HistoryView.Details.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(7, window.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex);
            Capture(window, $"{theme}-numbered-small");
            window.Workspace.HistoryView.CompareFrom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(window.Workspace.HistoryView.Details.CommitDiff.DiffLines.ItemsSource);
            reader.Files = [];
            await window.Workspace.LoadAsync(new("Projects/Orchard"));
            Assert.False(window.Workspace.HistoryView.ComparePrompt.IsVisible);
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
            window.Width = window.MinWidth;
            await window.Workspace.LoadAsync(new("Projects/Orchard"));
            Toggle(window);
            window.Workspace.HistoryView.History.SelectedIndex = 0;
            window.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window);
            window.Workspace.HistoryView.Details.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Width = 1250;
            window.UpdateLayout();
            Capture(window, $"{window.ActualThemeVariant.Key}-wide");
            Assert.True(window.Workspace.HistoryView.Details.CommitFilePanel.IsEffectivelyVisible);
            Assert.True(window.Workspace.HistoryView.Details.CommitFilePanel.Bounds.Right <= window.Workspace.HistoryView.Details.CommitDiff.Bounds.Left);
            Assert.True(window.Workspace.HistoryView.Details.CommitDiff.Bounds.Width >= 600);
            window.Width = 970;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            Assert.False(window.Workspace.HistoryView.Details.CommitFilePanel.IsVisible);
            Assert.Equal(3, window.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex);
            window.Width = 1300;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            window.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 1;
            await WaitForDiff(window, split: true);
            Assert.Contains("leaf.svg", window.Workspace.HistoryView.Details.CommitDiff.DiffPath.Text);
            Assert.False(window.Workspace.HistoryView.Details.CommitDiff.HunkNavigation.IsVisible);
            window.Workspace.HistoryView.Details.CommitPathFilter.Text = "src";
            Assert.False(window.Workspace.HistoryView.Details.CommitDiff.IsVisible);
            Assert.Single(window.Workspace.HistoryView.Details.CommitFiles.Items);
            window.Workspace.HistoryView.Details.CommitPathFilter.Text = "";
            window.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window, split: true);
            reader.FailFiles = true;
            window.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 1;
            Assert.False(window.Workspace.HistoryView.Details.CommitDiff.IsVisible);
            Assert.Equal(-1, window.Workspace.HistoryView.Details.CommitFiles.SelectedIndex);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Toggle(MainWindow window) => window.Workspace.Nav.SelectedIndex = window.Workspace.Nav.SelectedIndex == 0 ? 1 : 0;

    private static async Task WaitForWorkingDiff(MainWindow window)
    {
        for (var i = 0; i < 100 && window.Cancel.IsVisible; i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        Assert.True(window.Workspace.LocalView.WorkingDiff.IsEffectivelyVisible, window.Message.Text);
        Assert.True(window.Workspace.LocalView.WorkingDiff.HasContent);
    }

    private static async Task WaitForDiff(MainWindow window, bool split = false)
    {
        for (var i = 0; i < 100 && window.Cancel.IsVisible; i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        Assert.True(window.Workspace.HistoryView.Details.CommitDiff.IsEffectivelyVisible, window.Message.Text);
        Assert.Equal(split, window.Workspace.HistoryView.Details.CommitFilePanel.IsVisible);
        Assert.NotEmpty(window.Workspace.HistoryView.Details.CommitDiff.DiffLines.Items);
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

        public Task<RepositorySummary> SummaryAsync(Repository trustedRoot, CancellationToken token) => throw new NotSupportedException();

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
                    new("origin", "main")], ["v1.2.4", "v1.0.0"], Stashes, ["libs/core"]));

        public IReadOnlyList<string> Stashes { get; set; } = ["stash@{0}: WIP on main"];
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
                [new("src/Sidebar.cs", "MM"), new("README.md", ".M"), new("icons/leaf.svg", "??")], "00000000")
                { Upstream = "origin/feature/sidebar", Ahead = 2, Behind = 0 };
        }
    }
}
