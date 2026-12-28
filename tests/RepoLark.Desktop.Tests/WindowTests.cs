using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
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
            for (var i = 0; i < 200 && !window.Home.Add.IsEnabled; i++)
                await Task.Delay(50, TestContext.Current.CancellationToken);

            Assert.True(window.Home.Add.IsEnabled, window.StatusBar.Message.Text);
            Assert.StartsWith("Git ", window.StatusBar.VersionLabel.Text);
            window.ThemeChoice = (ThemePreference)2;
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            window.ThemeChoice = (ThemePreference)1;
            Assert.Equal(ThemeVariant.Light, window.ActualThemeVariant);
            window.ThemeChoice = (ThemePreference)0;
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
        var store = new SettingsStore { State = new() { Theme = ThemePreference.Dark } };
        var window = new MainWindow(new Reader(), settings: store);
        window.Show();
        try
        {
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            Assert.Equal(0, store.Saves);
            var toggle = window.TitleBar.ThemeToggle;
            Assert.Equal("Switch to light mode", ToolTip.GetTip(toggle));
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(ThemeVariant.Light, window.ActualThemeVariant);
            Assert.Equal("Switch to dark mode", ToolTip.GetTip(toggle));
            Assert.Equal(ThemePreference.Light, store.State.Theme);
            window.ThemeChoice = (ThemePreference)0;
            Assert.Equal(ThemePreference.System, store.State.Theme);
            Assert.Equal(2, store.Saves);
            store.Fail = true;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.StartsWith("Cannot save your settings", window.StatusBar.Message.Text);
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
            Assert.Equal(Token("Accent"), Part(check, "PART_Box").Background);
            Assert.Equal(Brushes.Transparent.Color, Assert.IsAssignableFrom<ISolidColorBrush>(Part(uncheck, "PART_Box").Background).Color);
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
        // The background summary has to agree with the full read, as it does with Git.
        var summary = new RepositoryStatus("feature/sidebar", "origin/feature/sidebar", [new("README.md", ".M")], "00000000")
            { Upstream = "origin/feature/sidebar", Ahead = 2, Behind = 0 };
        var reader = new Reader { Known = new() { ["Orchard"] = new(summary, null, null) } };
        var store = new Store();
        var window = new MainWindow(reader, store);
        window.Show();
        try
        {
            window.ThemeChoice = (ThemePreference)mode;
            var theme = mode == 1 ? ThemeVariant.Light : ThemeVariant.Dark;
            Assert.Equal(theme, window.ActualThemeVariant);
            Assert.Equal(mode == 1 ? "#fff4f5f7" : "#ff0e1014",
                Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color.ToString().ToLowerInvariant());
            Capture(window, $"{theme.Key}-welcome");
            var repository = new Repository("Projects/Orchard");
            window.OpenFolder(repository.RootPath);
            var view = window.ActiveView!;
            Assert.True(view.Trust.IsEffectivelyVisible);
            Assert.False(view.Workspace.IsVisible);
            Assert.False(window.StatusBar.Head.IsVisible);
            Assert.False(window.StatusBar.OpenCount.IsVisible);
            Assert.Empty(store.State.Repositories);
            Assert.Equal(0, reader.Calls);
            Capture(window, $"{theme.Key}-trust");
            var approve = view.Trust.TrustButton;
            approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.ActiveView!.Workspace.Body.IsEffectivelyVisible);
            Assert.False(view.Trust.IsVisible);
            Assert.Equal(1, reader.Calls);
            Assert.Equal("1 staged    2 unstaged    1 untracked    0 conflicts", ToolTip.GetTip(window.ActiveView!.Workspace.LocalNav));
            Assert.Equal("3", window.ActiveView!.Workspace.LocalCount.Text);
            Assert.Equal("feature/sidebar", window.ActiveView!.Workspace.Branch.Text);
            Assert.Equal("Orchard", window.ActiveView!.Workspace.Project.Text);
            Assert.Equal("Push 2 commits", window.ActiveView!.Workspace.SyncText.Text);
            Assert.Equal("Orchard", Assert.Single(store.State.Repositories).Path.Split('/', '\\')[^1]);
            Assert.True(window.StatusBar.Head.IsEffectivelyVisible);
            Assert.Equal("feature/sidebar", window.StatusBar.Branch.Text);
            Assert.Equal("↑2", window.StatusBar.Sync.Text);
            Assert.Equal("1 of 1 repository open", window.StatusBar.OpenCount.Text);
            Assert.NotEmpty(window.StatusBar.Platform.Text!);
            // Left to right: what the app last did, the repository, the versions, then the open count at the edge.
            window.UpdateLayout();
            var order = new Control[] { window.StatusBar.Message, window.StatusBar.Head, window.StatusBar.Platform, window.StatusBar.OpenCount }
                .Select(part => part.TranslatePoint(default, window)!.Value.X).ToArray();
            Assert.Equal(14, order[0]);
            Assert.Equal(order.Order(), order);
            Assert.Equal(window.ClientSize.Width - 14,
                window.StatusBar.OpenCount.TranslatePoint(new Point(window.StatusBar.OpenCount.Bounds.Width, 0), window)!.Value.X);
            Capture(window, $"{theme.Key}-workspace");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme.Key}-small");
            Assert.True(window.ActiveView!.Workspace.LocalView.FileList.Bounds.Height >= 3 * 28, window.ActiveView!.Workspace.LocalView.FileList.Bounds.ToString());
            var lastRefresh = window.StatusBar.Message.Text;
            Assert.StartsWith("Last refresh ", lastRefresh);
            var refresh = window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!);
            Assert.True(window.StatusBar.Cancel.IsVisible);
            window.StatusBar.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await refresh;
            Assert.StartsWith("Canceled", window.StatusBar.Message.Text);
            Assert.EndsWith(lastRefresh, window.StatusBar.Message.Text);
            Assert.True(window.ActiveView!.Workspace.Refresh.IsEnabled);
            await window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!);
            Assert.StartsWith("Cannot read status", window.ActiveView!.Workspace.Problem.Text);
            Assert.True(window.ActiveView!.Workspace.Problem.IsEffectivelyVisible);
            Assert.Equal(lastRefresh, window.StatusBar.Message.Text);
            Capture(window, $"{theme.Key}-refresh-error");
            Assert.NotEqual(0, window.ActiveView!.Workspace.LocalView.FileList.ItemCount);
            window.Shell.Close((RepositoryTab)window.Shell.ActiveTab);
            Assert.False(window.StatusBar.Head.IsVisible);
            Assert.Equal("0 of 1 repository open", window.StatusBar.OpenCount.Text);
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
            window.ThemeChoice = (ThemePreference)mode;
            await window.OpenAsync(new("Projects/Orchard"));
            Assert.Equal(0, reader.HistoryCalls);
            Toggle(window);
            Assert.Equal(200, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            Assert.True(window.ActiveView!.Workspace.HistoryView.More.IsVisible);
            window.ActiveView!.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(203, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            Assert.False(window.ActiveView!.Workspace.HistoryView.More.IsVisible);
            window.UpdateLayout();
            window.ActiveView!.Workspace.HistoryView.History.ScrollIntoView(202);
            window.UpdateLayout();
            var theme = window.ActualThemeVariant.Key;
            Capture(window, $"{theme}-history");
            var cells = window.ActiveView!.Workspace.HistoryView.History.GetVisualDescendants().OfType<GraphCell>().ToArray();
            Assert.InRange(cells.Length, 4, 30);
            var rows = cells.Select(c => c.DataContext).OfType<GraphRow>().ToArray();
            Assert.Equal([0, 1], rows.Single(r => r.Commit.ShortId == "000000c7").Targets);
            var side = rows.Single(r => r.Commit.ShortId == "000000c8");
            Assert.Equal(1, side.Incoming);
            Assert.Equal("Branch feature/sidebar", side.Commit.Labels);
            Assert.Contains(window.ActiveView!.Workspace.HistoryView.History.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "feature/sidebar");
            Assert.Equal([0], side.Continuing);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose(); // Apply the resized viewport before scrolling.
            var scroll = window.ActiveView!.Workspace.HistoryView.History.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(scroll.Viewport.Height >= 4 * 40, scroll.Viewport.ToString());
            scroll.Offset = new Vector(0, scroll.Extent.Height - scroll.Viewport.Height - 2 * cells[0].Bounds.Height);
            window.UpdateLayout();
            Capture(window, $"{theme}-history-small");
            Toggle(window);
            Assert.True(window.ActiveView!.Workspace.LocalView.IsVisible);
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
            window.ThemeChoice = (ThemePreference)mode;
            await window.OpenAsync(new("Projects/Orchard"));
            Toggle(window);
            window.ActiveView!.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 199;
            Assert.StartsWith("Cannot read changed files", window.ActiveView!.Workspace.HistoryView.Problem.Text);
            Assert.True(window.ActiveView!.Workspace.HistoryView.Problem.IsEffectivelyVisible);
            Capture(window, $"{mode}-files-error");
            Assert.Equal(-1, window.ActiveView!.Workspace.HistoryView.History.SelectedIndex);
            reader.FailFiles = false;
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 199;
            Assert.True(window.ActiveView!.Workspace.HistoryView.Details.IsVisible);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Problem.IsVisible);
            Assert.Equal(["main", "origin/main", "v1.0"], window.ActiveView!.Workspace.HistoryView.Details.CommitLabels.Items.Cast<RefChip>().Select(chip => chip.Name));
            Assert.True(window.ActiveView!.Workspace.HistoryView.Details.CommitLabels.IsVisible);
            Assert.Contains("first parent 000000c9", window.ActiveView!.Workspace.HistoryView.Details.Comparison.Text);
            Assert.Equal(3, window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.ItemCount);
            window.UpdateLayout();
            // The list stays beside the details; Back shows while a diff covers it.
            Assert.False(window.ActiveView!.Workspace.HistoryView.Back.IsVisible);
            Assert.True(window.ActiveView!.Workspace.HistoryView.History.IsVisible);
            var theme = window.ActualThemeVariant.Key;
            Capture(window, $"{theme}-details");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            Capture(window, $"{theme}-details-small");
            Assert.True(window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.Bounds.Height > 32);
            window.ActiveView!.Workspace.HistoryView.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.ActiveView!.Workspace.HistoryView.History.IsVisible);
            Assert.Equal(203, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            Assert.Equal(2, reader.HistoryCalls);
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 202;
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitLabels.IsVisible);
            Assert.Contains("Root commit", window.ActiveView!.Workspace.HistoryView.Details.Comparison.Text);
            Toggle(window);
            Assert.True(window.ActiveView!.Workspace.LocalView.IsVisible);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task OneListShowsWhatIsStaged(int mode)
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
            window.ThemeChoice = (ThemePreference)mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.OpenAsync(repository);
            var view = window.ActiveView!.Workspace.LocalView;
            Assert.EndsWith("1 conflict", (string)ToolTip.GetTip(window.ActiveView!.Workspace.LocalNav)!);
            Assert.Equal("5", window.ActiveView!.Workspace.LocalCount.Text);
            // A row for each file. Its box shows the index: ticked, a dash for part of the file, or empty.
            ChangeEntry[] Listed() => view.FileList.Items.Cast<ChangeEntry>().ToArray();
            Assert.Equal(5, view.FileList.ItemCount);
            Assert.Equal([null, false, false, false, true], Listed().Select(e => e.Checked));
            Assert.Equal(["Modified", "Modified", "New", "Conflict", "Renamed"], Listed().Select(e => e.Kind));
            Assert.Equal("Modified: src/Sidebar.cs, partly staged", Listed()[0].Description);
            Assert.Equal("Conflict: src/Tree.cs", Listed()[3].Description);
            Assert.Equal("Renamed: Old/Intro.md → docs/guide.md, staged", Listed()[4].Description);
            Assert.Equal("2 of 5 files staged", view.StagedHeader.Text);
            Assert.Null(view.CheckAll.IsChecked);
            Assert.True(view.CheckAll.IsEnabled);
            window.UpdateLayout();
            var boxes = view.FileList.GetVisualDescendants().OfType<CheckBox>().ToArray();
            Assert.Equal([null, false, false, false, true], boxes.Select(box => box.IsChecked));
            Assert.False(boxes[3].IsEnabled); // A conflict is resolved with Git first.
            // A conflict blocks the commit, whatever else is staged.
            view.CommitSubject.Text = "Tidy the sidebar";
            Assert.False(view.CommitButton.IsEnabled);
            Assert.Equal("Resolve conflicts first", view.CommitNote.Text);
            view.CommitSubject.Text = null;
            Assert.Equal("Add a summary", view.Model.CommitText);
            Capture(window, $"{theme}-working");

            view.PathFilter.Text = "SRC/";
            Assert.Equal(3, view.FileList.ItemCount);
            Assert.Equal("1 of 3 shown files staged", view.StagedHeader.Text);
            Assert.Equal("Stage shown files", view.Model.CheckAllText);
            Assert.True(view.ClearFilters.IsEffectivelyVisible);
            // The filter hides staged files, but a commit still includes them.
            Assert.Equal("Add a summary", view.Model.CommitText);
            Capture(window, $"{theme}-filtered");
            view.PathFilter.Text = "intro";
            Assert.Equal(reader.Files[4], Assert.Single(Listed()).File);
            Assert.True(view.CheckAll.IsChecked);
            Assert.Equal("Unstage shown files", view.Model.CheckAllText);
            Assert.False(view.NoFiles.IsEffectivelyVisible);
            view.PathFilter.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Null(view.PathFilter.Text);
            view.PathFilter.Text = "missing";
            Assert.True(view.NoFiles.IsEffectivelyVisible);
            Assert.Equal("No files match the filter.", view.NoFiles.Text);
            Assert.False(view.CheckAll.IsEnabled);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-empty");
            var point = view.ClearFilters.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(5, view.FileList.ItemCount);
            Assert.False(view.ClearFilters.IsEffectivelyVisible);
            Capture(window, $"{theme}-working-small");

            var row = view.FileList.ContainerFromIndex(1)!.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Inlines?.Count > 0);
            Assert.Equal("Menu.cs", ((Avalonia.Controls.Documents.Run)row.Inlines![0]).Text);

            view.UntrackedToggle.IsChecked = false;
            Assert.Equal(4, view.FileList.ItemCount);
            Assert.Equal("2 of 4 shown files staged", view.StagedHeader.Text);
            view.UntrackedToggle.IsChecked = true;
            Assert.Equal(5, view.FileList.ItemCount);

            // Filters survive a refresh and reset for another repository.
            view.PathFilter.Text = "tree";
            await window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!);
            Assert.Equal(1, view.FileList.ItemCount);
            reader.Files = [new("src/Tree.cs", "M."), new("README.md", "UU")];
            await window.OpenAsync(new("Projects/Meadow"));
            view = window.ActiveView!.Workspace.LocalView;
            Assert.Null(view.PathFilter.Text);
            Assert.Equal(2, view.FileList.ItemCount);
            reader.Files = [];
            await window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!);
            Assert.Equal("No local changes.", view.NoFiles.Text);
            Assert.Equal("No changes", view.StagedHeader.Text);
            Assert.False(view.CheckAll.IsEnabled);
            Assert.Equal("No local changes. Your working tree matches the last commit.", view.WorkingHint.Text);
            Assert.False(window.ActiveView!.Workspace.LocalBadge.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReviewBothSidesOfAFileInOneDiff(int mode)
    {
        var reader = new Reader { Files = [new("src/Sidebar.cs", "MM"), new("icons/leaf.svg", "??")] };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemeChoice = (ThemePreference)mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.OpenAsync(repository);
            Assert.True(window.ActiveView!.Workspace.LocalView.WorkingEmpty.IsVisible);
            Assert.False(window.ActiveView!.Workspace.LocalView.WorkingDiff.IsVisible);
            Assert.Equal("Select a file to review its changes.", window.ActiveView!.Workspace.LocalView.WorkingHint.Text);
            Capture(window, $"{theme}-no-selection");

            var view = window.ActiveView!.Workspace.LocalView;
            view.FileList.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            // The staged hunks and the rest come in one diff, each in a card with its own button.
            Assert.Equal(2, reader.WorkingCalls);
            Assert.Equal("src/Sidebar.cs", view.WorkingDiff.DiffPath.Text);
            Assert.Equal("+4", view.WorkingDiff.AddedCount.Text);
            Assert.Equal("2 hunks", view.WorkingDiff.HunkPosition.Text);
            var headers = view.WorkingDiff.DiffLines.Items.OfType<HunkRow>().ToArray();
            Assert.Equal(["Staged. Unstage", "Stage hunk"], headers.Select(row => row.Action));
            Assert.False(view.WorkingEmpty.IsVisible);
            Assert.False(view.WorkingDiff.CloseButton.IsVisible);
            Assert.True(view.WorkingDiff.DiscardButton.IsVisible);
            Assert.True(view.WorkingDiff.DiscardButton.IsEnabled);
            Capture(window, $"{theme}-working-diff");

            view.FileList.SelectedIndex = 1;
            await WaitForWorkingDiff(window);
            Assert.Equal("icons/leaf.svg", view.WorkingDiff.DiffPath.Text);
            Assert.False(view.WorkingDiff.Notice.IsVisible);
            Assert.Equal(3, reader.WorkingCalls);
            Capture(window, $"{theme}-untracked");

            reader.FailFiles = true;
            window.ActiveView!.Workspace.LocalView.FileList.SelectedIndex = 0;
            Assert.StartsWith("Cannot read diff", window.ActiveView!.Workspace.LocalView.Problem.Text);
            Assert.True(window.ActiveView!.Workspace.LocalView.Problem.IsEffectivelyVisible);
            Capture(window, $"{theme}-diff-error");
            Assert.Equal(-1, window.ActiveView!.Workspace.LocalView.FileList.SelectedIndex);
            Assert.True(window.ActiveView!.Workspace.LocalView.WorkingEmpty.IsVisible);
            reader.FailFiles = false;

            window.ActiveView!.Workspace.LocalView.FileList.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            Assert.False(window.ActiveView!.Workspace.LocalView.Problem.IsVisible);
            await window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!);
            Assert.Equal(-1, window.ActiveView!.Workspace.LocalView.FileList.SelectedIndex);
            Assert.True(window.ActiveView!.Workspace.LocalView.WorkingEmpty.IsVisible);
            Assert.False(window.ActiveView!.Workspace.LocalView.WorkingDiff.IsVisible);

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.ActiveView!.Workspace.LocalView.FileList.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            Capture(window, $"{theme}-working-diff-small");
            Assert.True(window.ActiveView!.Workspace.LocalView.WorkingDiff.DiffLines.Bounds.Height > 32);
            Assert.True(window.ActiveView!.Workspace.LocalView.CommitDescription.IsEffectivelyVisible);
            Assert.True(window.ActiveView!.Workspace.LocalView.CommitSubject.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task StageUnstageAndCommit(int mode)
    {
        var reader = new Reader
        {
            Files = [new("src/Sidebar.cs", ".M"), new("src/Tree.cs", "M."), new("icons/leaf.svg", "??"), new("vendor/kit/", "??")]
        };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemeChoice = (ThemePreference)mode;
            var theme = window.ActualThemeVariant.Key;
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var view = workspace.LocalView;
            async Task Click(Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => !workspace.IsBusy);
            }
            // A click as the pointer makes it, so the box toggles itself first.
            async Task Press(Control control)
            {
                window.UpdateLayout();
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                await WaitFor(() => !workspace.IsBusy);
            }
            string[] Staged() => view.Model.Files.Where(e => e.File.Staged).Select(e => e.File.Path).ToArray();
            CheckBox Box(int index)
            {
                window.UpdateLayout();
                return view.FileList.ContainerFromIndex(index)!.GetVisualDescendants().OfType<CheckBox>().Single();
            }

            // Ticking a file stages it, without opening it. Ticking it again takes it out.
            await Press(Box(0));
            Assert.Equal("stage src/Sidebar.cs", reader.Writes[^1]);
            Assert.Equal(["src/Sidebar.cs", "src/Tree.cs"], Staged());
            Assert.True(Box(0).IsChecked);
            Assert.False(view.WorkingDiff.IsVisible);
            await Press(Box(0));
            Assert.Equal("unstage src/Sidebar.cs", reader.Writes[^1]);
            Assert.False(Box(0).IsChecked);

            // Space does the same from the keyboard, and the open file stays open.
            view.FileList.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            Capture(window, $"{theme}-stage-ready");
            view.FileList.ContainerFromIndex(0)!.Focus();
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            await WaitFor(() => !workspace.IsBusy);
            Assert.Equal("stage src/Sidebar.cs", reader.Writes[^1]);
            Assert.Equal("src/Sidebar.cs", view.Open!.File.Path);
            await WaitForWorkingDiff(window);
            Assert.Equal("Staged. Unstage", Assert.Single(view.WorkingDiff.DiffLines.Items.OfType<HunkRow>()).Action);

            // The button of a hunk moves that hunk.
            Button Hunk() => view.WorkingDiff.DiffLines.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("hunkAction"));
            await Press(Hunk());
            Assert.Equal("unstage hunk src/Sidebar.cs", reader.Writes[^1]);
            Assert.StartsWith("@@ -1 +1,3 @@", reader.Hunk!.Text);
            Assert.Equal("src/Sidebar.cs", view.Open!.File.Path);

            // A hunk that changed since it was shown is left alone, and says so.
            await WaitForWorkingDiff(window);
            reader.WriteError = new StaleDiffException();
            await Press(Hunk());
            Assert.StartsWith("The file changed since its diff was read", view.CommitProblem.Text);
            reader.WriteError = null;

            // A file too large to preview keeps its pane, and its box still stages it.
            reader.TooLarge = true;
            view.FileList.SelectedIndex = 2;
            await WaitFor(() => !workspace.IsBusy);
            Assert.True(view.WorkingDiff.IsVisible);
            Assert.Contains("2 MiB", view.WorkingDiff.Notice.Text);
            Assert.True(Box(2).IsEnabled);
            reader.TooLarge = false;

            // Another repository folder cannot be staged from here, and the header box leaves it alone.
            Assert.False(Box(3).IsEnabled);
            Assert.Equal("This folder is another repository", ToolTip.GetTip(Box(3)));
            await Press(view.CheckAll);
            // Sidebar.cs has nothing left to stage.
            Assert.Equal("stage icons/leaf.svg", reader.Writes[^1]);
            // With nothing left to stage, the header box takes everything out.
            Assert.Equal("Unstage all", view.Model.CheckAllText);
            await Press(view.CheckAll);
            Assert.Equal("unstage src/Sidebar.cs src/Tree.cs icons/leaf.svg", reader.Writes[^1]);
            Assert.False(view.CheckAll.IsChecked);
            Assert.False(view.CommitButton.IsEnabled);

            // A filter narrows what the header box moves, and it says so.
            view.PathFilter.Text = "tree";
            Assert.Equal("Stage shown files", view.Model.CheckAllText);
            await Press(view.CheckAll);
            Assert.Equal("stage src/Tree.cs", reader.Writes[^1]);
            view.PathFilter.Text = null;
            Assert.Equal("Stage all", view.Model.CheckAllText);

            // A commit needs a summary, then takes the whole draft.
            Assert.False(view.CommitButton.IsEnabled);
            Assert.Equal("Add a summary", view.Model.CommitText);
            view.CommitSubject.Text = "  Grow the tree ";
            view.CommitDescription.Text = "Roots first.\r\nThen leaves.\n";
            Assert.True(view.CommitButton.IsEnabled);
            Assert.EndsWith("Enter to commit", view.CommitNote.Text);
            Capture(window, $"{theme}-commit-ready");
            // The accent stays accent under the pointer.
            window.UpdateLayout();
            var primary = view.CommitButton;
            window.MouseMove(primary.TranslatePoint(new Point(primary.Bounds.Width / 2, primary.Bounds.Height / 2), window)!.Value);
            Capture(window, $"{theme}-commit-hover");
            Assert.True(window.TryFindResource("AccentHover", window.ActualThemeVariant, out var hover));
            Assert.Same(hover, primary.GetVisualDescendants().OfType<ContentPresenter>().First().Background);

            // A refused commit keeps the draft and says why.
            reader.WriteError = new GitException("Git command failed.", "pre-commit hook: tests failed");
            var writes = reader.Writes.Count;
            view.CommitDescription.Focus();
            var command = Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta
                ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.Enter, command, PhysicalKey.Enter, null);
            await WaitFor(() => !workspace.IsBusy);
            Assert.Equal(writes + 1, reader.Writes.Count);
            Assert.Equal("commit Grow the tree\n\nRoots first.\nThen leaves.", reader.Writes[^1]);
            Assert.Equal("Cannot commit. Your message is kept.", view.CommitProblem.Text);
            Assert.Equal("pre-commit hook: tests failed", view.CommitProblem.Detail);
            Assert.Equal("  Grow the tree ", view.CommitSubject.Text);
            Assert.True(view.CommitProblem.IsEffectivelyVisible);
            Capture(window, $"{theme}-commit-error");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-commit-error-small");
            window.UpdateLayout();
            var button = view.CommitProblem.TranslatePoint(new Point(0, view.CommitProblem.Bounds.Height), window)!.Value;
            Assert.True(button.Y <= window.Bounds.Height, $"The message ends at {button.Y}");
            reader.WriteError = null;

            // A commit can be canceled, and says so.
            reader.DelayWrite = true;
            view.CommitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.StatusBar.Cancel.IsVisible);
            Assert.False(view.CommitButton.IsEnabled);
            Assert.False(view.CheckAll.IsEnabled);
            Assert.True(view.CommitSubject.IsReadOnly);
            Capture(window, $"{theme}-committing");
            await Click(window.StatusBar.Cancel);
            Assert.StartsWith("Commit canceled", window.StatusBar.Message.Text);
            Assert.Equal("  Grow the tree ", view.CommitSubject.Text);
            Assert.False(view.CommitProblem.IsVisible);
            reader.DelayWrite = false;

            // Something else changed the index, so the new list is shown instead of committed.
            var shown = reader.Files!;
            reader.Files = [.. shown, new("secrets.env", "A.")];
            writes = reader.Writes.Count;
            await Click(view.CommitButton);
            Assert.Equal(writes, reader.Writes.Count);
            Assert.StartsWith("The staged files changed", view.CommitProblem.Text);
            Assert.Contains("secrets.env", Staged());

            await Click(view.CommitButton);
            Assert.Equal(writes + 1, reader.Writes.Count);
            Assert.Null(view.CommitSubject.Text);
            Assert.Null(view.CommitDescription.Text);
            Assert.False(view.CommitProblem.IsVisible);
            Assert.Empty(Staged());
            Assert.StartsWith("Committed 1111111.", window.StatusBar.Message.Text);
            Assert.Equal("Stage files to commit", view.Model.CommitText);
            Capture(window, $"{theme}-committed");

            // A failed stage says so beside the lists, and the status is read again.
            reader.WriteError = new GitException("Git command failed.", "Unable to create index.lock: File exists.");
            var calls = reader.Calls;
            await Press(view.CheckAll);
            Assert.StartsWith("Cannot stage", view.CommitProblem.Text);
            Assert.Contains("index.lock", view.CommitProblem.Detail);
            // Check the index at admission, then refresh after Git reports the lock.
            Assert.Equal(calls + 2, reader.Calls);
            Assert.True(view.CheckAll.IsEnabled);
            reader.WriteError = null;
            await workspace.LoadAsync(workspace.Repository!);
            Assert.False(view.CommitProblem.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ChangedFilesCanBeShownAsATree(int mode)
    {
        var reader = new Reader
        {
            Files = [new("src/app/Views/Sidebar.cs", "M."), new("README.md", ".M"), new("src/app/Views/Tree.cs", ".M"),
                new("src/app/App.cs", ".M"), new("docs/plan/notes.md", "??")]
        };
        var store = new SettingsStore();
        var window = new MainWindow(reader, settings: store) { Height = 900 };
        window.Show();
        try
        {
            window.ThemeChoice = (ThemePreference)mode;
            var theme = window.ActualThemeVariant.Key;
            await window.OpenAsync(new("Projects/Orchard"));
            var view = window.ActiveView!.Workspace.LocalView;
            static string[] Rows(ListBox list) => list.Items.Select(row => row is FolderRow folder
                ? $"{folder.Depth} {folder.Name}/" : $"{((ChangeEntry)row!).Depth} {((ChangeEntry)row).File.FileName}").ToArray();
            void Click(ListBox list, int index)
            {
                window.UpdateLayout();
                var row = list.ContainerFromIndex(index)!;
                var point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }

            Assert.Equal(5, view.FileList.ItemCount);
            view.TreeToggle.IsChecked = true;
            Assert.True(store.State.FilesAsTree);
            // Folders come first, and a folder holding only a folder shares its line.
            string[] all = ["0 docs/plan/", "1 notes.md", "0 src/app/", "1 Views/", "2 Sidebar.cs", "2 Tree.cs", "1 App.cs", "0 README.md"];
            Assert.Equal(all, Rows(view.FileList));
            Assert.Equal("1 of 5 files staged", view.StagedHeader.Text);

            view.FileList.SelectedIndex = 5;
            await WaitForWorkingDiff(window);
            Capture(window, $"{theme}-changes-tree");

            // Closing a folder leaves the diff open, and opening it brings the selection back.
            Click(view.FileList, 2);
            Assert.Equal(["0 docs/plan/", "1 notes.md", "0 src/app/", "0 README.md"], Rows(view.FileList));
            Assert.True(view.WorkingDiff.IsVisible);
            Click(view.FileList, 2);
            Assert.Equal(all, Rows(view.FileList));
            Assert.Equal("Tree.cs", Assert.IsType<ChangeEntry>(view.FileList.SelectedItem).File.FileName);
            Assert.Equal(1, reader.WorkingCalls);

            // The keyboard does the same.
            window.UpdateLayout();
            view.FileList.SelectedIndex = 0;
            view.FileList.ContainerFromIndex(0)!.Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
            Assert.Equal(7, view.FileList.ItemCount);
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Assert.Equal(all, Rows(view.FileList));

            // A search opens closed folders without forgetting them.
            Click(view.FileList, 2);
            view.PathFilter.Text = "tree";
            Assert.Equal(["0 src/app/Views/", "1 Tree.cs"], Rows(view.FileList));
            view.PathFilter.Text = "";
            Assert.Equal(4, view.FileList.ItemCount);

            // Back to the flat list, with the open file still selected.
            view.TreeToggle.IsChecked = false;
            Assert.False(store.State.FilesAsTree);
            Assert.Equal(5, view.FileList.ItemCount);
            Assert.Equal("Tree.cs", Assert.IsType<ChangeEntry>(view.FileList.SelectedItem).File.FileName);
            Assert.True(view.WorkingDiff.IsVisible);

            // Commit details follow the same choice, whichever side changes it.
            view.TreeToggle.IsChecked = true;
            Toggle(window);
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 0;
            var details = window.ActiveView!.Workspace.HistoryView.Details;
            Assert.True(details.CommitTreeToggle.IsChecked);
            Assert.Equal(["0 images/", "1 leaf.svg", "0 src/", "1 Sidebar.cs", "0 README.md"], Rows(details.CommitFiles));
            window.UpdateLayout();
            Capture(window, $"{theme}-commit-files");
            details.CommitFiles.SelectedIndex = 3;
            await WaitForDiff(window);
            Capture(window, $"{theme}-commit-tree");
            details.CommitTreeToggle.IsChecked = false;
            Assert.Equal(3, details.CommitFiles.ItemCount);
            Assert.True(details.CommitDiff.IsVisible);
            Assert.False(view.TreeToggle.IsChecked);
            Assert.False(store.State.FilesAsTree);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LongDiffLinesScrollAndKeepTheirColors(int mode)
    {
        var reader = new Reader
        {
            Files = [new("src/Sidebar.cs", ".M")],
            Patch = $"diff --git a/src/Sidebar.cs b/src/Sidebar.cs\n--- a/src/Sidebar.cs\n+++ b/src/Sidebar.cs\n@@ -1,2 +1,2 @@\n-using Tree;\n+{new string('x', 200)}\n+short\n context\n\\ No newline at end of file\n"
        };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemeChoice = (ThemePreference)mode;
            await window.OpenAsync(new("Projects/Orchard"));
            window.ActiveView!.Workspace.LocalView.FileList.SelectedIndex = 0;
            await WaitForWorkingDiff(window);
            var view = window.ActiveView!.Workspace.LocalView.WorkingDiff;
            var diff = view.DiffLines;
            var rows = diff.Items.Cast<DiffRow>().ToArray();
            window.UpdateLayout();
            Capture(window, $"{window.ActualThemeVariant.Key}-wrapped-lines");
            // The hunk's header row, then its lines.
            Assert.IsType<HunkRow>(rows[0]);
            Assert.Equal(["", "−", "+", "+", "", ""], rows.Select(row => row.Sign));
            Assert.Equal(["Removed, line 1: using Tree;", "Added, line 2: short", "Line 3: context"],
                new[] { 1, 3, 4 }.Select(index => Spoken(diff, index)));
            Assert.Equal("using Tree;", rows[1].Code);
            Assert.Equal("context", rows[4].Code);
            Assert.Equal("\\ No newline at end of file", rows[5].Code);

            Grid Line(int index) => diff.ContainerFromIndex(index)!.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Classes.Contains("line"));
            var scroll = diff.GetVisualDescendants().OfType<ScrollViewer>().First();
            // Lines wrap at first: the long one takes several, and there is nothing to scroll sideways.
            Assert.True(view.WrapLines.IsChecked);
            Assert.True(Line(2).Bounds.Height >= 44);
            Assert.Equal(0, Line(2).Bounds.Height % 22);
            Assert.False(scroll.Extent.Width > scroll.Viewport.Width + 1);

            view.WrapLines.IsChecked = false;
            view.WrapLines.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.All(Enumerable.Range(1, rows.Length - 1), index =>
            {
                Assert.Equal(22, Line(index).Bounds.Height);
                Assert.Equal(Line(1).Children[^1].TranslatePoint(default, view), Line(index).Children[^1].TranslatePoint(default, view)
                    ?.WithY(Line(1).Children[^1].TranslatePoint(default, view)!.Value.Y));
            });
            Assert.True(scroll.Extent.Width > scroll.Viewport.Width);
            scroll.Offset = new Vector(scroll.Extent.Width, 0);
            window.UpdateLayout();
            Capture(window, $"{window.ActualThemeVariant.Key}-long-lines");
            // The colors of short rows reach the far edge of the card as well.
            using var frame = window.CaptureRenderedFrame();
            Color Edge(int index) => PixelAt(frame!, new Point(diff.TranslatePoint(new Point(diff.Bounds.Width - 30, 0), window)!.Value.X,
                Line(index).TranslatePoint(new Point(0, 3), window)!.Value.Y));
            Assert.Equal(Edge(2), Edge(3));
            Assert.Equal(3, new[] { Edge(1), Edge(3), Edge(4) }.Distinct().Count());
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
            window.ThemeChoice = (ThemePreference)mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.OpenAsync(repository);
            window.UpdateLayout();
            Assert.False(window.ActiveView!.Workspace.Branches.IsVisible);
            window.ActiveView!.Workspace.BranchPicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, window.ActiveView!.Workspace.Nav.SelectedIndex);
            Assert.True(window.ActiveView!.Workspace.Branches.IsEffectivelyVisible);
            Assert.False(window.ActiveView!.Workspace.LocalView.IsVisible);
            window.UpdateLayout();
            IReadOnlyList<RefNode> Roots() => Assert.IsAssignableFrom<IReadOnlyList<RefNode>>(window.ActiveView!.Workspace.Branches.Refs.ItemsSource);
            var roots = Roots();
            Assert.Equal(["Remotes", "Tags", "Submodules"], roots.Select(r => r.Name));
            // Local folders use the same order as remotes.
            var locals = window.ActiveView!.Workspace.Branches.Locals;
            RefNode LocalRoot() => Assert.IsType<RefNode>(Assert.Single(locals.Items));
            Assert.Equal(["feat", "fix", "main"], LocalRoot().Children.Select(node => node.Name));
            LocalRoot().Children[1].IsExpanded = false;
            string[] Listed() => BranchTests.Rows(locals).Select(row => row.Name).ToArray();
            Assert.Equal(["feat/severity-colour", "feat/small-windows", "fix/grid-input-hardening", "main"], Listed());
            Assert.Equal("feat/small-windows", BranchTests.Rows(locals).Single(row => row.IsCurrent).Name);
            var origin = Assert.Single(roots[0].Children);
            Assert.Equal("origin", origin.Name);
            Assert.True(origin.IsExpanded);
            Assert.Equal(["feat", "fix", "main"], origin.Children.Select(b => b.Name));
            Assert.All(origin.Children.Where(c => c.Kind == RefKind.Folder), f => Assert.False(f.IsExpanded));
            Assert.Equal("origin/feat/small-windows", origin.Children[0].Children[1].ToolTip);
            Assert.Equal("Remotes", Spoken(window.ActiveView!.Workspace.Branches.Refs, 0));
            Assert.Equal(["v1.2.4", "v1.0.0"], roots[1].Children.Select(t => t.Name));
            Assert.Equal(["libs/core"], roots[2].Children.Select(t => t.Name));
            Capture(window, $"{theme}-branches");

            // The view and the layout the user chose survive a refresh.
            roots[1].IsExpanded = false;
            origin.Children[0].IsExpanded = true;
            window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            Assert.NotSame(roots, Roots());
            Assert.True(window.ActiveView!.Workspace.Branches.IsVisible);
            roots = Roots();
            Assert.False(roots[1].IsExpanded);
            Assert.True(roots[0].Children[0].Children[0].IsExpanded);

            window.ActiveView!.Workspace.Branches.RefFilter.Text = "GRID";
            Assert.True(Assert.Single(LocalRoot().Children).IsExpanded);
            Assert.Equal(["fix/grid-input-hardening"], Listed());
            var remotes = Assert.Single(Roots());
            Assert.Equal("Remotes", remotes.Name);
            Assert.True(remotes.IsExpanded);
            Assert.Equal("grid-input-hardening", Assert.Single(Assert.Single(Assert.Single(remotes.Children).Children).Children).Name);
            Capture(window, $"{theme}-branches-filter");
            window.ActiveView!.Workspace.Branches.RefFilter.Text = "v1.0";
            Assert.Equal(["Tags"], Roots().Select(r => r.Name));
            window.ActiveView!.Workspace.Branches.RefFilter.Text = "nothing like this";
            Assert.True(window.ActiveView!.Workspace.Branches.NoRefs.IsEffectivelyVisible);
            window.ActiveView!.Workspace.Branches.RefFilter.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Null(window.ActiveView!.Workspace.Branches.RefFilter.Text);
            Assert.Equal(3, Roots().Count);
            Assert.False(LocalRoot().Children[1].IsExpanded);
            Assert.False(Roots()[1].IsExpanded);
            Assert.False(window.ActiveView!.Workspace.Branches.NoRefs.IsEffectivelyVisible);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-branches-small");

            window.ActiveView!.Workspace.Nav.SelectedIndex = 3;
            window.UpdateLayout();
            Assert.False(window.ActiveView!.Workspace.Branches.IsVisible);
            var stash = Assert.Single(window.ActiveView!.Workspace.Stashes.StashList.Items.Cast<StashItem>());
            Assert.Equal(("stash@{0}", "WIP on main"), (stash.Name, stash.Message));
            Capture(window, $"{theme}-stashes");
            window.ActiveView!.Workspace.Stashes.StashFilter.Text = "missing";
            Assert.Equal("No stashes match the filter.", window.ActiveView!.Workspace.Stashes.NoStashes.Text);
            window.ActiveView!.Workspace.Stashes.StashFilter.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Null(window.ActiveView!.Workspace.Stashes.StashFilter.Text);
            Assert.Single(window.ActiveView!.Workspace.Stashes.StashList.Items);
            reader.Stashes = [];
            await window.OpenAsync(new("Projects/Meadow"));
            Assert.True(window.ActiveView!.Workspace.LocalView.IsVisible);
            window.ActiveView!.Workspace.Nav.SelectedIndex = 3;
            Assert.Equal("No stashes in this repository.", window.ActiveView!.Workspace.Stashes.NoStashes.Text);
            Assert.False(window.ActiveView!.Workspace.Stashes.StashFilter.IsVisible);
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
            await window.OpenAsync(repository);
            Toggle(window);
            reader.DelayHistory = true;
            var loading = window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!, historyOnly: true);
            Assert.False(window.ActiveView!.Workspace.Refresh.IsEnabled);
            window.StatusBar.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loading;
            Assert.StartsWith("Canceled", window.StatusBar.Message.Text);
            Assert.Equal(200, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            reader.DelayHistory = false;
            reader.FailHistory = true;
            await window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!, historyOnly: true);
            Assert.StartsWith("Cannot read history", window.ActiveView!.Workspace.HistoryView.Problem.Text);
            Assert.Equal(200, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            reader.FailHistory = false;
            window.ActiveView!.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(203, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Problem.IsVisible);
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
            window.ThemeChoice = (ThemePreference)mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.OpenAsync(repository);
            Toggle(window);
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = "CHEN";
            Assert.Equal(200, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = "000000C7AA";
            Assert.Single(window.ActiveView!.Workspace.HistoryView.History.Items);
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = " selected folder ";
            Assert.Contains("Load more", window.ActiveView!.Workspace.HistoryView.NoHistoryMatches.Text);
            Assert.Empty(window.ActiveView!.Workspace.HistoryView.History.Items);
            Assert.True(window.ActiveView!.Workspace.HistoryView.NoHistoryMatches.IsEffectivelyVisible);
            Assert.Equal(1, reader.HistoryCalls);
            window.ActiveView!.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.ActiveView!.Workspace.HistoryView.History.Items);
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = "missing";
            Assert.DoesNotContain("Load more", window.ActiveView!.Workspace.HistoryView.NoHistoryMatches.Text);
            Assert.Contains("Clear filters", window.ActiveView!.Workspace.HistoryView.NoHistoryMatches.Text);
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = "SIDEBAR";
            Assert.Equal(2, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            Capture(window, $"{theme}-search");
            Assert.DoesNotContain(window.ActiveView!.Workspace.HistoryView.History.GetVisualDescendants().OfType<GraphCell>(),
                cell => cell.IsEffectivelyVisible);
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 1;
            Assert.Equal("Branch feature/sidebar", Assert.IsType<RefChip>(Assert.Single(window.ActiveView!.Workspace.HistoryView.Details.CommitLabels.Items)).Description);
            window.ActiveView!.Workspace.HistoryView.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            await window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!);
            Assert.Single(window.ActiveView!.Workspace.HistoryView.History.Items);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = "missing";
            Capture(window, $"{theme}-search-small");
            var point = window.ActiveView!.Workspace.HistoryView.ClearHistoryFilter.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(200, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            Assert.False(window.ActiveView!.Workspace.HistoryView.NoHistoryMatches.IsVisible);
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = "missing";
            Toggle(window);
            Assert.False(window.ActiveView!.Workspace.HistoryView.NoHistoryMatches.IsEffectivelyVisible);
            await window.OpenAsync(new("Projects/Meadow"));
            Toggle(window);
            Assert.Equal(200, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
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
            window.ThemeChoice = (ThemePreference)mode;
            var theme = window.ActualThemeVariant.Key;
            await window.OpenAsync(new("Projects/Orchard"));
            window.ActiveView!.Workspace.LocalView.PathFilter.Text = "src";
            Toggle(window);
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = "CHEN";
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 0;
            Assert.Equal(["All changes", "Added", "Modified", "Renamed"], window.ActiveView!.Workspace.HistoryView.Details.CommitActionFilter.Items.Cast<string>());
            window.ActiveView!.Workspace.HistoryView.Details.CommitPathFilter.Text = "ICONS/";
            window.ActiveView!.Workspace.HistoryView.Details.CommitActionFilter.SelectedItem = "Renamed";
            Assert.Single(window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.Items);
            window.ActiveView!.Workspace.HistoryView.Details.CommitPathFilter.Text = "IMAGES/";
            Assert.Single(window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.Items);
            Capture(window, $"{theme}-commit-filter");
            window.ActiveView!.Workspace.HistoryView.Details.CommitActionFilter.SelectedItem = "Modified";
            Assert.Empty(window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.Items);
            Assert.True(window.ActiveView!.Workspace.HistoryView.Details.NoCommitMatches.IsVisible);
            Assert.Contains("3 changed files", window.ActiveView!.Workspace.HistoryView.Details.Comparison.Text);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-commit-empty");
            var point = window.ActiveView!.Workspace.HistoryView.Details.ClearCommitFilters.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(3, window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.ItemCount);
            window.ActiveView!.Workspace.HistoryView.Details.CommitActionFilter.SelectedItem = "Added";
            window.ActiveView!.Workspace.HistoryView.Details.CommitPathFilter.Text = "readme";
            Assert.Single(window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.Items);
            window.ActiveView!.Workspace.HistoryView.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("CHEN", window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text);
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 1;
            Assert.Equal(3, window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.ItemCount);
            Assert.Equal("All changes", window.ActiveView!.Workspace.HistoryView.Details.CommitActionFilter.SelectedItem);
            Assert.Equal("src", window.ActiveView!.Workspace.LocalView.PathFilter.Text);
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
            window.ThemeChoice = (ThemePreference)mode;
            var theme = window.ActualThemeVariant.Key;
            var repository = new Repository("Projects/Orchard");
            await window.OpenAsync(repository);
            Toggle(window);
            window.ActiveView!.Workspace.HistoryView.HistoryKind.SelectedItem = "Merges";
            Assert.Single(window.ActiveView!.Workspace.HistoryView.History.Items);
            Assert.Equal(1, reader.HistoryCalls);
            Capture(window, $"{theme}-merges");
            Assert.DoesNotContain(window.ActiveView!.Workspace.HistoryView.History.GetVisualDescendants().OfType<GraphCell>(),
                cell => cell.IsEffectivelyVisible);
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 0;
            window.ActiveView!.Workspace.HistoryView.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.ActiveView!.Workspace.HistoryView.History.Items);
            window.ActiveView!.Workspace.HistoryView.HistoryKind.SelectedItem = "Non-merges";
            Assert.Equal(199, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = "sidebar";
            Assert.True(window.ActiveView!.Workspace.HistoryView.NoHistoryMatches.IsEffectivelyVisible);
            window.ActiveView!.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.ActiveView!.Workspace.HistoryView.History.Items);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-non-merges-small");
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = "";
            Assert.Equal(202, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            await window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!);
            Assert.Equal(199, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            window.ActiveView!.Workspace.HistoryView.ClearHistoryFilter.Command!.Execute(null);
            Assert.Equal(200, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
            Assert.Equal("All commits", window.ActiveView!.Workspace.HistoryView.HistoryKind.SelectedItem);
            window.ActiveView!.Workspace.HistoryView.HistoryKind.SelectedItem = "Merges";
            await window.OpenAsync(new("Projects/Meadow"));
            Toggle(window);
            Assert.Equal(200, window.ActiveView!.Workspace.HistoryView.History.ItemCount);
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
            window.ThemeChoice = (ThemePreference)mode;
            await window.OpenAsync(new("Projects/Orchard"));
            Toggle(window);
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 199;
            var start = Assert.IsType<Core.Commit>(window.ActiveView!.Workspace.HistoryView.Details.DataContext);
            window.ActiveView!.Workspace.HistoryView.CompareFrom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.ActiveView!.Workspace.HistoryView.ComparePrompt.IsEffectivelyVisible);
            window.ActiveView!.Workspace.HistoryView.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.ActiveView!.Workspace.HistoryView.HistoryFilter.Text = "Create Orchard";
            Assert.Single(window.ActiveView!.Workspace.HistoryView.History.Items);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            var theme = window.ActualThemeVariant.Key;
            Assert.Contains(start.ShortId, window.ActiveView!.Workspace.HistoryView.CompareHint.Text);
            Capture(window, $"{theme}-choose-target");
            reader.FailFiles = true;
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 0;
            Assert.True(window.ActiveView!.Workspace.HistoryView.ComparePrompt.IsEffectivelyVisible);
            reader.FailFiles = false;
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 0;
            Assert.Equal(start.Id, reader.BaseId);
            Assert.Contains("000000c7 → 000000ca", window.ActiveView!.Workspace.HistoryView.Details.Comparison.Text);
            window.UpdateLayout();
            Capture(window, $"{theme}-comparison");
            window.ActiveView!.Workspace.HistoryView.Details.CommitActionFilter.SelectedItem = "Renamed";
            Assert.Single(window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.Items);
            window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window);
            Assert.Equal(start.Id, reader.DiffBaseId);
            Assert.Equal("icons/leaf.svg → images/leaf.svg", window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffPath.Text);
            Capture(window, $"{theme}-diff-small");
            Assert.True(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffLines.Bounds.Height > 32);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.HunkNavigation.IsVisible);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.AddedCount.IsEffectivelyVisible);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.RemovedCount.IsEffectivelyVisible);
            window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.Items);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.IsVisible);
            window.ActiveView!.Workspace.HistoryView.CompareFrom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.ActiveView!.Workspace.HistoryView.CancelCompare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.ActiveView!.Workspace.HistoryView.ComparePrompt.IsVisible);
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 0;
            Assert.Null(reader.BaseId);
            Assert.Contains("Root commit", window.ActiveView!.Workspace.HistoryView.Details.Comparison.Text);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            reader.FailFiles = true;
            window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 0;
            Assert.Contains("Cannot read diff", window.ActiveView!.Workspace.HistoryView.Details.Problem.Text);
            Assert.True(window.ActiveView!.Workspace.HistoryView.Details.Problem.IsEffectivelyVisible);
            Capture(window, $"{theme}-commit-diff-error");
            Assert.Equal(-1, window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.SelectedIndex);
            reader.FailFiles = false;
            window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.Problem.IsVisible);
            Assert.Null(reader.DiffBaseId);
            var lines = window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffLines.Items.Cast<DiffRow>().Select(row => row.Line).ToArray();
            Assert.False(lines[1].Removed);
            Assert.False(lines[2].Added);
            Assert.Equal(41, lines[^2].OldNumber);
            Assert.Equal(42, lines[^1].NewNumber);
            Assert.True(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.HunkNavigation.IsEffectivelyVisible);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiscardButton.IsVisible);
            Assert.Equal("+3", window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.AddedCount.Text);
            Assert.Equal("−2", window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.RemovedCount.Text);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.PreviousHunk.IsEnabled);
            Assert.Equal("2 hunks", window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.HunkPosition.Text);
            window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.PreviousHunk.IsEnabled);
            window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(7, window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex);
            Assert.Equal("Hunk 2 of 2", window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.HunkPosition.Text);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.NextHunk.IsEnabled);
            Capture(window, $"{theme}-diff");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex = lines.Length - 1;
            window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.PreviousHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex);
            window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(7, window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex);
            Capture(window, $"{theme}-numbered-small");
            window.ActiveView!.Workspace.HistoryView.CompareFrom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffLines.ItemsSource);
            reader.Files = [];
            await window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!);
            Assert.False(window.ActiveView!.Workspace.HistoryView.ComparePrompt.IsVisible);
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
            window.ThemeChoice = (ThemePreference)mode;
            window.Width = window.MinWidth;
            await window.OpenAsync(new("Projects/Orchard"));
            Toggle(window);
            window.ActiveView!.Workspace.HistoryView.History.SelectedIndex = 0;
            window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window);
            window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Width = 1530;
            window.UpdateLayout();
            Capture(window, $"{window.ActualThemeVariant.Key}-wide");
            Assert.True(window.ActiveView!.Workspace.HistoryView.Details.CommitFilePanel.IsEffectivelyVisible);
            Assert.True(window.ActiveView!.Workspace.HistoryView.Details.CommitFilePanel.Bounds.Right <= window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.Bounds.Left);
            Assert.True(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.Bounds.Width >= 600);
            window.Width = 970;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitFilePanel.IsVisible);
            Assert.Equal(3, window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffLines.SelectedIndex);
            window.Width = 1580;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 1;
            await WaitForDiff(window, split: true);
            Assert.Contains("leaf.svg", window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffPath.Text);
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.HunkNavigation.IsVisible);
            window.ActiveView!.Workspace.HistoryView.Details.CommitPathFilter.Text = "src";
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.IsVisible);
            Assert.Single(window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.Items);
            window.ActiveView!.Workspace.HistoryView.Details.CommitPathFilter.Text = "";
            window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window, split: true);
            reader.FailFiles = true;
            window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.SelectedIndex = 1;
            Assert.False(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.IsVisible);
            Assert.Equal(-1, window.ActiveView!.Workspace.HistoryView.Details.CommitFiles.SelectedIndex);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task HistoryTableAlignsItsColumnsAndShowsChips(int mode)
    {
        var window = new MainWindow(new Reader { Files = [], Times = true });
        window.Show();
        try
        {
            window.ThemeChoice = (ThemePreference)mode;
            await window.OpenAsync(new("Projects/Orchard"));
            Toggle(window);
            var view = window.ActiveView!.Workspace.HistoryView;
            Capture(window, $"{window.ActualThemeVariant.Key}-history-top");
            foreach (var width in new[] { window.Width, window.MinWidth })
            {
                window.Width = width;
                window.UpdateLayout();
                var grids = view.Table.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("columns")).ToArray();
                Assert.True(grids.Length > 5);
                foreach (var grid in grids)
                    Assert.Equal(grids[0].ColumnDefinitions.Select(c => Math.Round(c.ActualWidth)),
                        grid.ColumnDefinitions.Select(c => Math.Round(c.ActualWidth)));
                Assert.Equal(grids[0].TranslatePoint(default, view)!.Value.X, grids[1].TranslatePoint(default, view)!.Value.X);
            }
            var first = Assert.IsType<HistoryRow>(view.History.Items[0]);
            Assert.Equal(["HEAD", "feat/small-windows", "+2"], first.Chips.Select(chip => chip.Name));
            Assert.Equal("Branch dev\nRemote origin/dev", first.Chips[2].Description.ReplaceLineEndings("\n"));
            Assert.Equal("5 min ago", first.Age);
            Assert.Contains("Branch feat/small-windows", first.Automation);
            // The message keeps some room beside the chips in the smallest window.
            var subject = view.History.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == first.Commit.Subject);
            Assert.True(subject.Bounds.Width >= 40, subject.Bounds.ToString());
            Capture(window, $"{window.ActualThemeVariant.Key}-history-top-small");

            // A short table ends after its rows, and Load more follows it.
            Assert.False(view.ClearHistoryFilter.IsVisible);
            view.HistoryFilter.Text = "layout #2";
            window.UpdateLayout();
            view.HistoryFilter.Text = "layout #200";
            window.UpdateLayout();
            Assert.InRange(view.Table.Bounds.Height, 48, 52);
            Assert.True(view.More.TranslatePoint(default, view)!.Value.Y < 300);
            Assert.Equal("1 of 200 loaded", view.HistoryCount.Text);

            // Escape clears the search and keeps the commit type.
            view.HistoryKind.SelectedItem = "Non-merges";
            view.HistoryFilter.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.True(string.IsNullOrEmpty(view.HistoryFilter.Text));
            Assert.Equal("Non-merges", view.HistoryKind.SelectedItem);
            Assert.True(view.ClearHistoryFilter.IsVisible);

            view.History.SelectedIndex = 0;
            window.UpdateLayout();
            Assert.Equal(["HEAD", "feat/small-windows", "dev", "origin/dev"], view.Details.CommitLabels.Items.Cast<RefChip>().Select(chip => chip.Name));
            Assert.Equal(["M", "R", "A"], view.Details.CommitFiles.Items.Cast<ChangeEntry>().Select(entry => entry.Badge));
            Capture(window, $"{window.ActualThemeVariant.Key}-details-refs");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ManyLanesLeaveRoomForTheMessage()
    {
        var window = new MainWindow(new Reader { Files = [], Lanes = 20 });
        window.Show();
        try
        {
            window.Width = window.MinWidth;
            await window.OpenAsync(new("Projects/Orchard"));
            Toggle(window);
            window.UpdateLayout();
            var view = window.ActiveView!.Workspace.HistoryView;
            var cell = view.History.GetVisualDescendants().OfType<GraphCell>().First();
            Assert.Equal(20, Assert.IsType<GraphRow>(cell.DataContext).Targets.Length);
            Assert.True(12 + 19 * cell.LaneSpacing + 5 <= cell.Bounds.Width, cell.Bounds.ToString());
            var columns = view.History.GetVisualDescendants().OfType<Grid>().First(g => g.Classes.Contains("columns")).ColumnDefinitions;
            Assert.True(columns[1].ActualWidth > 200, columns[1].ActualWidth.ToString());
            Capture(window, "history-lanes");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HistoryWithoutCommitsShowsNoTable()
    {
        var window = new MainWindow(new Reader { Files = [], NoCommits = true });
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            Toggle(window);
            var view = window.ActiveView!.Workspace.HistoryView;
            Assert.False(view.Table.IsVisible);
            Assert.False(view.More.IsVisible);
            Assert.False(view.HistorySearch.IsVisible);
            Assert.True(view.NoHistory.IsEffectivelyVisible);
            Assert.Equal("No commits yet.", view.NoHistory.Text);
            Capture(window, "history-empty");
        }
        finally
        {
            window.Close();
        }
    }

    private static T InRow<T>(MainWindow window, string name, Func<T, bool>? matches = null) where T : Control =>
        window.Home.List.GetVisualDescendants().OfType<T>()
            .First(c => c.IsEffectivelyVisible && c.DataContext is RepositoryItem item && item.Name == name && matches?.Invoke(c) != false);

    private static void Remove(MainWindow window, string name)
    {
        var more = InRow<Button>(window, name, b => b.Flyout != null);
        more.Flyout!.ShowAt(more);
        var item = Assert.Single(((MenuFlyout)more.Flyout!).Items.OfType<MenuItem>(), i => Equals(i.Header, "Remove from RepoLark"));
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        more.Flyout!.Hide();
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void HomeTableFindsSortsPinsAndOpensRepositories(int mode)
    {
        static string Folder(string name) => Path.Combine(Path.GetTempPath(), "RepoLark-tests", name);
        var now = DateTimeOffset.UtcNow;
        string[] names = ["Orchard", "Meadow", "Grove", "Harbor", "a-repository-with-a-very-long-name-that-has-to-be-shortened"];
        var store = new Store
        {
            State = new()
            {
                Repositories = [.. names.Select((name, i) => new SavedRepository(Folder(name), name == "Meadow", now.AddDays(-i)))],
                OpenTabs = [Folder("Orchard")]
            }
        };
        FileChange[] files = [new("a.txt", ".M"), new("b.txt", "??")];
        RepositoryStatus Status(int changes, int? ahead, int? behind, string? upstream = "origin/main", string branch = "main") =>
            new(branch, "", files[..changes], "00000000") { Upstream = upstream, Ahead = ahead, Behind = behind };
        var reader = new Reader
        {
            Files = [],
            Known = new()
            {
                ["Orchard"] = new(Status(2, 2, 3, branch: "feature/login-flow"), "github.com", now.AddMinutes(-12.5)),
                ["Meadow"] = new(Status(0, 0, 0), "gitlab.com", now.AddHours(-2.5)),
                ["Grove"] = new(Status(1, 0, 12, branch: "dev"), "dev.azure.com", now.AddDays(-400)),
                [names[4]] = new(Status(0, null, null, null, "feature/a-rather-long-branch-name"), null, null)
            }
        };
        var window = new MainWindow(reader, store, new SettingsStore { State = new() { Theme = (ThemePreference)mode } });
        window.Show();
        try
        {
            var home = window.Home;
            string[] Rows() => home.List.Items.Cast<RepositoryItem>().Select(r => r.Name).ToArray();
            var theme = window.ActualThemeVariant.Key;
            window.UpdateLayout();
            Assert.False(home.Empty.IsVisible);
            Assert.False(home.Clone.IsEnabled);
            // Pinned, then problems, what to pull, and the rest by name.
            Assert.Equal(["Meadow", "Harbor", "Orchard", "Grove", names[4]], Rows());
            home.Sort.SelectedItem = "Recently used";
            Assert.Equal(["Meadow", "Orchard", "Grove", "Harbor", names[4]], Rows());
            Capture(window, $"{theme}-home");

            // Header and rows line up, and short values fit without trimming in the smallest window.
            foreach (var width in new[] { 1440, window.MinWidth })
            {
                window.Width = width;
                window.UpdateLayout();
                window.CaptureRenderedFrame()?.Dispose();
                var grids = home.Table.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("columns")).ToArray();
                Assert.Equal(6, grids.Length);
                foreach (var grid in grids)
                {
                    Assert.Equal(grids[0].TranslatePoint(default, home)!.Value.X, grid.TranslatePoint(default, home)!.Value.X);
                    Assert.Equal(grids[0].ColumnDefinitions.Select(c => Math.Round(c.ActualWidth)),
                        grid.ColumnDefinitions.Select(c => Math.Round(c.ActualWidth)));
                }
                var texts = home.Table.GetVisualDescendants().OfType<TextBlock>().ToArray();
                foreach (var text in new[] { "Local changes", "Last commit", "Up to date", "No upstream", "Azure DevOps", "1 year ago", "12 min ago", "None", "2 files" })
                    Assert.False(texts.First(t => t.Text == text && t.IsEffectivelyVisible).TextLayout.TextLines[0].HasCollapsed, $"{text} at {width}");
                Capture(window, $"{theme}-home-{width}");
            }
            foreach (var (text, token) in new[] { ("2 files", "Modified"), ("None", "Muted"), ("Folder not found", "Deleted"), ("dev", "Text"), ("Diverged: 3 to pull, 2 to push", "Modified"), ("12 to pull", "Text") })
            {
                Assert.True(window.TryFindResource(token, window.ActualThemeVariant, out var brush));
                Assert.Same(brush, home.Table.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text && t.IsEffectivelyVisible).Foreground);
            }
            // The table ends after its last row.
            Assert.InRange(home.Table.Bounds.Height, 5 * 54 + 38, 5 * 54 + 42);
            Assert.True(InRow<TextBlock>(window, "Harbor", t => t.Text == "Folder not found").IsEffectivelyVisible);

            // Pinning saves, moves the row and keeps the focus on its button.
            var pin = InRow<ToggleButton>(window, "Grove", b => b.Classes.Contains("pin"));
            pin.Focus(NavigationMethod.Tab);
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Assert.Equal(["Meadow", "Grove", "Orchard", "Harbor", names[4]], Rows());
            Assert.True(store.State.Repositories.Single(r => r.Path == Folder("Grove")).Pinned);
            var moved = Assert.IsType<ToggleButton>(window.FocusManager!.GetFocusedElement());
            Assert.Equal(("Grove", true), (((RepositoryItem)moved.DataContext!).Name, moved.IsChecked));
            Capture(window, $"{theme}-home-pinned");
            moved.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(store.State.Repositories.Single(r => r.Path == Folder("Grove")).Pinned);

            home.Sort.SelectedItem = "Most changes";
            Assert.Equal(["Meadow", "Orchard", "Grove"], Rows()[..3]);
            home.Filters.SelectedIndex = 4;
            Assert.Equal(["Orchard", "Grove"], Rows());
            home.Search.Text = "azure";
            Assert.Equal(["Grove"], Rows());
            home.Search.Text = "missing";
            window.UpdateLayout();
            Assert.Equal("No repositories match \"missing\".", home.NoMatches.Text);
            Assert.True(home.NoMatches.IsEffectivelyVisible);
            Capture(window, $"{theme}-home-none");
            home.Search.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            home.Filters.SelectedIndex = 0;
            window.UpdateLayout();
            Assert.Equal(5, Rows().Length);
            Assert.Equal(5, window.Sidebar.List.ItemCount); // The sidebar keeps its own search.
            Assert.Equal("Pinned, 1", Spoken(home.Filters, 1));

            Assert.Equal("Go to tab", InRow<Button>(window, "Orchard", b => b.Classes.Contains("open")).Content);
            var open = InRow<Button>(window, "Grove", b => b.Classes.Contains("open"));
            Assert.Equal("Open in tab", open.Content);
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Grove", ((RepositoryTab)window.Shell.ActiveTab).Item.Name);
            Assert.Equal("Go to tab", window.Shell.State.Get(Folder("Grove")).OpenText);
            window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.W, null);
            Assert.False(window.Shell.State.Get(Folder("Grove")).IsOpen);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ANewHeadUpdatesTheLastCommit()
    {
        var reader = new Reader { Files = [] };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            Assert.Single(reader.Summaries);
            await window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!);
            Assert.Single(reader.Summaries); // Nothing was committed, so the last commit is still right.
            reader.Head = "11111111";
            await window.ActiveView!.Workspace.LoadAsync(window.ActiveView!.Workspace.Repository!);
            Assert.Equal(2, reader.Summaries.Count);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Toggle(MainWindow window) => window.ActiveView!.Workspace.Nav.SelectedIndex = window.ActiveView!.Workspace.Nav.SelectedIndex == 0 ? 1 : 0;

    [AvaloniaFact]
    public async Task TabsKeepTheirStateAndTrustedOnesReturnAtLaunch()
    {
        var store = new Store();
        var reader = new Reader { Files = [new("src/Sidebar.cs", ".M")] };
        var window = new MainWindow(reader, store);
        window.Show();
        try
        {
            window.ThemeChoice = (ThemePreference)1;
            Assert.True(window.Home.Empty.IsVisible);
            Capture(window, "tabs-home-empty");
            await window.OpenAsync(new("Projects/Orchard"));
            var orchard = window.ActiveView!;
            orchard.Workspace.Nav.SelectedIndex = 1;
            reader.Files = [];
            await window.OpenAsync(new("Projects/Meadow"));
            Assert.NotSame(orchard, window.ActiveView);
            Assert.False(orchard.IsVisible);
            Assert.Equal([true, false], store.State.Repositories.Select((_, i) => ((RepositoryTab)window.Shell.Tabs[i + 1]).Item.IsDirty));
            Capture(window, "tabs-open");

            // Dismissing the trust prompt closes its tab and saves nothing.
            window.OpenFolder("Projects/Grove");
            window.OpenFolder("Projects/Grove/");
            Assert.Equal(4, window.Shell.Tabs.Count);
            Assert.Equal("Not trusted", ((RepositoryTab)window.Shell.ActiveTab).Item.Subtitle);
            window.UpdateLayout();
            window.ActiveView!.Trust.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.Shell.Tabs.Count);
            Assert.Equal(2, store.State.Repositories.Count);

            var calls = reader.HistoryCalls;
            window.KeyPress(Key.Tab, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Tab, null);
            Assert.Same(orchard, window.ActiveView);
            Assert.Equal(1, orchard.Workspace.Nav.SelectedIndex);
            Assert.True(orchard.Workspace.HistoryView.IsEffectivelyVisible);
            Assert.Equal(calls, reader.HistoryCalls);
            window.KeyPress(Key.Tab, RawInputModifiers.Control, PhysicalKey.Tab, null);
            window.KeyPress(Key.Tab, RawInputModifiers.Control, PhysicalKey.Tab, null);
            Assert.True(window.Home.IsVisible);
            Assert.Null(window.ActiveView);
            Assert.Equal("Ready", window.StatusBar.Message.Text);
            Assert.False(window.StatusBar.Head.IsVisible);
            Assert.Equal("2 of 2 repositories open", window.StatusBar.OpenCount.Text);
            Capture(window, "tabs-home");
            window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.W, null);
            Assert.Equal(3, window.Shell.Tabs.Count); // The home tab stays.
            window.OpenFolder("Projects/Orchard");
            Assert.Same(orchard, window.ActiveView);
        }
        finally
        {
            window.Close();
        }

        var later = new Reader { Files = [] };
        var next = new MainWindow(later, store);
        next.Show();
        try
        {
            Assert.Equal(3, next.Shell.Tabs.Count);
            Assert.Equal(1, later.Calls); // Only the active tab is read.
            Assert.Equal(["Orchard", "Meadow"], later.Summaries.Order(StringComparer.Ordinal).Reverse());
            Assert.True(next.ActiveView!.Workspace.Body.IsEffectivelyVisible);
            Assert.Equal("Orchard", next.ActiveView.Workspace.Project.Text);
            next.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.W, null);
            Assert.True(next.Home.IsVisible);
            next.UpdateLayout();
            Remove(next, "Meadow");
            Assert.Single(next.Shell.Tabs);
            Assert.Equal("Orchard", Assert.Single(next.Shell.State.Repositories).Name);
            next.OpenFolder("Projects/Meadow");
            Assert.True(next.ActiveView!.Trust.IsVisible);
        }
        finally
        {
            next.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SidebarFindsAndOpensRepositories(int mode)
    {
        static string Folder(string name) => Path.Combine(Path.GetTempPath(), "RepoLark-tests", name);
        var store = new Store
        {
            State = new()
            {
                Repositories = [.. new[] { "Orchard", "Meadow", "a-repository-with-a-very-long-name-that-has-to-be-shortened" }
                    .Select(name => new SavedRepository(Folder(name), name == "Meadow", default))],
                OpenTabs = [Folder("Orchard")],
                ActiveTab = Folder("Orchard")
            }
        };
        var reader = new Reader { Files = [new("src/Sidebar.cs", ".M")] };
        var window = new MainWindow(reader, store, new SettingsStore { State = new() { Theme = (ThemePreference)mode } });
        window.Show();
        try
        {
            var theme = window.ActualThemeVariant.Key;
            var sidebar = window.Sidebar;
            var state = window.Shell.State;
            window.UpdateLayout();
            Button[] Rows() => sidebar.List.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Single(state.Repositories, r => r.GroupHeader == "RepoLark-tests"); // One heading for the folder.
            string[] Names() => Rows().Select(row => ((RepositoryItem)row.DataContext!).Name).ToArray();
            string Active() => ((RepositoryItem)Assert.Single(Rows(), row => row.Classes.Contains("active")).DataContext!).Name;
            Assert.Equal(264, sidebar.Bounds.Width);
            Assert.Equal(["Meadow", "a-repository-with-a-very-long-name-that-has-to-be-shortened", "Orchard"], Names());
            Assert.Equal("Orchard", Active());
            state.Get(Folder("Meadow")).Status = new("main", "", []) { Upstream = "origin/main", Ahead = 0, Behind = 3 };
            state.Get(Folder("Orchard")).Status = new("feature/sidebar", "", [new("a", ".M"), new("b", "M.")]) { Ahead = 2, Behind = 1 };
            window.UpdateLayout();
            Assert.All(Rows(), row => Assert.InRange(row.Bounds.Width, 1, 240));
            Capture(window, $"{theme}-sidebar");

            // Opens a tab once, then focuses it.
            Rows()[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.Shell.Tabs.Count);
            Assert.Equal("Meadow", window.ActiveView!.Workspace.Project.Text);
            Assert.Equal("Meadow", Active());
            Rows()[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Rows()[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.Shell.Tabs.Count);

            // The filters are one tab stop and so are the rows. The arrow keys move between rows without opening them.
            Assert.True(sidebar.Search.Focus());
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.True(sidebar.Collapse.IsFocused);
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.True(sidebar.Filters.IsKeyboardFocusWithin);
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.True(Rows()[0].IsFocused, window.FocusManager?.GetFocusedElement()?.ToString());
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.True(Rows()[1].IsFocused, window.FocusManager?.GetFocusedElement()?.ToString());
            Capture(window, $"{theme}-sidebar-focus");
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.False(sidebar.IsKeyboardFocusWithin);
            Assert.Equal("Meadow", Active());

            sidebar.Search.Focus();
            sidebar.Search.Text = "nothing like this";
            window.UpdateLayout();
            Assert.Empty(Rows());
            Assert.Equal("No repositories match \"nothing like this\".", sidebar.Empty.Text);
            Assert.True(sidebar.Empty.IsEffectivelyVisible);
            Capture(window, $"{theme}-sidebar-empty");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.UpdateLayout();
            Assert.Equal("", sidebar.Search.Text);
            Assert.Equal(3, Rows().Length);
            Assert.False(sidebar.Empty.IsVisible);
            sidebar.Filters.SelectedIndex = 1;
            window.UpdateLayout();
            Assert.Equal(["Meadow"], Names());

            // The search and filter stay while the home tab is open.
            window.Shell.ActiveTab = window.Shell.Home;
            Assert.True(window.Home.IsVisible);
            Assert.False(sidebar.IsEffectivelyVisible);
            Assert.All(state.Repositories, r => Assert.False(r.IsActive));
            window.OpenFolder(Folder("Orchard"));
            window.UpdateLayout();
            Assert.True(sidebar.IsEffectivelyVisible);
            Assert.Equal(["Meadow"], Names());
            sidebar.Filters.SelectedIndex = 0;

            // A folder that is not trusted yet is not listed.
            window.OpenFolder(Folder("Grove"));
            window.UpdateLayout();
            Assert.Equal(3, Rows().Length);
            Assert.All(Rows(), row => Assert.DoesNotContain("active", row.Classes));
            await window.ActiveView!.TrustAsync();
            window.UpdateLayout();
            Assert.Equal("Grove", Active());
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-sidebar-small");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FailedOpenStaysInItsTabAndCanBeRetried()
    {
        var reader = new Reader { FailStatus = true, Files = [] };
        var store = new Store();
        var window = new MainWindow(reader, store);
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            Assert.False(workspace.Body.IsVisible);
            Assert.StartsWith("Cannot read status", workspace.PendingProblem.Text);
            Assert.True(workspace.PendingProblem.IsEffectivelyVisible);
            Assert.True(workspace.Retry.IsEffectivelyVisible);
            Assert.Equal("", ((RepositoryTab)window.Shell.ActiveTab).Item.Subtitle);
            Assert.Empty(store.State.Repositories);
            Capture(window, "tabs-failed");
            reader.FailStatus = false;
            workspace.Retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(workspace.Body.IsEffectivelyVisible);
            Assert.False(workspace.PendingProblem.IsVisible);
            Assert.Single(store.State.Repositories);
            // A later failure shows under the header, and the next good read takes it away.
            reader.FailStatus = true;
            reader.Detail = "fatal: bad config line 1 in file .git/config";
            await workspace.LoadAsync(workspace.Repository!);
            Assert.True(workspace.Problem.IsEffectivelyVisible);
            Assert.StartsWith("Cannot read status", workspace.Problem.Text);
            Assert.Equal(reader.Detail, workspace.Problem.Detail);
            Capture(window, "tabs-git-message");
            reader.FailStatus = false;
            await workspace.LoadAsync(workspace.Repository!);
            Assert.False(workspace.Problem.IsVisible);
            Assert.Null(workspace.Problem.Detail);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ManyTabsScrollAndTheActiveOneStaysInView()
    {
        var window = new MainWindow(new Reader { Files = [] });
        window.Show();
        try
        {
            for (var i = 0; i < 9; i++) window.OpenFolder($"Projects/Repo{i}");
            window.UpdateLayout();
            var strip = window.TabStrip;
            Assert.True(strip.Scroller.Extent.Width > strip.Scroller.Viewport.Width);
            Rect Active() => new(strip.Strip.ContainerFromItem(window.Shell.ActiveTab)!.TranslatePoint(default, strip.Scroller)!.Value, new Size(210, 44));
            Assert.InRange(Active().Right, 0, strip.Scroller.Bounds.Width + 1);
            Capture(window, "tabs-many");
            window.OpenFolder("Projects/Repo0");
            window.UpdateLayout();
            Assert.InRange(Active().Left, -1, strip.Scroller.Bounds.Width - 210);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void TitleBarFollowsEachPlatform(int platform)
    {
        var style = (ChromeStyle)platform;
        var mac = style == ChromeStyle.MacOS;
        var window = new MainWindow(new Reader()) { Width = 960 };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        try
        {
            window.ApplyChrome(style);
            window.ThemeChoice = ThemePreference.Dark;
            window.UpdateLayout();
            var bar = window.TitleBar;
            Assert.Equal(!mac, bar.Menu.IsVisible);
            Assert.Equal(!mac, bar.Captions.IsVisible);
            Assert.Equal(mac, bar.TrafficLights.IsVisible);
            Assert.Equal(mac ? "⌘K" : "Ctrl K", bar.Shortcut.Text);
            Assert.Equal(mac ? WindowDecorations.Full : WindowDecorations.BorderOnly, window.WindowDecorations);
            Assert.Equal(41, bar.Bounds.Height);
            double Right(Control control) => control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X;
            Assert.True(bar.Jump.Bounds.Width >= 300, bar.Jump.Bounds.ToString());
            double Left(Control control) => control.TranslatePoint(default, window)!.Value.X;
            // Windows keeps Close in the corner. The others leave the design's margin.
            Assert.Equal(style == ChromeStyle.Windows ? 960 : 942, Right(mac ? bar.SettingsButton : bar.CloseWindow));
            // What a platform hides leaves no gap before what follows it.
            if (mac) Assert.Equal(84, Left(bar.Brand));
            else
            {
                Assert.Equal(14, Left(bar.Menu));
                Assert.Equal(58, Left(bar.Brand));
            }
            Capture(window, $"chrome-{style}");
            if (mac)
            {
                Assert.NotNull(NativeMenu.GetMenu(window));
                window.WindowState = WindowState.FullScreen;
                Assert.False(bar.TrafficLights.IsVisible);
                window.UpdateLayout();
                Assert.Equal(14, Left(bar.Brand));
                return;
            }
            // The glyphs take the button's text color, so each state can recolor them.
            Assert.All(new[] { bar.Minimize, bar.Maximize, bar.CloseWindow }, button => Assert.Equal(
                window.FindResource(window.ActualThemeVariant, "Muted"), button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single().Stroke));
            // Each glyph really shows up: some pixel in its button differs from the bar around it.
            using (var frame = window.CaptureRenderedFrame()!)
            {
                Assert.All(new[] { bar.Minimize, bar.Maximize, bar.CloseWindow }, button =>
                {
                    var corner = button.TranslatePoint(default, window)!.Value;
                    var blank = PixelAt(frame, corner + new Point(1, 1));
                    Assert.Contains(Enumerable.Range(0, (int)(button.Bounds.Width * button.Bounds.Height)), i =>
                        PixelAt(frame, corner + new Point(i % (int)button.Bounds.Width, i / (int)button.Bounds.Width)) != blank &&
                        Math.Abs(i % (int)button.Bounds.Width - button.Bounds.Width / 2) < 7 &&
                        Math.Abs(i / (int)button.Bounds.Width - button.Bounds.Height / 2) < 7);
                });
            }
            if (style == ChromeStyle.Windows)
            {
                window.MouseMove(bar.CloseWindow.TranslatePoint(new Point(6, 6), window)!.Value);
                Assert.Equal(window.FindResource(window.ActualThemeVariant, "CloseHover"),
                    bar.CloseWindow.GetVisualDescendants().OfType<ContentPresenter>().First().Background);
                Assert.Equal(window.FindResource(window.ActualThemeVariant, "OnAccent"),
                    bar.CloseWindow.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single().Stroke);
            }
            // Close reaches the corner on Windows, so a throw of the pointer hits it when maximized.
            if (style == ChromeStyle.Windows) Assert.Equal(960, Right(bar.CloseWindow));
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(bar.Maximize);
            Assert.Equal(WindowState.Maximized, window.WindowState);
            Assert.Equal("Restore", AutomationProperties.GetName(bar.Maximize));
            Click(bar.Maximize);
            Assert.Equal(WindowState.Normal, window.WindowState);
            Click(bar.Minimize);
            Assert.Equal(WindowState.Minimized, window.WindowState);
            Click(bar.CloseWindow);
            Assert.True(closed);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AppMenuFollowsTheWindow()
    {
        var reader = new Reader { Files = [] };
        var window = new MainWindow(reader);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        try
        {
            var bar = window.TitleBar;
            void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(bar.AddRepository.IsEnabled);
            Assert.False(bar.CloseTabItem.IsEnabled);
            Assert.True(bar.SystemTheme.IsChecked);
            Click(bar.DarkTheme);
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            Assert.True(bar.DarkTheme.IsChecked);
            Assert.False(bar.SystemTheme.IsChecked);

            await window.OpenAsync(new Repository("Projects/Orchard"));
            Assert.True(bar.CloseTabItem.IsEnabled);
            var calls = reader.Calls;
            Click(bar.RefreshItem);
            Assert.Equal(calls + 1, reader.Calls);
            Click(bar.CloseTabItem);
            Assert.Same(window.Shell.Home, window.Shell.ActiveTab);
            Assert.False(bar.CloseTabItem.IsEnabled);
            Click(bar.Quit);
            Assert.True(closed);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task QuickJumpFindsRepositoriesBranchesAndCommits(int mode)
    {
        var window = new MainWindow(new Reader { Files = [] });
        window.Show();
        try
        {
            window.ThemeChoice = (ThemePreference)mode;
            var theme = window.ActualThemeVariant.Key;
            await window.OpenAsync(new Repository("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            workspace.Nav.SelectedIndex = 1; // Loads the first page of history.
            var history = Assert.IsType<HistoryViewModel>(workspace.HistoryView.Browser.DataContext);
            history.Query = "keyboard"; // A jump has to get past a filter.
            workspace.Nav.SelectedIndex = 0;

            var bar = window.TitleBar;
            QuickJumpViewModel Open()
            {
                window.KeyPress(Key.K, RawInputModifiers.Control, PhysicalKey.K, null);
                window.UpdateLayout();
                Assert.True(bar.JumpFlyout.IsOpen);
                return Assert.IsType<QuickJumpViewModel>(bar.JumpView.DataContext);
            }
            void Press(Key key, PhysicalKey physical) => window.KeyPress(key, RawInputModifiers.None, physical, null);

            var jump = Open();
            Assert.Equal("Orchard", Assert.Single(jump.Results).Title);
            window.KeyTextInput("small");
            Assert.Equal(["feat/small-windows", "origin/feat/small-windows"], jump.Results.Select(r => r.Title));
            window.UpdateLayout();
            Capture(window, $"{theme}-jump");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal("Remote", jump.Selected!.Kind);
            Press(Key.Enter, PhysicalKey.Enter);
            Assert.False(bar.JumpFlyout.IsOpen);
            Assert.True(workspace.Branches.IsVisible);
            Assert.Equal("origin/feat/small-windows", Assert.IsType<RefsViewModel>(workspace.Branches.DataContext).Query);

            jump = Open();
            window.KeyTextInput("Merge branch");
            Assert.Equal("Commit", Assert.Single(jump.Results).Kind);
            Press(Key.Enter, PhysicalKey.Enter);
            window.UpdateLayout();
            Assert.True(workspace.HistoryView.Details.IsVisible);
            Assert.Equal("Merge branch 'feature/sidebar'", Assert.IsType<Commit>(workspace.HistoryView.Details.DataContext).Subject);

            jump = Open();
            window.KeyTextInput("zzz");
            Assert.Empty(jump.Results);
            Assert.Equal("Nothing matches \"zzz\".", jump.EmptyText);
            Press(Key.Escape, PhysicalKey.Escape);
            Assert.False(bar.JumpFlyout.IsOpen);

            // From the home tab, a repository opens in its tab again.
            window.Shell.ActiveTab = window.Shell.Home;
            jump = Open();
            window.KeyTextInput("orch");
            Assert.Equal("Repository", Assert.Single(jump.Results).Kind);
            Press(Key.Enter, PhysicalKey.Enter);
            Assert.Same(workspace, window.ActiveView!.Workspace);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task WaitForWorkingDiff(MainWindow window)
    {
        for (var i = 0; i < 100 && window.StatusBar.Cancel.IsVisible; i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        Assert.True(window.ActiveView!.Workspace.LocalView.WorkingDiff.IsEffectivelyVisible, window.StatusBar.Message.Text);
        Assert.True(window.ActiveView!.Workspace.LocalView.WorkingDiff.HasContent);
    }

    private static async Task WaitForDiff(MainWindow window, bool split = false)
    {
        for (var i = 0; i < 100 && window.StatusBar.Cancel.IsVisible; i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        Assert.True(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.IsEffectivelyVisible, window.StatusBar.Message.Text);
        Assert.Equal(split, window.ActiveView!.Workspace.HistoryView.Details.CommitFilePanel.IsVisible);
        Assert.NotEmpty(window.ActiveView!.Workspace.HistoryView.Details.CommitDiff.DiffLines.Items);
    }

    private static Color PixelAt(WriteableBitmap bitmap, Point point)
    {
        using var buffer = bitmap.Lock();
        var pixel = new byte[4];
        Marshal.Copy(buffer.Address + (int)point.Y * buffer.RowBytes + (int)point.X * 4, pixel, 0, 4);
        return buffer.Format == Avalonia.Platform.PixelFormat.Rgba8888
            ? Color.FromRgb(pixel[0], pixel[1], pixel[2]) : Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    // What a screen reader says for a row.
    private static string Spoken(ItemsControl list, int index) =>
        ControlAutomationPeer.CreatePeerForElement(list.ContainerFromIndex(index)!).GetName();

    internal static async Task WaitFor(Func<bool> done)
    {
        // Time for real Git on a slow build machine. A condition that holds is not waited for.
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && waited.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    internal static void Capture(Window window, string name)
    {
        using var bitmap = window.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        if (Environment.GetEnvironmentVariable("REPOLARK_SCREENSHOTS") is { } folder)
            bitmap.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InconsistentBranchBlocksCommitUntilRefresh(bool missing)
    {
        var reader = new Reader { Files = [new("file.txt", "M.")], Current = "main" };
        var window = new MainWindow(reader) { RemoteSync = new RemoteWorkTests.Sync() };
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var view = workspace.LocalView;
            view.CommitSubject.Text = "Keep this draft";
            view.CommitDescription.Text = "Details";
            Assert.True(view.CommitPushButton.IsEnabled);
            reader.MissingCurrent = missing;
            reader.RefOverride = "feat/small-windows";
            await workspace.LoadAsync(workspace.Repository!);
            Assert.Contains("Refresh", workspace.Problem.Text);
            Assert.False(view.CommitButton.IsEnabled);
            Assert.False(view.CommitPushButton.IsEnabled);
            view.CommitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.CommitDescription.Focus();
            var command = Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta
                ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.Enter, command, PhysicalKey.Enter, null);
            await WaitFor(() => !workspace.IsBusy);
            Assert.Empty(reader.Writes);

            reader.MissingCurrent = false;
            reader.RefOverride = null;
            await workspace.LoadAsync(workspace.Repository!);
            Assert.True(view.CommitButton.IsEnabled);
            Assert.Equal("Keep this draft", view.CommitSubject.Text);
            Assert.Equal("Details", view.CommitDescription.Text);
            Assert.Equal("main", workspace.Branch.Text);
            Assert.Equal("Commit 1 file to main", AutomationProperties.GetName(view.CommitButton));

            // A branch switch after review can leave HEAD and every staged byte unchanged.
            reader.Current = "topic";
            view.CommitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => !workspace.IsBusy);
            Assert.Empty(reader.Writes);
            Assert.Equal("Keep this draft", view.CommitSubject.Text);
            Assert.Equal("Commit 1 file to topic", view.Model.CommitText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("Detached at 12345678", "1234567890", "detached HEAD")]
    [InlineData("main · No commits", null, "main")]
    public async Task MissingRefIsValidForDetachedAndInitialCommits(string label, string? head, string target)
    {
        var reader = new Reader { Files = [new("file.txt", "A.")], Branch = new(label, "", [], head), MissingCurrent = true };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            var view = workspace.LocalView;
            view.CommitSubject.Text = "Add file";
            Assert.Equal(label, workspace.Branch.Text);
            Assert.True(view.CommitButton.IsEnabled);
            Assert.Equal($"Commit 1 file to {target}", view.Model.CommitText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpeningWithInconsistentRefsWaitsForRetry()
    {
        var reader = new Reader { Files = [new("file.txt", "M.")], Current = "main", RefOverride = "topic" };
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            Assert.Null(workspace.Repository);
            Assert.True(workspace.Retry.IsVisible);
            Assert.Contains("Refresh", workspace.PendingProblem.Text);
            reader.RefOverride = null;
            workspace.Retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => !workspace.IsBusy);
            Assert.Equal("main", workspace.Branch.Text);
            Assert.False(workspace.Retry.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    internal sealed class Reader : IRepositoryReader, IRepositoryWriter, IRemoteReader, IBranchComparer, IPushPlanner
    {
        public IReadOnlyList<GitRemote> Remotes { get; set; } = [];
        public Task<IReadOnlyList<GitRemote>> RemotesAsync(Repository trustedRoot, CancellationToken token) => Task.FromResult(Remotes);

        // Writes change Files the way Git would, so the next status read shows them.
        public List<string> Writes { get; } = [];
        public Exception? WriteError { get; set; }
        // Holds a write open until the test cancels it.
        public bool DelayWrite { get; set; }
        public bool CancelAfterCommit { get; set; }

        private async Task WriteAsync(string name, CancellationToken token)
        {
            Writes.Add(name);
            if (DelayWrite) await Task.Delay(Timeout.Infinite, token);
            if (WriteError != null) throw WriteError;
        }

        public async Task StageAsync(Repository trustedRoot, IReadOnlyList<FileChange> files, CancellationToken token)
        {
            await WriteAsync($"stage {string.Join(' ', files.Select(f => f.Path))}", token);
            Files = Files!.Select(f => files.Any(s => s.Path == f.Path)
                ? f with { Code = f.Untracked ? "A." : $"{(f.Staged ? f.Code[0] : f.Code[1])}." } : f).ToArray();
        }

        public async Task UnstageAsync(Repository trustedRoot, IReadOnlyList<FileChange> files, CancellationToken token)
        {
            await WriteAsync($"unstage {string.Join(' ', files.Select(f => f.Path))}", token);
            Files = Files!.Select(f => files.Any(s => s.Path == f.Path)
                ? f with { Code = f.Code[0] == 'A' ? "??" : $".{(f.Unstaged ? f.Code[1] : f.Code[0])}" } : f).ToArray();
        }

        public DiffHunk? Hunk { get; private set; }

        public async Task StageHunkAsync(Repository trustedRoot, FileChange file, DiffHunk hunk, CancellationToken token)
        {
            Hunk = hunk;
            await WriteAsync($"stage hunk {file.Path}", token);
        }

        public async Task UnstageHunkAsync(Repository trustedRoot, FileChange file, DiffHunk hunk, CancellationToken token)
        {
            Hunk = hunk;
            await WriteAsync($"unstage hunk {file.Path}", token);
        }

        public Exception? CopyError { get; set; }
        public DiffShown? Shown { get; private set; }
        public IReadOnlyList<string> Beside { get; set; } = [];
        // What was listed before each discard, for Restore to bring back.
        private readonly Stack<FileChange[]> _discarded = new();

        public Task<DiscardRecord> CopyAsync(Repository trustedRoot, FileChange file, CancellationToken token) =>
            CopyError != null ? Task.FromException<DiscardRecord>(CopyError)
                : Task.FromResult(new DiscardRecord(file, [new(file.Path) { Content = [1] }]));

        public async Task<DiscardRecord> DiscardFileAsync(Repository trustedRoot, DiscardRecord copy, DiffShown? shown,
            CancellationToken token)
        {
            Shown = shown;
            await WriteAsync($"discard {copy.File.Path}", token);
            _discarded.Push([.. Files!]);
            Files = Files!.Where(f => f.Path != copy.File.Path).ToArray();
            return copy;
        }

        public async Task<DiscardRecord> DiscardUnstagedAsync(Repository trustedRoot, DiscardRecord copy, DiffShown? shown,
            CancellationToken token)
        {
            Shown = shown;
            await WriteAsync($"discard unstaged {copy.File.Path}", token);
            _discarded.Push([.. Files!]);
            Files = Files!.Select(f => f.Path == copy.File.Path ? f with { Code = $"{f.Code[0]}." } : f).ToArray();
            return copy;
        }

        public async Task<DiscardRecord> DiscardHunkAsync(Repository trustedRoot, DiscardRecord copy, DiffHunk hunk,
            bool staged, CancellationToken token)
        {
            Hunk = hunk;
            await WriteAsync($"discard {(staged ? "staged " : "")}hunk {copy.File.Path}", token);
            _discarded.Push([.. Files!]);
            return copy;
        }

        public async Task<IReadOnlyList<string>> RestoreAsync(Repository trustedRoot, DiscardRecord record, CancellationToken token)
        {
            await WriteAsync($"restore {record.File.Path}", token);
            Files = _discarded.Pop();
            return Beside;
        }

        // What the next commit says can be taken back.
        public bool NoUndo { get; set; }
        public Exception? UndoError { get; set; }
        private FileChange[]? _committed;

        public async Task UndoCommitAsync(Repository trustedRoot, CommitUndo undo, CancellationToken token)
        {
            await WriteAsync($"undo {undo.Commit}", token);
            if (UndoError != null) throw UndoError;
            Files = _committed;
            Head = undo.Parent!;
        }

        public Exception? PickError { get; set; }
        public Exception? SwitchError { get; set; }
        // Set to list branches with comparisons. Otherwise the names from RefsAsync are listed alone.
        public BranchReport? Report { get; set; }

        // What is stopped part way, and what was asked of it.
        public ConflictState? Conflicts { get; set; }
        public List<string> Resolutions { get; } = [];
        public Exception? ResolveError { get; set; }
        // Set to say where the branch stands against its upstream.
        public RepositoryStatus? Branch { get; set; }
        // Whether commits move that branch.
        public bool BranchMoves { get; set; }

        public Task<ConflictState?> ConflictsAsync(Repository trustedRoot, CancellationToken token) => Task.FromResult(Conflicts);

        private void Settle(string path, bool resolved) => Conflicts = Conflicts! with
        {
            Files = Conflicts.Files.Select(file => file.Path == path ? file with { Resolved = resolved } : file).ToArray()
        };

        public Task ResolveAsync(Repository trustedRoot, string path, ConflictSide side, bool replaceEdits, CancellationToken token)
        {
            if (ResolveError != null && !replaceEdits) return Task.FromException(ResolveError);
            Resolutions.Add($"{side} {path}{(replaceEdits ? " replacing" : "")}");
            Settle(path, true);
            return Task.CompletedTask;
        }

        public Task MarkResolvedAsync(Repository trustedRoot, string path, CancellationToken token, bool withMarkers = false)
        {
            Resolutions.Add($"Mark {path}{(withMarkers ? " with markers" : "")}");
            Settle(path, true);
            return Task.CompletedTask;
        }

        public Task ReopenAsync(Repository trustedRoot, string path, CancellationToken token)
        {
            Resolutions.Add($"Reopen {path}");
            Settle(path, false);
            return Task.CompletedTask;
        }

        public Task<bool> FinishAsync(Repository trustedRoot, CancellationToken token)
        {
            Resolutions.Add("Finish");
            (Conflicts, Files) = (null, []);
            return Task.FromResult(true);
        }

        public Task AbortAsync(Repository trustedRoot, CancellationToken token)
        {
            Resolutions.Add("Abort");
            (Conflicts, Files) = (null, []);
            return Task.CompletedTask;
        }

        public Task<BranchReport> BranchesAsync(Repository trustedRoot, CancellationToken token) =>
            Task.FromResult(Report ?? new(null, null, new[] { "feat/severity-colour", "feat/small-windows",
                "fix/grid-input-hardening", "main" }.Select(name => new LocalBranch(name, "0")).ToArray()));

        public async Task<BranchSwitch> SwitchBranchAsync(Repository trustedRoot, string branch, CancellationToken token,
            string? tip = null)
        {
            await WriteAsync($"switch {branch}", token);
            if (SwitchError != null) throw SwitchError;
            return new(branch, "feat/small-windows", false);
        }

        public async Task UndoSwitchAsync(Repository trustedRoot, BranchSwitch switched, CancellationToken token) =>
            await WriteAsync($"switch back {switched.From}", token);

        public async Task<NewBranch> CreateBranchAsync(Repository trustedRoot, string name, CancellationToken token)
        {
            await WriteAsync($"create {name}", token);
            if (SwitchError != null) throw SwitchError;
            return new(new(name, "main", false), "1111");
        }

        public async Task UndoCreateBranchAsync(Repository trustedRoot, NewBranch created, CancellationToken token) =>
            await WriteAsync($"create undone {created.Switched.To}", token);

        // What the next branch says went wrong after it was made.
        public string? CreateNote { get; set; }

        public async Task<CreatedBranch> CreateBranchAtAsync(Repository trustedRoot, BranchRequest request, CancellationToken token)
        {
            await WriteAsync($"create {request.Name} at {request.Start.Commit[..8]} from {request.Start.Name}"
                + (request.Switch ? " switching" : "") + (request.Follow ? " following" : ""), token);
            if (SwitchError != null) throw SwitchError;
            return new(request.Name, request.Start.Commit, request.Switch ? new(request.Name, "main", false) : null)
            {
                Follows = request.Follow && CreateNote == null, Problem = CreateNote
            };
        }

        public async Task UndoCreateBranchAtAsync(Repository trustedRoot, CreatedBranch created, CancellationToken token) =>
            await WriteAsync($"create undone {created.Name}", token);

        public async Task<NewBranch> CherryPickToNewBranchAsync(Repository trustedRoot, IReadOnlyList<string> commits,
            string name, string start, CancellationToken token)
        {
            await WriteAsync($"pick {string.Join(' ', commits.Select(id => id[..8]))} onto {name} from {start[..8]}", token);
            if (SwitchError != null) throw SwitchError;
            return new(new(name, "main", false), "1111");
        }

        public async Task<IReadOnlyList<DeletedBranch>> DeleteMergedAsync(Repository trustedRoot, string baseRef,
            IReadOnlyList<LocalBranch> branches, CancellationToken token)
        {
            await WriteAsync($"delete {string.Join(' ', branches.Select(b => b.Name))} on {baseRef}", token);
            Report = Report! with { Branches = Report.Branches.Except(branches).ToArray() };
            return branches.Select(b => new DeletedBranch(b.Name, b.Tip, [])).ToArray();
        }

        public async Task<IReadOnlyList<string>> RestoreBranchesAsync(Repository trustedRoot,
            IReadOnlyList<DeletedBranch> branches, CancellationToken token)
        {
            await WriteAsync($"restore branches {string.Join(' ', branches.Select(b => b.Name))}", token);
            return [];
        }

        public async Task<CherryPick> CherryPickAsync(Repository trustedRoot, Commit commit, string branch, CancellationToken token,
            int? mainline = null)
        {
            await WriteAsync($"cherry-pick {commit.ShortId} {branch}{(mainline == null ? "" : $" parent {mainline}")}", token);
            if (PickError != null) throw PickError;
            var before = Head;
            Head = "22222222";
            return new(new("refs/heads/" + branch, before, Head), "feat/small-windows");
        }

        public async Task UndoCherryPickAsync(Repository trustedRoot, CherryPick picked, CancellationToken token)
        {
            await WriteAsync($"undo cherry-pick {picked.Made.Commit}", token);
            Head = picked.Made.Parent!;
        }

        public async Task RevertAsync(Repository trustedRoot, Commit commit, CancellationToken token, int? mainline = null)
        {
            await WriteAsync($"revert {commit.ShortId}{(mainline == null ? "" : $" parent {mainline}")}", token);
            if (PickError != null) throw PickError;
            Files = [new("reverted.txt", "D.")];
        }

        public async Task<CommitUndo?> CommitAsync(Repository trustedRoot, string message, CancellationToken token)
        {
            await WriteAsync($"commit {message}", token);
            _committed = [.. Files!];
            var before = Head;
            Files = Files!.Where(f => f.Unstaged || f.Untracked).Select(f => f with { Code = f.Untracked ? "??" : $".{f.Code[1]}" }).ToArray();
            Head = "11111111";
            if (CancelAfterCommit) throw new OperationCanceledException();
            return NoUndo ? null : new("refs/heads/main", before, Head);
        }

        public bool FailFiles { get; set; }
        public bool FailStatus { get; set; }
        // What Git said, for a failed status read.
        public string? Detail { get; set; }

        public string? BaseId { get; private set; }
        public string? DiffBaseId { get; private set; }

        public Task<string> CommitDiffAsync(Repository trustedRoot, Commit commit, FileChange file,
            CancellationToken token, string? baseId = null, bool ignoreSpacing = false)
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

        public Task<RepositorySummary> SummaryAsync(Repository trustedRoot, CancellationToken token)
        {
            Summaries.Add(trustedRoot.Name);
            if (Known != null)
                return Known.TryGetValue(trustedRoot.Name, out var known) ? Task.FromResult(known) : throw new DirectoryNotFoundException();
            return Task.FromResult(new RepositorySummary(new("main", "No upstream", Files ?? [], Head), null, null));
        }

        public List<string> Summaries { get; } = [];
        // Summaries by repository name. Any other repository is reported as missing.
        public Dictionary<string, RepositorySummary>? Known { get; set; }
        public string Head { get; set; } = "00000000";

        public bool WorkingStaged { get; private set; }
        public int WorkingCalls { get; private set; }
        public string? Patch { get; set; }
        public bool TooLarge { get; set; }

        public Task<string> WorkingDiffAsync(Repository trustedRoot, FileChange file, bool staged, CancellationToken token,
            bool ignoreSpacing = false)
        {
            WorkingCalls++;
            WorkingStaged = staged;
            if (FailFiles) throw new IOException();
            if (TooLarge) throw new InvalidDataException();
            return Task.FromResult(Patch ?? $"diff --git a/{file.Path} b/{file.Path}\n--- a/{file.Path}\n+++ b/{file.Path}\n@@ -1 +1,3 @@\n-using Tree;\n+using Orchard;\n+using Orchard.Trees;\n using System;\n");
        }

        public string Current { get; set; } = "feat/small-windows";
        public string? RefOverride { get; set; }
        public bool MissingCurrent { get; set; }
        // Remote branches by repository name, where a test needs them to differ.
        public Dictionary<string, string[]>? RemoteNames { get; set; }

        public Task<RepositoryRefs> RefsAsync(Repository trustedRoot, CancellationToken token) =>
            Task.FromResult(new RepositoryRefs(
                ["feat/severity-colour", "feat/small-windows", "fix/grid-input-hardening", "main"],
                MissingCurrent || NoCommits ? null : RefOverride ?? Branch?.Branch ?? (Files == null ? "feature/sidebar" : Current),
                (RemoteNames?.GetValueOrDefault(trustedRoot.Name)
                    ?? ["feat/severity-colour", "feat/small-windows", "fix/grid-input-hardening", "main"])
                    .Select(name => new RemoteBranch("origin", name)).ToArray(), Tags, Stashes, ["libs/core"])
                { Commits = RefCommits });

        public IReadOnlyList<string> Tags { get; set; } = ["v1.2.4", "v1.0.0"];
        // Where refs point, by full name. None can be branched from until a test says.
        public Dictionary<string, string> RefCommits { get; set; } = [];

        public IReadOnlyList<string> Stashes { get; set; } = ["stash@{0}: WIP on main"];
        public bool DelayHistory { get; set; }
        public bool FailHistory { get; set; }
        public int HistoryCalls { get; private set; }
        // Dates the commits back from now, and puts HEAD and three labels on the first one.
        public bool Times { get; set; }
        public bool NoCommits { get; set; }
        // How many parents the first commit has.
        public int Lanes { get; set; } = 1;

        public IReadOnlyList<Commit> Incoming { get; set; } = [];

        public Task<IReadOnlyList<Commit>> IncomingAsync(Repository trustedRoot, string head, string upstream,
            CancellationToken token) => Task.FromResult(Incoming);

        // What comparing two branches finds. Without one, their side has the incoming commits.
        public Func<string, string, CancellationToken, Task<BranchComparison>>? Compare { get; set; }

        public Task<BranchComparison> CompareAsync(Repository trustedRoot, string ours, string theirs, CancellationToken token) =>
            Compare?.Invoke(ours, theirs, token)
            ?? Task.FromResult(new BranchComparison(ours, theirs) { Behind = Incoming.Count, OnlyTheirs = Incoming });

        // What a push would send. Without one, the branch and counts of the status, to its upstream or to origin.
        public Func<string?, string?, PushPlan>? Plan { get; set; }

        public async Task<PushPlan> PlanPushAsync(Repository trustedRoot, string? remote, string? target, CancellationToken token)
        {
            if (Plan != null) return Plan(remote, target);
            var status = await ReadAsync(trustedRoot, token);
            var origin = new GitRemote("origin", [], [RemoteAddress.Parse("https://example.com/orchard.git")]) { IsDefault = true };
            var known = status.Upstream == null ? null : "b";
            return new(status.Branch, status.Head!, [origin], origin, status.Upstream?["origin/".Length..] ?? status.Branch,
                new(status.Head!, known ?? "") { Ahead = status.Ahead ?? 0, OnlyOurs = Incoming })
            {
                Known = known, Follows = known != null, FollowsTarget = known != null
            };
        }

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
                    0 when Lanes > 1 => [.. Enumerable.Range(1, Lanes).Select(Id)],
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
                }) { When = Times ? DateTimeOffset.Now.AddMinutes(-5 - i * 200) : null };
            }).ToArray();
            return Task.FromResult(new HistoryPage(commits, skip == 0)
            {
                LabelsById = skip == 0 ? new Dictionary<string, string>
                {
                    [Id(0)] = Times ? "Branch dev · Branch feat/small-windows · Remote origin/dev" : "",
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

        // Holds status reads until the test lets them go.
        public TaskCompletionSource? Hold { get; set; }

        public async Task<RepositoryStatus> ReadAsync(Repository trustedRoot, CancellationToken token)
        {
            Calls++;
            if (Hold != null) await Hold.Task;
            if (Branch != null) return Branch with { Files = Files ?? [], Head = BranchMoves ? Head : Branch.Head };
            if (FailStatus) throw Detail == null ? new IOException() : new GitException("Git command failed.", Detail);
            if (Files != null)
                return new(NoCommits ? $"{Current} · No commits" : Current, "No upstream", Files,
                    NoCommits ? null : Times ? "00000000".PadRight(40, 'a') : Head);
            if (Calls == 2) await Task.Delay(Timeout.Infinite, token);
            if (Calls > 2) throw new IOException();
            return new("feature/sidebar", "origin/feature/sidebar  +2 -0",
                [new("src/Sidebar.cs", "MM"), new("README.md", ".M"), new("icons/leaf.svg", "??")], "00000000")
                { Upstream = "origin/feature/sidebar", Ahead = 2, Behind = 0 };
        }
    }
}

internal static class WindowExtensions
{
    // Opens a folder and accepts the trust prompt.
    public static Task OpenAsync(this MainWindow window, Repository repository)
    {
        window.OpenFolder(repository.RootPath);
        return window.ActiveView!.TrustAsync();
    }
}
