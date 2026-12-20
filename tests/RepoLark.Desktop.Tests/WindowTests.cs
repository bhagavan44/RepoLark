using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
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
            Assert.Equal(mode == 1 ? "#fff6f8fa" : "#ff15191e",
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
            Assert.Equal("1 staged    2 unstaged    1 untracked    0 conflicts", window.Summary.Text);
            Capture(window, $"{theme.Key}-workspace");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme.Key}-small");
            Assert.True(window.Changes.Bounds.Height >= 3 * 30, window.Changes.Bounds.ToString());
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
            Assert.Equal(3, window.Changes.ItemCount);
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.Changes.IsVisible);
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.Changes.IsVisible);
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
    public async Task FilterWorkingChangesInEachTheme(int mode)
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
            var summary = window.Summary.Text;
            Assert.EndsWith("1 conflict", summary);
            Assert.Equal("5 files", window.FileCount.Text);
            Capture(window, $"{theme}-working");
            window.PathFilter.Text = "SRC/";
            window.StateFilter.SelectedItem = "Unstaged";
            Assert.Equal(2, window.Changes.ItemCount);
            Assert.Equal("2 of 5 files", window.FileCount.Text);
            Capture(window, $"{theme}-filtered");
            window.StateFilter.SelectedItem = "Staged";
            Assert.Equal(reader.Files[0], Assert.Single(window.Changes.Items));
            window.PathFilter.Text = "intro";
            Assert.Equal(reader.Files[4], Assert.Single(window.Changes.Items));
            window.StateFilter.SelectedItem = "Untracked";
            Assert.True(window.NoMatches.IsVisible);
            Assert.Equal(summary, window.Summary.Text);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme}-empty");
            var point = window.ClearFilters.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(5, window.Changes.ItemCount);
            Assert.Equal("5 files", window.FileCount.Text);
            Capture(window, $"{theme}-working-small");
            var path = window.Changes.ContainerFromIndex(0)!.GetVisualDescendants()
                .OfType<TextBlock>().Single(block => block.Classes.Contains("filePath"));
            Assert.True(path.Bounds.Width > 450);
            Assert.True(path.Bounds.Top > 0);
            window.StateFilter.SelectedItem = "Untracked";
            Assert.Equal(reader.Files[2], Assert.Single(window.Changes.Items));
            window.StateFilter.SelectedItem = "Conflicts";
            window.PathFilter.Text = "tree";
            Assert.Equal(reader.Files[3], Assert.Single(window.Changes.Items));
            Assert.Equal(1, reader.Calls);
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.ChangePanel.IsVisible);
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.Changes.Items);
            reader.Files = [new("src/Tree.cs", "M."), new("README.md", "UU")];
            await window.LoadAsync(repository);
            Assert.True(window.NoMatches.IsVisible);
            await window.LoadAsync(new("Projects/Meadow"));
            Assert.Equal(2, window.Changes.ItemCount);
            Assert.False(window.NoMatches.IsVisible);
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.NoHistoryMatches.IsEffectivelyVisible);
            await window.LoadAsync(new("Projects/Meadow"));
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            Assert.Equal("icons/leaf.svg → images/leaf.svg", window.DiffPath.Text);
            Capture(window, $"{theme}-diff-small");
            Assert.True(window.DiffLines.Bounds.Height > 32);
            Assert.False(window.HunkNavigation.IsVisible);
            Assert.False(window.AddedCount.IsEffectivelyVisible);
            Assert.False(window.RemovedCount.IsEffectivelyVisible);
            window.BackToFiles.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(window.CommitFiles.Items);
            Assert.False(window.DiffPanel.IsVisible);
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
            var lines = window.DiffLines.Items.Cast<DiffLine>().ToArray();
            Assert.False(lines[1].Removed);
            Assert.False(lines[2].Added);
            Assert.Equal(41, lines[^2].OldNumber);
            Assert.Equal(42, lines[^1].NewNumber);
            Assert.True(window.HunkNavigation.IsEffectivelyVisible);
            Assert.Equal("+3", window.AddedCount.Text);
            Assert.Equal("−2", window.RemovedCount.Text);
            Assert.False(window.PreviousHunk.IsEnabled);
            Assert.Equal("2 hunks", window.HunkPosition.Text);
            window.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.DiffLines.SelectedIndex);
            Assert.False(window.PreviousHunk.IsEnabled);
            window.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(7, window.DiffLines.SelectedIndex);
            Assert.Equal("Hunk 2 of 2", window.HunkPosition.Text);
            Assert.False(window.NextHunk.IsEnabled);
            Capture(window, $"{theme}-diff");
            window.Width = 560;
            window.Height = 420;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            window.DiffLines.SelectedIndex = lines.Length - 1;
            window.PreviousHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, window.DiffLines.SelectedIndex);
            window.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(7, window.DiffLines.SelectedIndex);
            Capture(window, $"{theme}-numbered-small");
            window.CompareFrom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(window.DiffLines.ItemsSource);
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
            window.ToggleView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.History.SelectedIndex = 0;
            window.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window);
            window.NextHunk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Width = 1200;
            window.UpdateLayout();
            Capture(window, $"{window.ActualThemeVariant.Key}-wide");
            Assert.True(window.CommitFilePanel.IsEffectivelyVisible);
            Assert.True(window.CommitFilePanel.Bounds.Right <= window.DiffPanel.Bounds.Left);
            Assert.True(window.DiffPanel.Bounds.Width >= 730);
            window.Width = 1199;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            Assert.False(window.CommitFilePanel.IsVisible);
            Assert.Equal(3, window.DiffLines.SelectedIndex);
            window.Width = 1280;
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            window.CommitFiles.SelectedIndex = 1;
            await WaitForDiff(window, split: true);
            Assert.Contains("leaf.svg", window.DiffPath.Text);
            Assert.False(window.HunkNavigation.IsVisible);
            window.CommitPathFilter.Text = "src";
            Assert.False(window.DiffPanel.IsVisible);
            Assert.Single(window.CommitFiles.Items);
            window.CommitPathFilter.Text = "";
            window.CommitFiles.SelectedIndex = 0;
            await WaitForDiff(window, split: true);
            reader.FailFiles = true;
            window.CommitFiles.SelectedIndex = 1;
            Assert.False(window.DiffPanel.IsVisible);
            Assert.Equal(-1, window.CommitFiles.SelectedIndex);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task WaitForDiff(MainWindow window, bool split = false)
    {
        for (var i = 0; i < 100 && window.Cancel.IsVisible; i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        Assert.True(window.DiffPanel.IsEffectivelyVisible, window.Message.Text);
        Assert.Equal(split, window.CommitFilePanel.IsVisible);
        Assert.NotEmpty(window.DiffLines.Items);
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
