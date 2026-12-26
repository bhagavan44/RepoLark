using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class RefusedPushTests
{
    private static RepositoryStatus Status(int ahead, int behind) =>
        new("feature/login", "origin/feature/login", [], "a") { Upstream = "origin/feature/login", Ahead = ahead, Behind = behind };

    private static Commit[] Theirs =>
    [
        new("c3c3c3c3c3", [], "Ana", "2026-12-20", "Validate the form on blur"),
        new("c2c2c2c2c2", [], "Ana", "2026-12-19", "Show why a password is refused"),
        new("c1c1c1c1c1", [], "Ben", "2026-12-18", "Add the sign-in form")
    ];

    // Two commits to push, and a remote that refuses them because it has three of its own.
    private static async Task<(MainWindow, WindowTests.Reader, WorkspaceView, RemoteWorkTests.Sync)> Refused(
        AppSettings settings, BranchReport? branches = null, FileChange[]? files = null)
    {
        var reader = new WindowTests.Reader { Files = [], Branch = Status(2, 0), Incoming = Theirs, Report = branches };
        var sync = new RemoteWorkTests.Sync { Diverged = "Orchard" };
        sync.Refusals.Enqueue(new SyncException(SyncFailure.Refused,
            "To origin\n! [rejected] feature/login (fetch first)\nDone\nerror: failed to push\nremote: Not allowed"));
        sync.OnFetch = () =>
        {
            sync.OnFetch = null;
            (reader.Files, reader.Branch) = (files ?? [], Status(2, 3));
        };
        var window = new MainWindow(reader, new Store(), new SettingsStore { State = settings }) { RemoteSync = sync };
        window.Show();
        await window.OpenAsync(new("Projects/Orchard"));
        var workspace = window.ActiveView!.Workspace;
        await PushReviewTests.ConfirmAsync(workspace);
        window.UpdateLayout();
        return (window, reader, workspace, sync);
    }

    private static async Task Click(MainWindow window, WorkspaceView workspace, Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WindowTests.WaitFor(() => !workspace.IsBusy);
        window.UpdateLayout();
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ARefusedPushStaysUntilTheCommitsArePulledAndPushed(ThemePreference theme)
    {
        var (window, reader, workspace, sync) = await Refused(new() { Theme = theme, WhenDiverged = PullChoice.Merge });
        try
        {
            var notice = workspace.Refused;
            Assert.True(notice.IsEffectivelyVisible);
            Assert.Equal("origin has 3 commits you don't have", notice.Title.Text);
            Assert.Equal("Nothing was pushed. Your 2 commits are still safe on this computer.", notice.Body.Text);
            Assert.Equal("! [rejected] feature/login (fetch first)\nremote: Not allowed\nerror: failed to push",
                notice.Message.Text);
            Assert.Null(workspace.Problem.Text);
            Assert.False(notice.Replace.IsVisible);
            // The fetch that finds the count asks for no sign-in of its own.
            Assert.False(sync.Fetches[^1].Interactive);
            WindowTests.Capture(window, $"{theme}-refused");

            Assert.Equal("See the 3 commits", notice.See.Content);
            await Click(window, workspace, notice.See);
            Assert.True(notice.List.IsVisible);
            Assert.Equal(3, notice.Commits.ItemCount);
            Assert.Equal("Hide commits", notice.See.Content);
            WindowTests.Capture(window, $"{theme}-refused-commits");
            await Click(window, workspace, notice.See);
            Assert.False(notice.List.IsVisible);

            sync.Integrate = () =>
            {
                reader.Branch = Status(3, 0);
                return true;
            };
            await Click(window, workspace, notice.Pull);
            await WindowTests.WaitFor(() => sync.Pushes == 2 && !workspace.IsBusy);
            Assert.False(Assert.Single(sync.Integrations));
            Assert.False(notice.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task CommitsAreOnlyReplacedAfterBeingShown(ThemePreference theme)
    {
        var (window, reader, workspace, sync) = await Refused(new() { Theme = theme, AskToReplaceCommits = true });
        try
        {
            var notice = workspace.Refused;
            Assert.Equal("Replace commits on origin…", notice.Replace.Content);

            await Click(window, workspace, notice.Replace);
            Assert.Empty(sync.Replaced);
            Assert.Equal("Replace 3 commits on origin/feature/login with your 2 commits? They will no longer be on origin. "
                + "A copy is kept on this computer.", notice.Question.Text);
            Assert.Equal(3, notice.Commits.ItemCount);
            Assert.False(notice.Pull.IsVisible);
            WindowTests.Capture(window, $"{theme}-refused-replace");

            await Click(window, workspace, notice.Cancel);
            Assert.False(notice.Question.IsVisible);
            Assert.True(notice.Pull.IsVisible);

            sync.Replace = () =>
            {
                reader.Branch = Status(0, 0);
                return true;
            };
            await Click(window, workspace, notice.Replace);
            await Click(window, workspace, notice.Confirm);
            Assert.Equal("b", Assert.Single(sync.Replaced).UpstreamHead);
            Assert.False(notice.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheDefaultBranchOffersNoReplacement()
    {
        var (window, _, workspace, _) = await Refused(new() { AskToReplaceCommits = true },
            new("refs/remotes/origin/feature/login", "feature/login", []));
        try
        {
            Assert.True(workspace.Refused.IsEffectivelyVisible);
            Assert.False(workspace.Refused.Replace.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PullingIsOffWithUncommittedChangesAndSaysWhy()
    {
        var (window, _, workspace, _) = await Refused(new(), files: [new("src/a.cs", ".M")]);
        try
        {
            Assert.False(workspace.Refused.Pull.IsEnabled);
            Assert.EndsWith("Commit or discard your changes first.", workspace.Refused.Body.Text);
        }
        finally
        {
            window.Close();
        }
    }
}
