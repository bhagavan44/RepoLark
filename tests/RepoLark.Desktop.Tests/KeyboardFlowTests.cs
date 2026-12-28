using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using RepoLark.Core;
using static RepoLark.Desktop.Tests.AccessibilitySample;

namespace RepoLark.Desktop.Tests;

// The first evening with RepoLark without a mouse. Only key presses act on the window. The folder picker belongs to the
// system and headless runs have none, so its answer is given by hand.
public class KeyboardFlowTests
{
    [AvaloniaFact]
    public async Task ARepositoryGoesFromAddedToFastForwardedWithTheKeyboardAlone()
    {
        using var sample = new AccessibilitySample(changes: false);
        var window = await ShowAsync();
        try
        {
            // Add and trust.
            await PressAsync(window, window.Home.FirstOpen);
            window.OpenFolder(sample.Local);
            var trust = window.ActiveView!.Trust;
            await Until(() => trust.TrustButton.IsEnabled);
            await PressAsync(window, trust.TrustButton);
            await Until(() => window.ActiveView.Workspace.Body.IsVisible);
            await IdleAsync(window);
            var workspace = window.ActiveView.Workspace;

            // A branch, from the row of main.
            await ReachAsync(window, workspace.Nav);
            Key(window, PhysicalKey.ArrowRight);
            // The views wait while the first commits are read, and the focus is back on them after that.
            await Until(() => workspace.HistoryView.History.ItemCount > 0 && workspace.Nav.IsKeyboardFocusWithin);
            await IdleAsync(window);
            Key(window, PhysicalKey.ArrowRight);
            await Until(() => workspace.Branches.IsVisible);
            await IdleAsync(window);
            var start = workspace.Branches.GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) is { } name
                && name.Contains("main", StringComparison.Ordinal) && name.Contains("branch", StringComparison.OrdinalIgnoreCase) && b.IsEffectivelyVisible);
            await PressAsync(window, start);
            await Until(() => workspace.NewBranch.NameBox.IsFocused, "the name of the branch does not take the focus");
            window.KeyTextInput("feature/ideas");
            Key(window, PhysicalKey.Enter);
            await Until(() => !workspace.NewBranch.IsVisible);
            await IdleAsync(window);
            Assert.Equal("feature/ideas", sample.Git(sample.Local, "branch", "--show-current").Trim());

            // Two edits, one of them staged and committed.
            sample.Write("README.md", "Orchard\nideas\n");
            sample.Write("src/Tree.cs", "tree\nlater\n");
            await ReachAsync(window, workspace.Nav);
            Key(window, PhysicalKey.Home);
            await PressAsync(window, workspace.Refresh);
            var changes = workspace.LocalView;
            await Until(() => changes.IsVisible && changes.FileList.ItemCount == 2);
            await IdleAsync(window);
            await ReachAsync(window, changes.FileList);
            Key(window, PhysicalKey.Home);
            await IdleAsync(window);
            Key(window, PhysicalKey.Space);
            await Until(() => !workspace.IsBusy && sample.Git(sample.Local, "diff", "--cached", "--name-only").Trim() == "README.md", "Space does not stage the file");
            await IdleAsync(window);
            await ReachAsync(window, changes.CommitSubject);
            window.KeyTextInput("Write down ideas");
            await PressAsync(window, changes.CommitButton);
            await Until(() => !workspace.IsBusy && sample.Git(sample.Local, "log", "-1", "--format=%s").Trim() == "Write down ideas");
            await IdleAsync(window);
            Assert.Equal("src/Tree.cs", sample.Git(sample.Local, "diff", "--name-only").Trim());

            // Publish.
            await PressAsync(window, workspace.SyncButton);
            await Until(() => workspace.PushReview.IsVisible && workspace.PushReview.Push.IsEffectivelyEnabled);
            await PressAsync(window, workspace.PushReview.Push);
            await Until(() => !workspace.IsBusy && sample.Git(sample.Remote, "branch", "--list", "feature/ideas").Trim() == "feature/ideas");
            await IdleAsync(window);

            // Someone else goes on from there. Fetch, then move forward. The unstaged edit stays.
            sample.ArriveOn("feature/ideas", ("notes.txt", "more\n"));
            await PressAsync(window, workspace.Fetch);
            await Until(() => workspace.SyncText.Text?.StartsWith("Pull", StringComparison.Ordinal) == true, "the fetch brought nothing to pull");
            await IdleAsync(window);
            await PressAsync(window, workspace.SyncButton);
            await Until(() => workspace.PullReview.IsVisible && workspace.PullReview.Pull.IsEffectivelyEnabled);
            await PressAsync(window, workspace.PullReview.Pull);
            await Until(() => !workspace.IsBusy && sample.Git(sample.Local, "log", "-1", "--format=%s").Trim() == "Explain Orchard");
            await IdleAsync(window);
            Assert.Equal("src/Tree.cs", sample.Git(sample.Local, "diff", "--name-only").Trim());
            Assert.Equal("0\t0", sample.Git(sample.Local, "rev-list", "--left-right", "--count", "HEAD...@{upstream}").Trim());
        }
        finally { window.Close(); }
    }

    private static void Key(MainWindow window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
    }

    // Tab goes on until the control, or something in the list, has the focus.
    private static async Task ReachAsync(MainWindow window, Control target)
    {
        await Until(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled, $"{target.Name} cannot be used");
        await IdleAsync(window);
        for (var i = 0; i < 150 && !target.IsKeyboardFocusWithin; i++)
        {
            Key(window, PhysicalKey.Tab);
            await IdleAsync(window);
        }
        Assert.True(target.IsKeyboardFocusWithin, $"Tab does not reach {target.Name}");
    }

    private static async Task PressAsync(MainWindow window, Button button)
    {
        await ReachAsync(window, button);
        Key(window, PhysicalKey.Enter);
    }
}
