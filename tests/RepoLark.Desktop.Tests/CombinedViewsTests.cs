using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;
using static RepoLark.Desktop.Tests.AccessibilitySample;

namespace RepoLark.Desktop.Tests;

// Where one view leads to another, or holds a part that others have too.
public class CombinedViewsTests
{
    private static async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(AccessibilitySample sample, SettingsStore settings)
    {
        var window = await ShowAsync(settings: settings);
        (window.Width, window.Height) = (1600, 900);
        await window.OpenAsync(new(sample.Local));
        await IdleAsync(window);
        return (window, window.ActiveView!.Workspace);
    }

    private static async Task GoAsync(MainWindow window, int view)
    {
        window.ActiveView!.Workspace.Nav.SelectedIndex = view;
        await IdleAsync(window);
    }

    private static async Task OpenFileAsync(MainWindow window, CommitView details, int index = 0)
    {
        details.CommitFiles.SelectedIndex = index;
        await Until(() => details.CommitDiff is { IsVisible: true, HasContent: true });
        await IdleAsync(window);
    }

    [AvaloniaFact]
    public async Task TheDiffOfAStashCanBeSplit()
    {
        using var sample = new AccessibilitySample();
        var settings = new SettingsStore();
        var (window, workspace) = await OpenAsync(sample, settings);
        try
        {
            await GoAsync(window, 3);
            var details = workspace.Stashes.Details;
            workspace.Stashes.StashList.SelectedIndex = 0;
            await Until(() => details.IsVisible);
            await OpenFileAsync(window, details);
            var diff = details.CommitDiff;
            Assert.DoesNotContain(diff.DiffLines.Items, row => row is SplitRow);
            diff.SplitLines.IsChecked = true;
            diff.SplitLines.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await IdleAsync(window);
            Assert.True(settings.State.SplitDiffs);
            Assert.Contains(diff.DiffLines.Items, row => row is SplitRow);
            WindowTests.Capture(window, "stash-split");
        }
        finally { window.Close(); }
    }
}

file static class Texts
{
    public static string GetText(this Control view) => string.Join('\n', Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(view)
        .OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(AccessibilityAudit.TextOf));
}
