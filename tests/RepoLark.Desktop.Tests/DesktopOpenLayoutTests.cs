using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

// The buttons that open something in another program, in the smallest window with the largest text.
public class DesktopOpenLayoutTests
{
    private static async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(ThemePreference theme, int size, string branch = "main")
    {
        var reader = new WindowTests.Reader
        {
            Files = [new("src/Sidebar.cs", ".M")],
            Branch = new(branch, "", [], "00000000") { Upstream = "origin/main", Ahead = 1, Behind = 1 }
        };
        var settings = new SettingsStore { State = new() { Theme = theme, InterfaceSize = size } };
        var window = new MainWindow(reader, new Store(), settings) { RemoteSync = new RemoteWorkTests.Sync() };
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        window.Show();
        await window.OpenAsync(new("Projects/Orchard"));
        window.UpdateLayout();
        return (window, window.ActiveView!.Workspace);
    }

    // The part of the control that nothing around it cuts off.
    private static void AssertWhole(Control control, Window window)
    {
        var whole = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);
        var seen = control.GetVisualAncestors().Where(v => v.ClipToBounds || v == window)
            .Aggregate(whole, (rect, v) => rect.Intersect(new Rect(v.Bounds.Size).TransformToAABB(v.TransformToVisual(window)!.Value)));
        Assert.True(seen.Width >= whole.Width - 1 && seen.Height >= whole.Height - 1, $"{control.Name} shows {seen} of {whole}");
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light, 100, "main")]
    [InlineData(ThemePreference.Dark, 125, "main")]
    [InlineData(ThemePreference.Light, 125, "feature/a-long-name-for-a-branch")]
    public async Task TheRepositoryHeaderKeepsEveryButton(ThemePreference theme, int size, string branch)
    {
        var (window, workspace) = await OpenAsync(theme, size, branch);
        try
        {
            workspace.Item!.FetchedAt = DateTimeOffset.UtcNow;
            workspace.ShowFetched();
            window.UpdateLayout();
            Assert.Equal("Pull 1, then push 1", workspace.SyncText.Text);
            WindowTests.Capture(window, $"{theme}-{size}-{branch.Length}-open-header");
            foreach (var button in new[] { workspace.BranchPicker, workspace.Fetch, workspace.SyncButton, workspace.Refresh, workspace.OpenButton })
                AssertWhole(button, window);
            Assert.Equal(workspace.FetchedText.Text, ToolTip.GetTip(workspace.FetchedText));

            // The labels come back with the room for them.
            window.Width = 1400;
            await WindowTests.WaitFor(() =>
            {
                window.UpdateLayout();
                return workspace.Branch.MaxWidth == 150 && !workspace.FetchedText.TextLayout.TextLines.Any(line => line.HasCollapsed);
            });
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light, 100)]
    [InlineData(ThemePreference.Light, 125)]
    [InlineData(ThemePreference.Dark, 125)]
    public async Task EveryToolAboveTheDiffIsReachable(ThemePreference theme, int size)
    {
        var (window, workspace) = await OpenAsync(theme, size);
        try
        {
            workspace.LocalView.FileList.SelectedIndex = 0;
            var diff = workspace.LocalView.WorkingDiff;
            await WindowTests.WaitFor(() => diff.HasContent && !workspace.IsBusy);
            // Takes height from the diff, as a refused lock does.
            workspace.Problem.Text = "Cannot stage src/Sidebar.cs. Another Git process is using this repository, or one that ended left its lock behind.";
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-{size}-open-tools");
            Assert.True(diff.Bounds.Height - diff.HeaderScroller.Bounds.Height > 60, "no room is left for the diff");
            var tools = diff.Tools.Children.OfType<Button>().Where(b => b is { IsVisible: true, IsEnabled: true }).ToArray();
            Assert.Contains(tools, b => b.Name == "OpenFileButton");
            Assert.Contains(diff.DiscardButton, tools);
            foreach (var tool in tools)
            {
                Assert.True(tool.Focus(NavigationMethod.Tab), tool.Name);
                window.UpdateLayout();
                AssertWhole(tool, window);
            }
            WindowTests.Capture(window, $"{theme}-{size}-open-tools-end");
            diff.HeaderScroller.Offset = default;
            window.UpdateLayout();
            if (diff.HeaderScroller.Extent.Height <= diff.HeaderScroller.Viewport.Height) return;
            var at = diff.HeaderScroller.TranslatePoint(new(20, 20), window)!.Value;
            window.MouseWheel(at, new Vector(0, -20));
            window.UpdateLayout();
            AssertWhole(tools[^1], window);
        }
        finally { window.Close(); }
    }
}
