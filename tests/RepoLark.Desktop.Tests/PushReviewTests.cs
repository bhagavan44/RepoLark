using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

public sealed class PushReviewTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-push-");

    public void Dispose()
    {
        TestFolder.Delete(_root);
    }

    private static string Id(string start) => start.PadRight(40, 'a');

    private static Commit Made(string id, string subject) => new(Id(id), [], "Ana", "2026-12-20", subject);

    private static GitRemote Remote(string name, bool chosen, params string[] push) =>
        new(name, [RemoteAddress.Parse(push[0])], push.Select(RemoteAddress.Parse).ToArray()) { IsDefault = chosen };

    private static readonly GitRemote Origin = Remote("origin", true, "https://me:s3cret@github.com/acme/orchard.git");
    private static readonly GitRemote Fork = Remote("my_fork", false, "git@github.com:me/orchard.git");
    private static readonly GitRemote Mirrors = Remote("origin", true, "https://me:s3cret@github.com/acme/orchard.git", "ssh://git@backup.example/orchard.git");

    // A branch with two commits to push, to the branch it follows or to a new one.
    private static PushPlan Plan(GitRemote remote, string target, bool known, bool follows = true, int behind = 0, params GitRemote[] remotes) =>
        new("feature/login", Id("0"), remotes.Length == 0 ? [remote] : remotes, remote, target, new(Id("0"), known ? Id("b") : "")
        {
            Ahead = 2, Behind = behind,
            OnlyOurs = [Made("e2", "Keep the filter when switching views"), Made("e1", "Validate the form on blur")],
            OnlyTheirs = behind == 0 ? [] : [Made("c1", "Show why a password is refused")],
            Base = known ? Made("d0", "Create Orchard workspace") : null
        })
        {
            Known = known ? Id("b") : null, Tracking = $"refs/remotes/{remote.Name}/{target}",
            Follows = follows, FollowsTarget = follows && remote.Name == "origin" && target == "feature/login"
        };

    private static RepositoryStatus Status(bool follows, int ahead = 2, int behind = 0) => follows
        ? new("feature/login", "origin/feature/login", [], Id("0")) { Upstream = "origin/feature/login", Ahead = ahead, Behind = behind }
        : new("feature/login", "No upstream", [], Id("0"));

    private static async Task<(MainWindow, WorkspaceView, WindowTests.Reader, RemoteWorkTests.Sync)> Open(bool follows,
        Func<string?, string?, PushPlan> plan, ThemePreference theme = ThemePreference.Light, double height = 800)
    {
        var reader = new WindowTests.Reader { Files = [], Branch = Status(follows), Plan = plan };
        var sync = new RemoteWorkTests.Sync { Head = Id("0") };
        var window = new MainWindow(reader, new Store(), new SettingsStore { State = new() { Theme = theme } })
            { RemoteSync = sync, Height = height };
        window.Show();
        await window.OpenAsync(new("Projects/Orchard"));
        window.UpdateLayout();
        return (window, window.ActiveView!.Workspace, reader, sync);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    private static async Task Press(WorkspaceView workspace, Button button, Func<bool> done)
    {
        await Until(() => button.IsEffectivelyEnabled && button.IsEffectivelyVisible);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => done() && !workspace.IsBusy);
    }

    private static Task ReviewAsync(WorkspaceView workspace) =>
        Press(workspace, workspace.CompareButton.IsVisible ? workspace.CompareButton : workspace.SyncButton,
            () => workspace.PushReview.Push.IsEffectivelyVisible);

    // Reviews what the sync button would push, and pushes it.
    internal static async Task ConfirmAsync(WorkspaceView workspace)
    {
        await ReviewAsync(workspace);
        workspace.PushReview.Push.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        // Something can follow the push at once, such as another read.
        for (var quiet = 0; quiet < 3; quiet++)
        {
            await Until(() => !workspace.IsBusy);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaFact]
    public async Task PushStartsImmediatelyAndShowsProgress()
    {
        var (window, workspace, _, sync) = await Open(true, (_, _) => Plan(Origin, "feature/login", known: true));
        var pending = new TaskCompletionSource<PushResult>();
        sync.OnPush = (_, token) => pending.Task.WaitAsync(token);
        try
        {
            workspace.SyncButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Pushing…", workspace.SyncText.Text);
            Assert.False(workspace.SyncButton.IsEnabled);
            await Until(() => sync.Pushes == 1);
            Assert.False(Assert.Single(sync.Requests).Follow);
            pending.SetResult(new PushResult(false));
            await WindowTests.WaitFor(() => workspace.SyncButton.IsEnabled);
            Assert.False(workspace.PushReview.IsVisible);
            Assert.StartsWith("Pushed", window.StatusBar.Message.Text);
            Assert.Single(sync.Requests);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task PushShowsWhatGoesOutAndWaits(ThemePreference theme)
    {
        var (window, workspace, reader, sync) = await Open(true, (_, target) => Plan(Origin, target ?? "feature/login", known: true), theme);
        try
        {
            var review = workspace.PushReview;
            await ReviewAsync(workspace);
            Assert.Empty(sync.Requests);
            Assert.Empty(sync.Fetches);
            Assert.Equal("Push 2 commits to origin/feature/login?", review.Title.Text);
            Assert.Equal("feature/login on origin (github.com/acme/orchard) moves forward from baaaaaa to 0aaaaaa.", review.Body.Text);
            Assert.Equal(2, review.Compare.Ours.ItemCount);
            // One remote leaves nothing to choose, and what is followed already needs no box.
            Assert.False(review.RemoteBox.IsVisible || review.FollowBox.IsVisible || review.Compare.TheirsSide.IsVisible);
            Assert.True(review.Cancel.IsFocused);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-push-review");

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(review.IsVisible);
            Assert.True(workspace.SyncButton.IsFocused);
            Assert.Empty(sync.Requests);

            await ReviewAsync(workspace);
            sync.OnPush = (_, _) =>
            {
                reader.Branch = Status(true, ahead: 0);
                return Task.FromResult(new PushResult(false));
            };
            await Press(workspace, review.Push, () => !review.IsVisible);
            var request = Assert.Single(sync.Requests);
            Assert.Equal((Id("0"), "origin", "feature/login", Id("b"), false),
                (request.Commit, request.Remote, request.Target, request.Known, request.Follow));
            Assert.StartsWith("Pushed.", window.StatusBar.Message.Text);
            Assert.Null(workspace.Problem.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task TheFirstPublicationLetsTheUserChooseWhere(ThemePreference theme)
    {
        var (window, workspace, reader, sync) = await Open(false, (remote, target) =>
            Plan(remote == "my_fork" ? Fork : Origin, target ?? "feature/login", known: target == "taken", follows: false,
                behind: target == "taken" ? 1 : 0, Origin, Fork), theme);
        try
        {
            var review = workspace.PushReview;
            await ReviewAsync(workspace);
            Assert.Equal("Publish feature/login to origin/feature/login?", review.Title.Text);
            Assert.Equal("Commit 0aaaaaa goes to a new branch, feature/login, on origin (github.com/acme/orchard).", review.Body.Text);
            Assert.True(review.RemoteBox.IsVisible && review.FollowBox.IsVisible && review.FollowBox.IsChecked == true);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-publish-review");

            // Nothing can be pushed until the new destination was read.
            review.RemoteBox.SelectedIndex = 1;
            Assert.False(review.Push.IsEnabled);
            await Until(() => review.Push.IsEnabled);
            Assert.Equal("Publish feature/login to my_fork/feature/login?", review.Title.Text);
            Assert.Equal("Follow my_fork/feature/login, so Pull and Push use it", review.FollowText.Text);

            foreach (var (name, problem) in new[]
                     {
                         ("", "Enter a branch name."), ("a..b", "Git does not allow a branch named a..b."),
                         ("-x", "Git does not allow a branch named -x.")
                     })
            {
                review.TargetBox.Text = name;
                Assert.Equal(problem, review.TargetProblem.Text);
                Assert.False(review.Push.IsEnabled);
            }

            // One that has commits of its own is compared and not pushed to.
            review.TargetBox.Text = "taken";
            await Until(() => review.Blocked.IsVisible);
            Assert.Equal("feature/login and my_fork/taken have diverged", review.Title.Text);
            Assert.True(review.Compare.OursSide.IsVisible && review.Compare.TheirsSide.IsVisible);
            Assert.False(review.Push.IsVisible);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-push-diverged");

            review.TargetBox.Text = "review/login";
            await Until(() => review.Push is { IsVisible: true, IsEnabled: true });
            review.FollowBox.IsChecked = false;
            review.TargetBox.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Until(() => sync.Requests.Count == 1 && !workspace.IsBusy);
            Assert.Equal(("my_fork", "review/login", null, false),
                (sync.Requests[0].Remote, sync.Requests[0].Target, sync.Requests[0].Known, sync.Requests[0].Follow));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ABranchOfTheRemoteInTheWayOfANewOneIsNamed()
    {
        // The fake's origin has fix/grid-input-hardening.
        var (window, workspace, _, _) = await Open(false, (_, target) => Plan(Origin, target ?? "feature/login", known: false, follows: false));
        try
        {
            await ReviewAsync(workspace);
            workspace.PushReview.TargetBox.Text = "fix";
            await Until(() => workspace.PushReview.TargetProblem.Text?.Contains("fix/grid-input-hardening") == true);
            Assert.False(workspace.PushReview.Push.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task SeveralAddressesAreAllNamedWithoutTheirPasswords(ThemePreference theme)
    {
        var (window, workspace, _, sync) = await Open(true, (_, _) => Plan(Mirrors, "feature/login", known: true), theme, height: 600);
        try
        {
            var review = workspace.PushReview;
            await ReviewAsync(workspace);
            Assert.EndsWith("The push goes to 2 addresses: github.com/acme/orchard, backup.example/orchard. "
                + "Git updates them one by one, so some can have the commits when others do not.", review.Body.Text);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-push-addresses");

            sync.OnPush = (_, _) => throw new PushPartlyException(["github.com/acme/orchard"], ["backup.example/orchard"], "! [remote rejected]");
            await Press(workspace, review.Push, () => review.Problem.IsVisible);
            Assert.Equal("github.com/acme/orchard was updated, but backup.example/orchard was not.", review.Problem.Text);
            Assert.False(workspace.Refused.IsVisible);
            Assert.Single(sync.Requests);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ABlockedRemoteSaysWhyAndOffersNoPush()
    {
        var blocked = Remote("origin", true, "ext::sh -c s3cret");
        var (window, workspace, _, _) = await Open(true, (_, _) => Plan(blocked, "feature/login", known: true));
        try
        {
            await Press(workspace, workspace.SyncButton, () => workspace.PushReview.IsVisible);
            Assert.Equal("RepoLark does not push to this remote. Its address runs a helper program.", workspace.PushReview.Blocked.Text);
            Assert.False(workspace.PushReview.Push.IsVisible);
            Assert.DoesNotContain("s3cret", workspace.PushReview.Body.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACommitClosesTheReviewAndAFetchAsksForAnother()
    {
        var known = "b";
        var (window, workspace, reader, sync) = await Open(true, (_, _) => Plan(Origin, "feature/login", known: true) with { Known = Id(known) });
        try
        {
            var review = workspace.PushReview;
            await ReviewAsync(workspace);
            known = "c";
            reader.RefCommits = new() { ["refs/remotes/origin/feature/login"] = Id(known) };
            workspace.Changed(null);
            await Until(() => review.Again.IsVisible);
            Assert.StartsWith("origin/feature/login has moved since.", review.Blocked.Text);
            Assert.False(review.Push.IsVisible);
            await Press(workspace, review.Again, () => review.Push.IsVisible);

            // Seen only when the push looks once more.
            reader.Branch = Status(true) with { Head = Id("9") };
            await Press(workspace, review.Push, () => !review.IsVisible);
            Assert.Equal("Cannot push. The branch changed since you reviewed it. Nothing was pushed.", workspace.Problem.Text);
            Assert.Empty(sync.Requests);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light, true)]
    [InlineData(ThemePreference.Dark, false)]
    public async Task APushThatWasCutOffIsCheckedBeforeAnotherAndNeverRepeatedByItself(ThemePreference theme, bool arrived)
    {
        var (window, workspace, reader, sync) = await Open(false, (_, target) => Plan(Origin, target ?? "feature/login", known: false, follows: false), theme);
        try
        {
            var review = workspace.PushReview;
            await ReviewAsync(workspace);
            sync.OnPush = async (_, token) =>
            {
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { }
                throw new PushLostException("");
            };
            review.Push.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => sync.Requests.Count == 1);
            workspace.Cancel();
            await Until(() => review.Check.IsEffectivelyVisible && !workspace.IsBusy);
            Assert.Equal("Outcome unknown", ((ActivityViewModel)window.StatusBar.Activity.DataContext!).Finished[0].State);
            Assert.Null(workspace.Problem.Text);
            Assert.False(review.Push.IsVisible || review.Problem.IsVisible || workspace.Refused.IsVisible);
            Assert.True(review.Cancel.IsFocused);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-push-unknown");

            // Closing it forgets nothing, and a remote that cannot be asked settles nothing.
            await Press(workspace, review.Cancel, () => !review.IsVisible);
            await Press(workspace, workspace.SyncButton, () => review.Check.IsEffectivelyVisible);
            Assert.StartsWith("Cannot check the remote", workspace.Problem.Text);
            Assert.Single(sync.Checks);

            sync.OnCheck = () =>
            {
                if (arrived) reader.Branch = Status(true, ahead: 0);
                return [new("github.com/acme/orchard", arrived ? Id("0") : null, arrived)];
            };
            await Press(workspace, review.Check, () => arrived ? workspace.Bar.IsVisible : review.Note.IsVisible);
            Assert.Equal(arrived ? 1 : 0, sync.Followed.Count);
            Assert.Single(sync.Requests);
            if (arrived)
            {
                Assert.Equal("The last push arrived. origin has 0aaaaaa.", workspace.BarText.Text);
                Assert.False(review.IsVisible);
                return;
            }
            Assert.Equal("The last push did not arrive. origin has no branch feature/login.", review.Note.Text);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-push-not-arrived");
            sync.OnPush = null;
            await Press(workspace, review.Push, () => !review.IsVisible);
            Assert.Equal((2, 2), (sync.Requests.Count, sync.Checks.Count));
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class Renamer(Action<string, string> rename) : IRefEditor
    {
        public Task<RenamedBranch> RenameBranchAsync(Repository trustedRoot, BranchRename request, CancellationToken token)
        {
            rename(request.Name, request.To);
            return Task.FromResult(new RenamedBranch(request.Name, request.To, request.Tip));
        }

        public Task UndoRenameBranchAsync(Repository trustedRoot, RenamedBranch renamed, CancellationToken token)
        {
            rename(renamed.Name, renamed.From);
            return Task.CompletedTask;
        }

        public Task<DeletedBranch> DeleteMissingAsync(Repository trustedRoot, string baseRef, string baseTip,
            LocalBranch branch, CancellationToken token) => throw new NotSupportedException();
        public Task<DeletedBranch> DeleteBranchAsync(Repository trustedRoot, string baseRef, LocalBranch branch, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<string> CreateTagAsync(Repository trustedRoot, TagRequest request, CancellationToken token) =>
            throw new NotSupportedException();
        public Task DeleteTagAsync(Repository trustedRoot, string name, string holds, CancellationToken token) =>
            throw new NotSupportedException();
        public Task RestoreTagAsync(Repository trustedRoot, string name, string holds, CancellationToken token) =>
            throw new NotSupportedException();
    }

    [AvaloniaFact]
    public async Task ACutOffPushIsStillCheckedAfterTheBranchIsRenamed()
    {
        var (window, workspace, reader, sync) = await Open(false, (_, target) => Plan(Origin, target ?? "feature/login", known: false, follows: false));
        try
        {
            void Name(string from, string to)
            {
                reader.Branch = Status(false) with { Branch = to };
                reader.Report = new("refs/remotes/origin/main", "main", [new(to, Id("0"))]);
            }
            Name("", "feature/login");
            workspace.RefEditor = new Renamer(Name);
            var review = workspace.PushReview;
            workspace.Nav.SelectedIndex = 2;
            await Press(workspace, workspace.Refresh, () => BranchTests.Rows(workspace.Branches.Locals).Count() == 1);
            await ReviewAsync(workspace);
            sync.OnPush = (_, _) => throw new PushLostException("");
            await Press(workspace, review.Push, () => review.Check.IsEffectivelyVisible);

            workspace.AskForName("feature/login", null);
            workspace.RefForm.NameBox.Text = "feature/sign-in";
            await Press(workspace, workspace.RefForm.Accept, () => !workspace.RefForm.IsVisible);
            Assert.True(review.Check.IsEffectivelyVisible);
            await Press(workspace, review.Cancel, () => !review.IsVisible);

            sync.OnCheck = () => [new("github.com/acme/orchard", Id("0"), true)];
            await Press(workspace, workspace.SyncButton, () => sync.Followed.Count == 1);
            // It is the same push to the same place, and the branch that follows it has its new name.
            Assert.Equal(("feature/sign-in", "feature/login"), (sync.Followed[0].Branch, sync.Followed[0].Target));
            Assert.Single(sync.Requests);
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData(true, true, "The last push arrived. github.com/a has 0aaaaaa. backup.example/a has 0aaaaaa.")]
    [InlineData(true, false, "The last push may have arrived in part. github.com/a has 0aaaaaa. backup.example/a is at caaaaaa.")]
    [InlineData(false, null, "The last push may have arrived in part. github.com/a is at caaaaaa. "
        + "backup.example/a is at caaaaaa, a commit that is not here, so nobody can say.")]
    public void EveryAddressIsAccountedFor(bool? first, bool? second, string said) =>
        Assert.Equal(said, WorkspaceView.Outcome(new("topic", Id("0"), "origin", "topic"),
            [new("github.com/a", Id(first == true ? "0" : "c"), first), new("backup.example/a", Id(second == true ? "0" : "c"), second)]));

    [AvaloniaFact]
    public async Task ARefusalByAnotherRemoteIsShownInTheReviewAndFetchesThatRemote()
    {
        var (window, workspace, _, sync) = await Open(true, (remote, target) =>
            Plan(remote == "my_fork" ? Fork : Origin, target ?? "feature/login", known: remote != "my_fork", remotes: [Origin, Fork]));
        try
        {
            var review = workspace.PushReview;
            await ReviewAsync(workspace);
            review.RemoteBox.SelectedIndex = 1;
            await Until(() => review.Push.IsEnabled);
            // The branch follows something, so another is followed only when asked.
            Assert.True(review.FollowBox.IsVisible && review.FollowBox.IsChecked == false);
            sync.Refusals.Enqueue(new SyncException(SyncFailure.Refused, "! [remote rejected] (hook declined)"));
            await Press(workspace, review.Push, () => review.Problem.IsVisible);
            Assert.Equal(("The remote refused the push.", "! [remote rejected] (hook declined)"), (review.Problem.Text, review.Problem.Detail));
            Assert.EndsWith(" my_fork", Assert.Single(sync.RemotesFetched));
            Assert.Empty(sync.Fetches);
            Assert.False(workspace.Refused.IsVisible);
            Assert.Single(sync.Requests);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task APushThatWorkedIsNotReportedAsFailedWhenTheBranchCannotFollow()
    {
        var (window, workspace, _, sync) = await Open(false, (_, _) => Plan(Origin, "feature/login", known: false, follows: false));
        try
        {
            await ReviewAsync(workspace);
            sync.OnPush = (_, _) => Task.FromResult(new PushResult(false, "error: could not lock config file"));
            await Press(workspace, workspace.PushReview.Push, () => !workspace.PushReview.IsVisible);
            Assert.StartsWith("Published the branch.", window.StatusBar.Message.Text);
            Assert.Equal(("feature/login was pushed, but it does not follow origin/feature/login.", "error: could not lock config file"),
                (workspace.Problem.Text, workspace.Problem.Detail));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CommitAndPushOpensTheReviewWhenALineCannotSayItAll(bool severalRemotes)
    {
        var (window, workspace, reader, sync) = await Open(!severalRemotes, (_, target) => severalRemotes
            ? Plan(Origin, target ?? "feature/login", known: false, follows: false, remotes: [Origin, Fork]) with { Commit = "11111111" }
            : Plan(Mirrors, "feature/login", known: true) with { Commit = "11111111" });
        try
        {
            (reader.Files, reader.BranchMoves) = ([new("a.txt", "A.")], true);
            await workspace.LoadAsync(workspace.Repository!);
            workspace.LocalView.CommitSubject.Text = "Add a";
            await Press(workspace, workspace.LocalView.CommitPushButton, () => workspace.PushReview.IsVisible);
            Assert.Equal("Committed 1 file to feature/login, but did not push.", workspace.BarText.Text);
            Assert.Empty(sync.Requests);
            await Press(workspace, workspace.PushReview.Push, () => !workspace.PushReview.IsVisible);
            Assert.Equal("11111111", Assert.Single(sync.Requests).Commit);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACutOffPushAfterACommitIsNotCalledUnpushedAndOffersNoUndo()
    {
        var (window, workspace, reader, sync) = await Open(true, (_, _) => Plan(Origin, "feature/login", known: true) with { Commit = "11111111" });
        try
        {
            (reader.Files, reader.BranchMoves) = ([new("a.txt", "A.")], true);
            await workspace.LoadAsync(workspace.Repository!);
            workspace.LocalView.CommitSubject.Text = "Add a";
            await Press(workspace, workspace.LocalView.CommitPushButton, () => workspace.BarAction.IsVisible);
            sync.OnPush = (_, _) => throw new PushLostException("fatal: the remote end hung up unexpectedly");
            await Press(workspace, workspace.BarAction, () => workspace.BarDismiss.IsVisible);
            Assert.EndsWith("Whether the push arrived is not known yet.", workspace.BarText.Text);
            Assert.False(workspace.BarAction.IsVisible);
            Assert.Equal("fatal: the remote end hung up unexpectedly", workspace.PushReview.Problem.Detail);
        }
        finally
        {
            window.Close();
        }
    }

    // From here on with Git itself: a bare repository, and two worktrees of one clone.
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

    [AvaloniaFact]
    public async Task APublishedBranchIsFollowedAndEveryTabOfTheRepositoryKnows()
    {
        var remote = _root.CreateSubdirectory("remote.git").FullName;
        var local = Path.Combine(_root.FullName, "local");
        var linked = Path.Combine(_root.FullName, "linked");
        Git(remote, "init", "--quiet", "--bare", "--initial-branch=main", "--template=");
        Git(_root.FullName, "init", "--quiet", "--initial-branch=main", "--template=", local);
        Git(local, "commit", "--quiet", "--allow-empty", "-m", "Start");
        Git(local, "remote", "add", "origin", remote);
        Git(local, "push", "--quiet", "--set-upstream", "origin", "main");
        Git(local, "worktree", "add", "--quiet", "-b", "side", linked);
        // It follows the branch that the other tab is about to push to.
        Git(local, "switch", "--quiet", "-c", "topic");
        Git(local, "commit", "--quiet", "--allow-empty", "-m", "Mine");
        Git(linked, "branch", "--quiet", "--set-upstream-to=origin/main");

        var window = new MainWindow(new GitReader(GitReader.Discover()!), new Store()) { RemoteSync = new GitRemoteSync(GitReader.Discover()!) };
        window.Show();
        try
        {
            await window.OpenAsync(new(linked));
            var sibling = window.ActiveView!.Workspace;
            await Until(() => sibling.SyncText.Text == "Up to date" && !sibling.IsBusy);
            await window.OpenAsync(new(local));
            var workspace = window.ActiveView!.Workspace;
            await ReviewAsync(workspace);
            Assert.Equal("Publish topic to origin/topic?", workspace.PushReview.Title.Text);
            await Press(workspace, workspace.PushReview.Push, () => workspace.SyncText.Text == "Up to date");
            var tip = Git(local, "rev-parse", "HEAD");
            Assert.Equal(tip, Git(remote, "rev-parse", "refs/heads/topic"));
            Assert.Equal("origin/topic", Git(local, "rev-parse", "--abbrev-ref", "@{upstream}"));

            // The next commit goes to main, which the other worktree follows.
            Git(local, "commit", "--quiet", "--allow-empty", "-m", "Next");
            await workspace.LoadAsync(workspace.Repository!);
            await ReviewAsync(workspace);
            workspace.PushReview.TargetBox.Text = "main";
            await Until(() => workspace.PushReview.Title.Text == "Push 2 commits to origin/main?");
            await Press(workspace, workspace.PushReview.Push, () => !workspace.PushReview.IsVisible);
            window.OpenFolder(linked);
            await Until(() => sibling.SyncText.Text == "Pull 2 commits" && !sibling.IsBusy);
            Assert.Equal("origin/topic", Git(local, "rev-parse", "--abbrev-ref", "@{upstream}"));
        }
        finally
        {
            window.Close();
        }
    }
}
