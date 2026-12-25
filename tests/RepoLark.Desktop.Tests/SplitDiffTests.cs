using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.IntegrationTests;

namespace RepoLark.Desktop.Tests;

public class SplitDiffTests
{
    private const string Header = "diff --git a/src/Sidebar.cs b/src/Sidebar.cs\n--- a/src/Sidebar.cs\n+++ b/src/Sidebar.cs\n";

    private static readonly string Edits = Header +
        "@@ -8,6 +8,5 @@ public class Sidebar\n     public void Refresh()\n     {\n-        var tree = Read();\n-        tree.Sort();\n"
        + "-        Show(tree);\n+        Show(Read().Sorted());\n     }\n"
        + "@@ -40,2 +39,4 @@\n     }\n-}\n\\ No newline at end of file\n+\n+    public void Clear() => Show(Tree.Empty);\n+}\n";

    private static async Task<(MainWindow Window, DiffView Diff)> OpenAsync(string patch, SettingsStore settings, int width = 1280)
    {
        var window = new MainWindow(new WindowTests.Reader { Files = [new("src/Sidebar.cs", ".M")], Patch = patch }, settings: settings)
        {
            Width = width, Height = 760
        };
        window.Show();
        await window.OpenAsync(new("Projects/Orchard"));
        var changes = window.ActiveView!.Workspace.LocalView;
        changes.FileList.SelectedIndex = 0;
        await WindowTests.WaitFor(() => changes.WorkingDiff.HasContent);
        Settle(window);
        return (window, changes.WorkingDiff);
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Click(Button button)
    {
        if (button is CheckBox box) box.IsChecked = box.IsChecked != true;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle((Window)TopLevel.GetTopLevel(button)!);
    }

    // The rows of the split view as "number sign code" on each side.
    private static string[] Rows(DiffView diff) => diff.DiffLines.Items.Select(item => item switch
    {
        SplitRow row => $"{Side(row.Old)}|{Side(row.New)}",
        DiffRow row => row.Line.Text,
        _ => throw new InvalidOperationException()
    }).ToArray();

    private static string Side(SplitSide side) => $"{side.Number}{side.Sign}{side.Code.Trim()}";

    [AvaloniaFact]
    public async Task TheChoiceShowsBothSidesAndIsRemembered()
    {
        var settings = new SettingsStore();
        var (window, diff) = await OpenAsync(Edits, settings);
        try
        {
            Assert.False(diff.SplitLines.IsChecked);
            Assert.Equal("Unified diff", AutomationProperties.GetName(diff.DiffLines));
            Click(diff.SplitLines);
            Assert.True(settings.State.SplitDiffs);
            Assert.True(diff.SplitLines.IsChecked);
            Assert.Equal("Split diff", AutomationProperties.GetName(diff.DiffLines));
            Assert.Equal([
                "@@ -8,6 +8,5 @@ public class Sidebar", "8public void Refresh()|8public void Refresh()", "9{|9{",
                "10−var tree = Read();|10+Show(Read().Sorted());", "11−tree.Sort();|", "12−Show(tree);|", "13}|11}",
                "@@ -40,2 +39,4 @@", "40}|39}", "41−}|40+", "\\ No newline at end of file|41+public void Clear() => Show(Tree.Empty);", "|42+}"
            ], Rows(diff));
            // The counts and the hunk's button are those of the unified diff.
            Assert.Equal(("+4", "−4"), (diff.AddedCount.Text, diff.RemovedCount.Text));
            Assert.Equal(2, diff.DiffLines.Items.OfType<HunkRow>().Count());
            var ends = diff.DiffLines.Items.OfType<SplitRow>().Index().Where(pair => pair.Item.EndsCard).Select(pair => pair.Index);
            Assert.Equal([5, 9], ends);

            string? Spoken(int index) => ControlAutomationPeer.CreatePeerForElement(diff.DiffLines.ContainerFromIndex(index)!).GetName();
            Assert.Equal("Line 9: {", Spoken(2)?.Replace("    ", ""));
            Assert.StartsWith("Removed, line 10: ", Spoken(3));
            Assert.Contains(". Added, line 10: ", Spoken(3));
            Assert.StartsWith("Old file: \\ No newline at end of file. Added, line 41", Spoken(10));

            Click(diff.SplitLines);
            Assert.False(settings.State.SplitDiffs);
            Assert.All(diff.DiffLines.Items, row => Assert.IsAssignableFrom<DiffRow>(row));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task HunkButtonsAndArrowKeysMoveThroughTheSplitView()
    {
        var (window, diff) = await OpenAsync(Edits, new() { State = new() { SplitDiffs = true } });
        try
        {
            Assert.Equal("2 hunks", diff.HunkPosition.Text);
            Click(diff.NextHunk);
            Click(diff.NextHunk);
            Assert.Equal((7, "Hunk 2 of 2"), (diff.DiffLines.SelectedIndex, diff.HunkPosition.Text));
            Assert.False(diff.NextHunk.IsEnabled);
            // The selected line stays selected in the other mode.
            Click(diff.SplitLines);
            Assert.IsType<HunkRow>(diff.DiffLines.SelectedItem);
            Assert.Equal((8, "Hunk 2 of 2"), (diff.DiffLines.SelectedIndex, diff.HunkPosition.Text));
            Click(diff.SplitLines);
            Assert.Equal(7, diff.DiffLines.SelectedIndex);
            Click(diff.PreviousHunk);
            Assert.Equal(0, diff.DiffLines.SelectedIndex);

            diff.DiffLines.ContainerFromIndex(0)!.Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Assert.Equal(2, diff.DiffLines.SelectedIndex);
            window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
            Assert.Equal((11, "Hunk 2 of 2"), (diff.DiffLines.SelectedIndex, diff.HunkPosition.Text));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ANarrowDiffStaysUnifiedAndKeepsItsPlace()
    {
        var many = Header + "@@ -1,400 +1,400 @@\n" + string.Concat(Enumerable.Range(1, 200).Select(i => $"-old {i}\n+new {i}\n line {i}\n"));
        var settings = new SettingsStore { State = new() { SplitDiffs = true } };
        var (window, diff) = await OpenAsync(many, settings);
        try
        {
            Assert.True(diff.Bounds.Width >= DiffView.SplitWidth);
            Assert.IsType<SplitRow>(diff.DiffLines.Items[1]);
            var scroller = diff.DiffLines.GetVisualDescendants().OfType<ScrollViewer>().First();
            diff.DiffLines.SelectedIndex = 201; // old 101 and new 101
            diff.Offset = new(0, 4000);
            Settle(window);
            string? Top() => diff.DiffLines.GetRealizedContainers().Where(row => row.Bounds.Bottom > scroller.Offset.Y)
                .MinBy(row => row.Bounds.Top)!.DataContext!.ToString();
            var top = Top()!;

            window.Width = 800;
            Settle(window);
            Assert.True(diff.Bounds.Width < DiffView.SplitWidth);
            Assert.Equal("Unified diff", AutomationProperties.GetName(diff.DiffLines));
            Assert.Equal("Removed, line 201: old 101", diff.DiffLines.SelectedItem!.ToString());
            Assert.StartsWith(Top()!, top);
            Assert.Equal((true, false), (diff.SplitLines.IsChecked, diff.SplitLines.IsEnabled));
            Assert.NotNull(ToolTip.GetTip(diff.SplitLines));
            Assert.True(settings.State.SplitDiffs);

            window.Width = 1280;
            Settle(window);
            Assert.True(diff.SplitLines.IsEnabled);
            Assert.Equal((201, top), (diff.DiffLines.SelectedIndex, Top()));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALargeDiffRealizesOnlyTheRowsOnScreen(bool wrap)
    {
        var patch = Header + "@@ -1,40000 +1,40000 @@\n" + string.Concat(Enumerable.Repeat("-old\n+new\n same\n", 20_000));
        var (window, diff) = await OpenAsync(patch, new() { State = new() { SplitDiffs = true, WrapLines = wrap } });
        try
        {
            Assert.Equal(40_001, diff.DiffLines.ItemCount);
            foreach (var row in new[] { 40_000, 20_000, 0 })
            {
                diff.DiffLines.ScrollIntoView(row);
                Settle(window);
                Assert.InRange(diff.DiffLines.GetRealizedContainers().Count(), 10, 80);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task LongLinesOfBothSidesScrollTogether()
    {
        var patch = Header + $"@@ -1,3 +1,3 @@\n-{new string('a', 300)}\n-short\n+{new string('b', 200)}\n+longer\n context\n";
        var (window, diff) = await OpenAsync(patch, new() { State = new() { SplitDiffs = true, WrapLines = false } });
        try
        {
            SideScroll[] Sides() => diff.DiffLines.GetVisualDescendants().OfType<SideScroll>().ToArray();
            double[] Starts() => Sides().Select(side => side.Child!.Bounds.X).Distinct().ToArray();
            Assert.Equal(6, Sides().Length);
            Assert.True(diff.Sideways.IsVisible);
            Assert.Equal([0], Starts());

            diff.DiffLines.ContainerFromIndex(1)!.Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Settle(window);
            Assert.Equal([-50], Starts());
            var at = diff.DiffLines.TranslatePoint(new(100, 60), window)!.Value;
            window.MouseWheel(at, new(0, -2), RawInputModifiers.Shift);
            Settle(window);
            Assert.Equal([-150], Starts());
            // The longest line ends inside its side, and it goes no further.
            diff.Sideways.Value = 1e6;
            Settle(window);
            var side = Sides()[0];
            Assert.Equal(side.Bounds.Width, side.Child!.Bounds.Right + side.Child.Margin.Right, 1.0);

            // Nothing to scroll when the lines wrap.
            Click(diff.WrapLines);
            Assert.False(diff.Sideways.IsVisible);
            Assert.Equal([0], Starts());
            var heights = Sides().Take(2).Select(s => ((Control)s.Parent!).Bounds.Height).ToArray();
            Assert.True(heights[0] >= 44);
            Assert.Equal(heights[0], heights[1]);

            Click(diff.WrapLines);
            Assert.True(diff.Sideways.IsVisible);
            Click(diff.SplitLines);
            Assert.False(diff.Sideways.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("diff --git a/a b/a\nindex 1..2 100644\nBinary files a/a and b/a differ\n", 3)]
    [InlineData("similarity index 100%\nrename from a\nrename to b\n", 3)]
    [InlineData("", 0)]
    public async Task ADiffWithoutHunksIsTheSameInBothModes(string patch, int rows)
    {
        var (window, diff) = await OpenAsync(patch, new() { State = new() { SplitDiffs = true } });
        try
        {
            Assert.Equal(rows, diff.DiffLines.ItemCount);
            Assert.All(diff.DiffLines.Items, row => Assert.IsType<DiffRow>(row));
            Assert.Equal(rows == 0, diff.Notice.IsVisible);
            Assert.False(diff.HunkNavigation.IsVisible);
        }
        finally { window.Close(); }
    }

    // 125% is the largest interface size in Settings. 200% is a display's own scaling.
    [AvaloniaTheory]
    [InlineData(ThemePreference.Light, 125, 1.25)]
    [InlineData(ThemePreference.Light, 100, 2)]
    [InlineData(ThemePreference.Dark, 125, 1.25)]
    [InlineData(ThemePreference.Dark, 100, 2)]
    public async Task BothSidesLineUpAtEveryScale(ThemePreference theme, int size, double display)
    {
        var settings = new SettingsStore { State = new() { Theme = theme, InterfaceSize = size, SplitDiffs = true } };
        var patch = Edits.Replace("tree.Sort();", $"tree.Sort(by: \"{string.Join(' ', Enumerable.Repeat("a long name", 9))}\");");
        var (window, diff) = await OpenAsync(patch, settings, 1700);
        try
        {
            window.SetRenderScaling(display);
            foreach (var wrap in new[] { true, false })
            {
                if (diff.Wrap != wrap) Click(diff.WrapLines);
                Settle(window);
                Assert.IsType<SplitRow>(diff.DiffLines.Items[1]);
                foreach (var row in diff.DiffLines.GetRealizedContainers().Where(row => row.DataContext is SplitRow))
                {
                    var lines = row.GetVisualDescendants().OfType<Grid>().Where(grid => grid.Classes.Contains("line")).ToArray();
                    Assert.Equal(2, lines.Length);
                    var sides = (SplitRow)row.DataContext!;
                    Assert.Equal([sides.Old.Code, sides.New.Code],
                        lines.Select(line => line.GetVisualDescendants().OfType<TextBlock>().Last().Text));
                    Assert.Equal(lines[0].Bounds.Height, lines[1].Bounds.Height);
                    Assert.Equal(lines[0].Bounds.Width, lines[1].Bounds.Width, 2.0);
                    Assert.All(lines, line => Assert.All(line.Children.OfType<TextBlock>(), text => Assert.True(text.Bounds.Right <= line.Bounds.Width)));
                    Assert.Equal(lines[0].GetVisualDescendants().OfType<TextBlock>().Last().TranslatePoint(default, row)!.Value.Y,
                        lines[1].GetVisualDescendants().OfType<TextBlock>().Last().TranslatePoint(default, row)!.Value.Y);
                }
                diff.DiffLines.SelectedIndex = 3;
                diff.DiffLines.ContainerFromIndex(3)!.Focus(NavigationMethod.Tab);
                WindowTests.Capture(window, $"{theme}-split-{display * 100}{(wrap ? "" : "-scroll")}");
            }
            // The tools stay beside the path or below it, never over it.
            Assert.True(diff.Tools.Bounds.Right <= diff.Header.Bounds.Width);
            Assert.True(diff.DiffPath.Bounds.Width > 60);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ACommitsDiffSplitsAsWell()
    {
        var settings = new SettingsStore { State = new() { SplitDiffs = true } };
        var window = new MainWindow(new WindowTests.Reader(), settings: settings) { Width = 1600, Height = 760 };
        window.Show();
        try
        {
            await window.OpenAsync(new("Projects/Orchard"));
            var workspace = window.ActiveView!.Workspace;
            workspace.Nav.SelectedIndex = 1;
            workspace.HistoryView.History.SelectedIndex = 0;
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            var details = workspace.HistoryView.Details;
            details.CommitFiles.SelectedIndex = 0;
            await WindowTests.WaitFor(() => details.CommitDiff.HasContent);
            Settle(window);
            Assert.Equal(["1−using Tree;|1+using Orchard;", "|2+using Orchard.Trees;"], Rows(details.CommitDiff)[4..6]);
            Click(details.CommitDiff.NextHunk);
            Click(details.CommitDiff.NextHunk);
            Assert.Equal("Hunk 2 of 2", details.CommitDiff.HunkPosition.Text);
            Assert.Equal(6, details.CommitDiff.DiffLines.SelectedIndex);
            Click(details.CommitDiff.SplitLines);
            Assert.False(settings.State.SplitDiffs);
        }
        finally { window.Close(); }
    }

    private static string Text(string newline, params int[] changed) => string.Concat(Enumerable.Range(1, 40)
        .Select(i => changed.Contains(i) ? $"changed {i}{newline}{(i == 20 ? "added\t" + newline : "")}" : $"line {i}{newline}"));

    // With real Git: only what is drawn differs.
    [AvaloniaTheory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task DisplayOptionsLeaveTheIndexAloneAndStageTheSameHunk(string newline)
    {
        var results = new List<string>();
        foreach (var split in new[] { false, true })
        {
            using var repo = new RepositoryFixture();
            repo.Initialize();
            repo.Run("config", "core.autocrlf", "false");
            var file = Path.Combine(repo.Root, "file.txt");
            File.WriteAllText(file, Text(newline));
            repo.Run("add", ".");
            repo.Run("commit", "-m", "Forty lines");
            // One hunk staged and two not.
            File.WriteAllText(file, Text(newline, 2));
            repo.Run("add", ".");
            File.WriteAllText(file, Text(newline, 2, 20, 38));

            var settings = new SettingsStore { State = new() { SplitDiffs = split } };
            var window = new MainWindow(settings: settings) { Width = 1280, Height = 760 };
            window.Show();
            try
            {
                for (var i = 0; i < 500 && !window.Home.Add.IsEnabled; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
                await window.OpenAsync(new(repo.Root));
                var workspace = window.ActiveView!.Workspace;
                var diff = workspace.LocalView.WorkingDiff;
                async Task Ready()
                {
                    for (var i = 0; i < 500 && (workspace.IsBusy || !diff.HasContent); i++)
                        await Task.Delay(20, TestContext.Current.CancellationToken);
                    Assert.True(diff.HasContent);
                    Settle(window);
                }
                for (var i = 0; i < 500 && workspace.LocalView.FileList.ItemCount == 0; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
                workspace.LocalView.FileList.SelectedIndex = 0;
                await Ready();

                var index = Path.Combine(repo.Root, ".git", "index");
                var before = File.ReadAllBytes(index);
                string[] Hunks() => diff.DiffLines.Items.OfType<HunkRow>().Select(row => row.Hunk.Text).ToArray();
                var hunks = Hunks();
                Assert.Equal(3, hunks.Length);
                foreach (var box in new[] { diff.SplitLines, diff.WrapLines, diff.SplitLines, diff.WrapLines })
                {
                    Click(box);
                    Assert.Equal(hunks, Hunks());
                }
                foreach (var change in new Func<AppSettings, AppSettings>[]
                {
                    s => s with { ShowSpaces = true, TabWidth = 8 }, s => s with { HideSpacingChanges = true },
                    s => s with { ShowSpaces = false, TabWidth = 4 }, s => s with { HideSpacingChanges = false }
                })
                {
                    window.Shell.State.Settings = change(window.Shell.State.Settings);
                    await Ready();
                }
                Assert.Equal(hunks, Hunks());
                Assert.Equal(before, File.ReadAllBytes(index));
                Assert.Equal(split, diff.DiffLines.Items.OfType<SplitRow>().Any());

                Click(diff.DiffLines.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Classes.Contains("hunkAction") && button.DataContext is HunkRow row && row.Hunk.Text == hunks[1]));
                await Ready();
                Assert.NotEqual(before, File.ReadAllBytes(index));
                Assert.Equal(2, diff.DiffLines.Items.OfType<HunkRow>().Count(row => row.Staged));
                results.Add(repo.Run("ls-files", "--stage") + repo.Run("diff", "--cached"));
                // The working file is not touched.
                Assert.Equal(Text(newline, 2, 20, 38), File.ReadAllText(file));
                File.WriteAllText(Path.Combine(repo.Root, ".git", "expected"), Text(newline, 2, 20));
                Assert.Equal(repo.Run("hash-object", "--no-filters", ".git/expected"), repo.Run("rev-parse", ":file.txt"));
            }
            finally { window.Close(); }
        }
        Assert.Equal(results[0], results[1]);
    }
}
