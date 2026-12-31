using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

public sealed class PullReviewTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-pull-");

    public void Dispose()
    {
        TestFolder.Delete(_root);
    }

    private static string Id(string start) => start.PadRight(40, 'a');

    private static Commit Made(string id, string subject) => new(Id(id), [], "Ana", "2026-12-20", subject);

    private static RepositoryStatus Status(int ahead, int behind) =>
        new("main", "origin/main", [], Id("0")) { Upstream = "origin/main", Ahead = ahead, Behind = behind };

    private static BranchComparison Comparison(string ours, string theirs, int ahead, bool related = true) => new(ours, theirs)
    {
        Ahead = ahead, Behind = 3,
        OnlyOurs = ahead == 0 ? [] : [Made("e1", "Keep the filter when switching views")],
        OnlyTheirs = [Made("c3", "Validate the form on blur"), Made("c2", "Show why a password is refused"), Made("c1", "Add the sign-in form")],
        Base = related ? Made("b0", "Create Orchard workspace") : null,
        Files = [new("src/auth/LoginForm.cs", "A."), new("src/auth/Password.cs", "M."), new("src/Sidebar.cs", "M."), new("docs/old.md", "D.")]
    };

    private static async Task<(MainWindow, WorkspaceView, WindowTests.Reader, RemoteWorkTests.Sync)> Open(int ahead = 0,
        ThemePreference theme = ThemePreference.Light, FileChange[]? files = null, bool related = true, PullChoice choice = PullChoice.Ask)
    {
        var reader = new WindowTests.Reader { Files = files ?? [], Branch = Status(ahead, 3) };
        reader.Compare = (ours, theirs, _) => Task.FromResult(Comparison(ours, theirs, ahead, related));
        var sync = new RemoteWorkTests.Sync { Head = Id("0"), Diverged = ahead > 0 ? "Orchard" : null };
        var window = new MainWindow(reader, new Store(), new SettingsStore { State = new() { Theme = theme, WhenDiverged = choice } })
            { RemoteSync = sync };
        window.Show();
        await window.OpenAsync(new("Projects/Orchard"));
        window.UpdateLayout();
        return (window, window.ActiveView!.Workspace, reader, sync);
    }

    private static async Task Click(MainWindow window, Button button)
    {
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var workspace = window.ActiveView!.Workspace;
        // A command that starts another has a moment between the two.
        for (var quiet = 0; quiet < 3; quiet++)
        {
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        window.UpdateLayout();
    }

    [AvaloniaFact]
    public async Task PullStartsImmediatelyAndShowsProgress()
    {
        var (window, workspace, _, sync) = await Open();
        sync.Wait = new();
        try
        {
            workspace.SyncButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Pulling…", workspace.SyncText.Text);
            Assert.False(workspace.SyncButton.IsEnabled);
            sync.Wait.SetResult();
            await WindowTests.WaitFor(() => workspace.SyncButton.IsEnabled);
            Assert.False(workspace.PullReview.IsVisible);
            Assert.StartsWith("Pulled", window.StatusBar.Message.Text);
            Assert.Single(sync.Pulled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task CompareShowsWhatIsComingAndWaits(ThemePreference theme)
    {
        var (window, workspace, reader, sync) = await Open(theme: theme, files: [new("notes.txt", "??")]);
        try
        {
            var review = workspace.PullReview;
            Assert.True(workspace.CompareButton.IsVisible);
            await Click(window, workspace.CompareButton);
            Assert.Single(sync.Fetches);
            Assert.Empty(sync.Pulled);
            Assert.True(review.IsEffectivelyVisible);
            Assert.Equal("Pull 3 commits from origin/main?", review.Title.Text);
            Assert.Equal("main moves forward from 0aaaaaa to b. Nothing is merged or rebased.", review.Body.Text);
            Assert.Equal((3, 4), (review.Compare.Theirs.ItemCount, review.Compare.Files.ItemCount));
            Assert.False(review.Compare.OursSide.IsVisible || review.Merge.IsVisible || review.Rebase.IsVisible || review.Blocked.IsVisible);
            Assert.True(review.Cancel.IsFocused);
            WindowTests.Capture(window, $"{theme}-pull-review");

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(review.IsVisible);
            Assert.True(workspace.SyncButton.IsFocused);
            Assert.Empty(sync.Pulled);

            await Click(window, workspace.CompareButton);
            await Click(window, review.Pull);
            Assert.Single(sync.Pulled);
            Assert.False(review.IsVisible);
            Assert.StartsWith("Pulled 3 commits.", window.StatusBar.Message.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ChangesInTheWayBlockThePullUntilTheyAreGone(ThemePreference theme)
    {
        var (window, workspace, reader, sync) = await Open(theme: theme, files: [new("src/Sidebar.cs", "M."), new("notes.txt", "??")]);
        try
        {
            var review = workspace.PullReview;
            await Click(window, workspace.SyncButton);
            Assert.Empty(sync.Pulled);
            Assert.False(review.IsVisible);
            Assert.Contains("would write over your changes in src/Sidebar.cs", workspace.Problem.Text);

            await Click(window, workspace.CompareButton);
            Assert.False(review.Pull.IsEnabled);
            Assert.Equal("This pull would write over your changes in src/Sidebar.cs. Commit or discard them first.", review.Blocked.Text);
            Assert.Equal("src/Sidebar.cs, Modified, you changed it", ((ComparedFile)review.Compare.Files.Items[0]!).Automation);
            WindowTests.Capture(window, $"{theme}-pull-review-overlap");

            reader.Files = [new("notes.txt", "??")];
            workspace.Changed(["src/Sidebar.cs"]);
            await WindowTests.WaitFor(() => review.Pull.IsEffectivelyEnabled);
            Assert.False(review.Blocked.IsVisible);

            // One that appears unseen stops it too.
            reader.Files = [new("docs/old.md", ".M")];
            await Click(window, review.Pull);
            Assert.Empty(sync.Pulled);
            Assert.StartsWith("Cannot pull. Nothing was changed. This pull would write over your changes in docs/old.md.", workspace.Problem.Text);
            Assert.True(review.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ADivergenceShowsBothSidesAndOpensTheirCommits(ThemePreference theme)
    {
        var (window, workspace, _, sync) = await Open(ahead: 1, theme: theme);
        try
        {
            var review = workspace.PullReview;
            await Click(window, workspace.SyncButton);
            Assert.Equal("main and origin/main have diverged", review.Title.Text);
            Assert.Equal(("Only on main: 1 commit", "Only on origin/main: 3 commits"),
                (review.Compare.OursTitle.Text, review.Compare.TheirsTitle.Text));
            Assert.Equal("Last commit in common: b0aaaaa Create Orchard workspace", review.Compare.BaseText.Text);
            Assert.False(review.Pull.IsVisible || review.Compare.FilesSide.IsVisible);
            Assert.True(review.Merge.IsEffectivelyEnabled && review.Rebase.IsEffectivelyEnabled);
            WindowTests.Capture(window, $"{theme}-compare");

            // The keyboard opens a commit in the history's own details.
            review.Compare.Theirs.SelectedIndex = 1;
            review.Compare.Theirs.ContainerFromIndex(1)!.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await WindowTests.WaitFor(() => workspace.HistoryView.Details.IsEffectivelyVisible && !workspace.IsBusy);
            window.UpdateLayout();
            Assert.Equal("Show why a password is refused", ((Commit)workspace.HistoryView.Details.DataContext!).Subject);
            Assert.True(review.IsEffectivelyVisible);
            WindowTests.Capture(window, $"{theme}-compare-commit");
            await Click(window, review.Compare.BaseButton);
            Assert.Equal("Create Orchard workspace", ((Commit)workspace.HistoryView.Details.DataContext!).Subject);

            Assert.Empty(sync.Integrations);
            Assert.Empty(sync.Pulled);
            await Click(window, review.Merge);
            Assert.False(Assert.Single(sync.Integrations));
            // It brings in what was reviewed, so nothing is fetched again.
            Assert.Single(sync.Fetches);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task BothSidesCanBeComparedWithLocalChangesAndWithoutTheRemote()
    {
        var (window, workspace, _, sync) = await Open(ahead: 1, files: [new("src/a.cs", ".M")], choice: PullChoice.Merge);
        try
        {
            Assert.False(workspace.SyncButton.IsEnabled);
            await Click(window, workspace.CompareButton);
            var review = workspace.PullReview;
            Assert.True(review.IsVisible);
            Assert.False(review.Merge.IsEnabled || review.Rebase.IsEnabled);
            Assert.EndsWith("Commit or discard your changes first.", review.Blocked.Text);
            Assert.Empty(sync.Fetches);
            WindowTests.Capture(window, "Light-compare-blocked");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UnrelatedHistoriesAreExplainedAndNotCombined()
    {
        var (window, workspace, _, _) = await Open(ahead: 1, related: false);
        try
        {
            await Click(window, workspace.SyncButton);
            var review = workspace.PullReview;
            Assert.Equal("main and origin/main share no commit", review.Title.Text);
            Assert.False(review.Pull.IsVisible || review.Merge.IsVisible || review.Rebase.IsVisible || review.Compare.BaseButton.IsVisible);
            Assert.True(review.Cancel.IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("fetch")]
    [InlineData("compare")]
    [InlineData("pull")]
    public async Task CancelingInAnyPhasePullsNothing(string phase)
    {
        var (window, workspace, reader, sync) = await Open();
        try
        {
            var review = workspace.PullReview;
            if (phase == "fetch") sync.Wait = new();
            if (phase == "compare")
                reader.Compare = async (_, _, token) =>
                {
                    await Task.Delay(Timeout.Infinite, token);
                    throw new InvalidOperationException();
                };
            if (phase == "pull")
            {
                await Click(window, workspace.CompareButton);
                reader.Hold = new();
            }
            (phase == "pull" ? review.Pull : workspace.SyncButton).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WindowTests.WaitFor(() => workspace.IsBusy && (phase != "compare" || sync.Fetches.Count == 1));
            workspace.Cancel();
            reader.Hold?.SetResult();
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            Assert.Empty(sync.Pulled);
            Assert.StartsWith("Canceled.", window.StatusBar.Message.Text);
            // What was reviewed is still there to pull.
            Assert.Equal(phase == "pull", review.IsVisible);
            Assert.Null(workspace.Problem.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ABlockedRemoteGivesTheSameReasonAsFetch()
    {
        const string reason = "RepoLark does not fetch from this remote. Its address runs a helper program.";
        var (window, workspace, _, sync) = await Open();
        try
        {
            sync.OnFetch = () => throw new SyncException(SyncFailure.Other, reason);
            await Click(window, workspace.Fetch);
            Assert.Equal(reason, workspace.Problem.Detail);
            await Click(window, workspace.SyncButton);
            Assert.Equal(("Cannot pull. Nothing was changed.", reason), (workspace.Problem.Text, workspace.Problem.Detail));
            Assert.False(workspace.PullReview.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARefusedPushStillAsksInItsOwnNotice()
    {
        var (window, workspace, reader, sync) = await Open(ahead: 1);
        try
        {
            reader.Branch = Status(1, 0);
            await workspace.LoadAsync(workspace.Repository!);
            sync.Refusals.Enqueue(new SyncException(SyncFailure.Refused, "! [rejected]"));
            sync.OnFetch = () => reader.Branch = Status(1, 3);
            await PushReviewTests.ConfirmAsync(workspace);
            Assert.True(workspace.Refused.IsVisible);
            await Click(window, workspace.Refused.Pull);
            Assert.Equal(2, workspace.PullMenu!.Items.Count);
            workspace.PullMenu.Hide();
            // Comparing takes its place for as long as it is open.
            await Click(window, workspace.CompareButton);
            Assert.False(workspace.Refused.IsVisible);
            await Click(window, workspace.PullReview.Cancel);
            Assert.True(workspace.Refused.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    // From here on with Git itself, and two clones of one bare repository.
    private string Local => Path.Combine(_root.FullName, "local");
    private string Other => Path.Combine(_root.FullName, "other");

    private string Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_TEST_FSYNC"] = "0";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_root.FullName, "empty.gitconfig");
        foreach (var argument in new[] { "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid" }.Concat(arguments))
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.Trim();
    }

    private void Commit(string folder, string file, string text)
    {
        File.WriteAllText(Path.Combine(folder, file), text);
        Git(folder, "add", "--", file);
        Git(folder, "commit", "--quiet", "-m", $"Change {file}");
    }

    private void Publish(string file, string text = "theirs\n")
    {
        Commit(Other, file, text);
        Git(Other, "push", "--quiet", "origin", "HEAD:main");
    }

    private string Tip(string folder) => Git(folder, "rev-parse", "HEAD");

    private async Task<(MainWindow, WorkspaceView)> OpenClone()
    {
        var remote = _root.CreateSubdirectory("remote.git").FullName;
        Git(remote, "init", "--quiet", "--bare", "--initial-branch=main", "--template=");
        Directory.CreateDirectory(Other);
        Git(Other, "init", "--quiet", "--initial-branch=main", "--template=");
        Git(Other, "remote", "add", "origin", remote);
        Publish("a.txt", "first\n");
        Git(_root.FullName, "clone", "--quiet", remote, Local);
        Git(Local, "config", "user.name", "Fixture");
        Git(Local, "config", "user.email", "test@example.invalid");
        Publish("a.txt", "second\n");
        Git(Local, "fetch", "--quiet");
        var window = new MainWindow(new GitReader(GitReader.Discover()!), new Store())
            { RemoteSync = new GitRemoteSync(GitReader.Discover()!) };
        window.Show();
        await window.OpenAsync(new(Local));
        window.UpdateLayout();
        return (window, window.ActiveView!.Workspace);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 4000 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    private static async Task Press(WorkspaceView workspace, Button button, Func<bool> done)
    {
        await Until(() => button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => done() && !workspace.IsBusy);
    }

    [AvaloniaFact]
    public async Task AClonePullsAndPushesWithOneClickEach()
    {
        var (window, workspace) = await OpenClone();
        try
        {
            await Press(workspace, workspace.SyncButton, () => workspace.SyncText.Text == "Up to date");
            Assert.False(workspace.PullReview.IsVisible);
            Assert.Equal(Tip(Other), Tip(Local));

            Commit(Local, "b.txt", "mine\n");
            await workspace.LoadAsync(workspace.Repository!);
            Assert.Equal("Push 1 commit", workspace.SyncText.Text);
            await Press(workspace, workspace.SyncButton, () => workspace.SyncText.Text == "Up to date");
            Assert.False(workspace.PushReview.IsVisible);
            Assert.Equal(Tip(Local), Tip(Path.Combine(_root.FullName, "remote.git")));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheReviewedCommitIsPulledEvenWhenTheRemoteHasMore()
    {
        var (window, workspace) = await OpenClone();
        try
        {
            var before = Tip(Local);
            Publish("b.txt");
            var reviewed = Tip(Other);
            File.WriteAllText(Path.Combine(Local, "notes.txt"), "mine\n");
            // Pull fetches first, so what is shown is newer than what the button counted.
            await Press(workspace, workspace.CompareButton, () => workspace.PullReview.IsVisible);
            Assert.Equal("Pull 2 commits from origin/main?", workspace.PullReview.Title.Text);
            Assert.Equal(before, Tip(Local));

            Publish("c.txt");
            await Press(workspace, workspace.PullReview.Pull, () => !workspace.PullReview.IsVisible);
            Assert.Equal(reviewed, Tip(Local));
            Assert.False(File.Exists(Path.Combine(Local, "c.txt")));
            Assert.Equal("mine\n", File.ReadAllText(Path.Combine(Local, "notes.txt")));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnUpstreamFetchedMeanwhileMustBeReviewedAgain()
    {
        var (window, workspace) = await OpenClone();
        try
        {
            var before = Tip(Local);
            await Press(workspace, workspace.CompareButton, () => workspace.PullReview.IsVisible);
            // As many commits as before, but others.
            Git(Other, "reset", "--quiet", "--hard", "HEAD~1");
            Commit(Other, "b.txt", "theirs\n");
            Git(Other, "push", "--quiet", "--force", "origin", "HEAD:main");
            Git(Local, "fetch", "--quiet");
            workspace.PullReview.Pull.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => workspace.PullReview.Again.IsVisible && !workspace.IsBusy);
            Assert.Equal(before, Tip(Local));
            Assert.False(workspace.PullReview.Pull.IsVisible);
            Assert.StartsWith("origin/main has moved since.", workspace.PullReview.Blocked.Text);

            await Press(workspace, workspace.PullReview.Again, () => workspace.PullReview.Pull.IsVisible);
            await Press(workspace, workspace.PullReview.Pull, () => !workspace.PullReview.IsVisible);
            Assert.Equal(Tip(Other), Tip(Local));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ADivergenceFoundByTheFetchIsShownAndNothingIsMerged()
    {
        var (window, workspace) = await OpenClone();
        try
        {
            // Another history of the branch, so that what was only behind is now on both sides.
            Git(Other, "commit", "--quiet", "--amend", "--allow-empty", "-m", "Rewritten");
            Git(Local, "merge", "--quiet", "--ff-only", "origin/main");
            Git(Local, "reset", "--quiet", "--soft", "HEAD~1");
            Git(Local, "commit", "--quiet", "-m", "Mine");
            await workspace.LoadAsync(workspace.Repository!);
            var before = Tip(Local);
            await Press(workspace, workspace.SyncButton, () => workspace.PullReview.IsVisible);
            Assert.True(workspace.PullReview.Merge.IsEffectivelyEnabled);
            Assert.Equal((1, 1), (workspace.PullReview.Compare.Ours.ItemCount, workspace.PullReview.Compare.Theirs.ItemCount));
            Assert.Equal(before, Tip(Local));
            await Press(workspace, workspace.PullReview.Cancel, () => !workspace.PullReview.IsVisible);
            Assert.Equal(before, Tip(Local));

            // Asked for by itself, it merges what was reviewed, then pushes.
            await Press(workspace, workspace.SyncButton, () => workspace.PullReview.IsVisible);
            await Press(workspace, workspace.PullReview.Merge, () => workspace.SyncText.Text == "Up to date");
            Assert.Equal(before, Git(Local, "rev-parse", "HEAD^1"));
            Assert.Equal(Tip(Local), Git(Local, "rev-parse", "origin/main"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnUpstreamDeletedOnTheRemoteIsExplained()
    {
        var (window, workspace) = await OpenClone();
        try
        {
            var before = Tip(Local);
            Git(Path.Combine(_root.FullName, "remote.git"), "update-ref", "-d", "refs/heads/main");
            await Press(workspace, workspace.SyncButton, () => workspace.Problem.Text != null);
            Assert.Equal("Cannot pull. Nothing was changed. The branch this one follows no longer exists.", workspace.Problem.Text);
            Assert.False(workspace.PullReview.IsVisible);
            Assert.False(workspace.SyncButton.IsEnabled);
            Assert.Equal(before, Tip(Local));
        }
        finally
        {
            window.Close();
        }
    }
}
