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

    [AvaloniaFact]
    public async Task ThePreviewOfASplitDiffHasNoScrollBarForItsLines()
    {
        using var sample = new AccessibilitySample();
        var path = Path.Combine(sample.Local, "model.bin");
        File.WriteAllBytes(path, FileContentTests.Pointer([1, 2, 3]));
        sample.Git(sample.Local, "add", "model.bin");
        sample.Git(sample.Local, "commit", "--quiet", "-m", "Add a model");
        File.WriteAllBytes(path, FileContentTests.Pointer([1, 2, 3, 4]));
        var (window, workspace) = await OpenAsync(sample, new() { State = new() { SplitDiffs = true, WrapLines = false } });
        try
        {
            var changes = workspace.LocalView;
            var diff = changes.WorkingDiff;
            changes.Select(changes.Model.Files.Single(entry => entry.File.Path == "model.bin"));
            await Until(() => diff is { HasContent: true, ShowsContent: true, Contents.IsReading: false });
            await IdleAsync(window);
            Assert.False(diff.Sideways.IsVisible);
            void Toggle()
            {
                diff.ContentToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
            }
            Toggle();
            Assert.Contains(diff.DiffLines.Items, row => row is SplitRow);
            Assert.True(diff.Sideways.IsVisible);
            Toggle();
            Assert.True(diff.ShowsContent);
            Assert.False(diff.Sideways.IsVisible);
            // Another size fits the lines again, which are not on screen.
            window.Width = 1500;
            window.UpdateLayout();
            Assert.False(diff.Sideways.IsVisible);
        }
        finally { window.Close(); }
    }
}

file static class Texts
{
    public static string GetText(this Control view) => string.Join('\n', Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(view)
        .OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(AccessibilityAudit.TextOf));
}
