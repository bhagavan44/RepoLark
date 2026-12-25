using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Two bare remotes and two clones of the first. Nothing leaves this computer.
public sealed class GitPushTests : IDisposable
{
    private readonly RepositoryFixture _origin = new();
    private readonly RepositoryFixture _fork = new();
    private readonly RepositoryFixture _other = new();
    private readonly RepositoryFixture _local = new();
    private readonly GitRemoteSync _sync = new(GitReader.Discover()!);
    private readonly GitReader _reader = new(GitReader.Discover()!);

    public GitPushTests()
    {
        foreach (var bare in new[] { _origin, _fork })
            bare.Run("init", "--bare", "--initial-branch=main", "--object-format=sha1", "--template=");
        _other.Initialize();
        _other.Run("remote", "add", "origin", _origin.Root);
        _other.Run("push", "--quiet", "--set-upstream", "origin", "main");
        _other.Run("push", "--quiet", _fork.Root, "main");
        _local.Run("clone", "--quiet", _origin.Root, ".");
        _local.Run("config", "credential.helper", "");
        // Settings that would widen or force a push that did not name everything.
        _local.Run("config", "push.default", "matching");
        _local.Run("config", "push.followTags", "true");
        _local.Run("config", "remote.origin.push", "+refs/heads/*:refs/heads/*");
        _local.Run("branch", "private");
    }

    public void Dispose()
    {
        foreach (var repository in new[] { _origin, _fork, _other, _local }) repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private Repository Local => new(_local.Root);

    private static string Commit(RepositoryFixture repository, string file)
    {
        File.WriteAllText(Path.Combine(repository.Root, file), "text\n");
        repository.Run("add", "--", file);
        repository.Run("commit", "--quiet", "-m", $"Add {file}");
        return repository.Run("rev-parse", "HEAD");
    }

    private Task<PushPlan> PlanAsync(string? remote = null, string? target = null) => _reader.PlanPushAsync(Local, remote, target, Token);

    private Task<PushResult> PushAsync(PushRequest request, CancellationToken? token = null) =>
        _sync.PushAsync(Local, request, interactive: false, null, token ?? Token);

    private Task<IReadOnlyList<PushedPlace>> CheckAsync(PushRequest request) =>
        _sync.CheckPushAsync(Local, request, interactive: false, null, Token);

    private static string Refs(RepositoryFixture repository) => repository.Run("for-each-ref", "--format=%(refname) %(objectname)");

    private string Config(string key) => _local.Run("config", "--get", key);

    private static void Hook(RepositoryFixture repository, string name, string script)
    {
        var folder = Path.Combine(repository.Root, repository.Run("rev-parse", "--git-path", "hooks"));
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, name);
        File.WriteAllText(file, "#!/bin/sh\n" + script);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public async Task TheFirstPublicationSendsTheReviewedCommitAndThenFollowsIt()
    {
        _local.Run("switch", "--quiet", "-c", "feature/new", "--no-track");
        Commit(_local, "one.txt");
        var tip = Commit(_local, "two.txt");
        _local.Run("tag", "-a", "-m", "Mine", "v1");
        var plan = await PlanAsync();
        Assert.Equal(("feature/new", tip, "origin", "feature/new"), (plan.Branch, plan.Commit, plan.Remote.Name, plan.Target));
        Assert.Equal((null, "refs/remotes/origin/feature/new", false, null), (plan.Known, plan.Tracking, plan.Follows, plan.Blocked));
        Assert.Equal((2, "Add two.txt"), (plan.Comparison.Ahead, plan.Comparison.OnlyOurs[0].Subject));

        var result = await PushAsync(plan.Request(follow: true));
        Assert.Equal(new(true), result);
        Assert.Equal(tip, _origin.Run("rev-parse", "refs/heads/feature/new"));
        Assert.Equal(("origin", "refs/heads/feature/new"), (Config("branch.feature/new.remote"), Config("branch.feature/new.merge")));
        // Nothing else went along: not the private branch, and not the tag.
        Assert.Equal(["refs/heads/feature/new", "refs/heads/main"], Refs(_origin).Split('\n').Select(line => line.Split(' ')[0]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABranchCanGoToAnotherNameOnAnotherRemote(bool follow)
    {
        _local.Run("remote", "add", "fork", _fork.Root);
        var tip = Commit(_local, "one.txt");
        // The branch follows origin/main, which stays so unless asked.
        var plan = await PlanAsync("fork", "review/login");
        Assert.Equal((true, false, "fork/review/login"), (plan.Follows, plan.FollowsTarget, plan.Destination));
        await PushAsync(plan.Request(follow));
        Assert.Equal(tip, _fork.Run("rev-parse", "refs/heads/review/login"));
        Assert.DoesNotContain("review", Refs(_origin));
        Assert.Equal(follow ? ("fork", "refs/heads/review/login") : ("origin", "refs/heads/main"),
            (Config("branch.main.remote"), Config("branch.main.merge")));
        // The same destination is known from now on.
        plan = await PlanAsync("fork", "review/login");
        Assert.Equal((tip, "fork/review/login already has every commit of main."), (plan.Known, plan.Blocked));
    }

    [Fact]
    public async Task ABranchThatFollowsAnotherNameIsPushedThere()
    {
        _local.Run("switch", "--quiet", "-c", "mine", "origin/main");
        var tip = Commit(_local, "one.txt");
        var plan = await PlanAsync();
        Assert.Equal(("main", true, 1), (plan.Target, plan.FollowsTarget, plan.Comparison.Ahead));
        await PushAsync(plan.Request(follow: false));
        Assert.Equal(tip, _origin.Run("rev-parse", "main"));
    }

    [Theory]
    [InlineData("bad..name")]
    [InlineData("-x")]
    [InlineData("+main")]
    [InlineData("a:b")]
    [InlineData("release/*")]
    [InlineData("")]
    public async Task ANameGitDoesNotAllowIsRefusedBeforeAnythingIsSent(string name)
    {
        Commit(_local, "one.txt");
        var before = Refs(_origin);
        // A plus is a letter like any other in a branch name, and never forces.
        if (name == "+main")
        {
            await PushAsync((await PlanAsync(null, name)).Request(follow: false));
            Assert.Equal(_other.Run("rev-parse", "main"), _origin.Run("rev-parse", "main"));
            return;
        }
        await Assert.ThrowsAsync<RefusedException>(() => PlanAsync(null, name));
        var request = (await PlanAsync()).Request(follow: false) with { Target = name };
        await Assert.ThrowsAsync<RefusedException>(() => PushAsync(request));
        Assert.Equal(before, Refs(_origin));
    }

    [Fact]
    public async Task ASecondCloneThatPushesFirstIsNeverOverwritten()
    {
        Commit(_local, "mine.txt");
        var request = (await PlanAsync()).Request(follow: false);
        var theirs = Commit(_other, "theirs.txt");
        _other.Run("push", "--quiet");
        Hook(_origin, "pre-receive", "echo asked >> asked.txt\n");
        var ex = await Assert.ThrowsAsync<SyncException>(() => PushAsync(request));
        Assert.Equal(SyncFailure.Refused, ex.Kind);
        Assert.Equal(theirs, _origin.Run("rev-parse", "main"));
        // Git refused it by itself, so the remote was offered nothing, once or twice.
        Assert.False(File.Exists(Path.Combine(_origin.Root, "asked.txt")));

        await _sync.FetchAsync(Local, false, false, null, Token);
        var plan = await PlanAsync();
        Assert.Equal((BranchRelation.Diverged, theirs), (plan.Comparison.Relation, plan.Known));
        Assert.NotNull(plan.Blocked);
        // What was reviewed before the fetch is no longer good for a push.
        await Assert.ThrowsAsync<RefusedException>(() => PushAsync(request));
        Assert.Equal(theirs, _origin.Run("rev-parse", "main"));
    }

    [Fact]
    public async Task ABranchThatAppearedOnTheRemoteIsNotTakenForANewOne()
    {
        _local.Run("switch", "--quiet", "-c", "topic", "--no-track");
        var plan = await PlanAsync();
        Commit(_local, "mine.txt");
        plan = await PlanAsync();
        // At an ancestor, so that Git itself would have moved it.
        _other.Run("push", "--quiet", "origin", "main:topic");
        var before = Refs(_origin);
        var ex = await Assert.ThrowsAsync<SyncException>(() => PushAsync(plan.Request(follow: true)));
        Assert.Equal(SyncFailure.Refused, ex.Kind);
        Assert.StartsWith("origin already has a branch named topic", ex.Detail);
        Assert.Equal(before, Refs(_origin));
        _local.RunExpecting(1, "config", "--get", "branch.topic.merge");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHookOnEitherSideStopsThePushAndTheBranchFollowsNothing(bool local)
    {
        _local.Run("switch", "--quiet", "-c", "topic", "--no-track");
        var tip = Commit(_local, "mine.txt");
        var before = Refs(_origin);
        // A push tells its hook what goes where.
        Hook(local ? _local : _origin, local ? "pre-push" : "pre-receive", $"echo asked >> \"{_other.Root}/asked.txt\"\ncat >&2\nexit 1\n");
        var ex = await Assert.ThrowsAsync<SyncException>(async () => await PushAsync((await PlanAsync()).Request(follow: true)));
        Assert.Equal(local ? SyncFailure.Other : SyncFailure.Refused, ex.Kind);
        Assert.Contains(tip, ex.Detail);
        Assert.Contains("refs/heads/topic", ex.Detail);
        Assert.Equal(before, Refs(_origin));
        _local.RunExpecting(1, "config", "--get", "branch.topic.merge");
        Assert.Single(File.ReadAllLines(Path.Combine(_other.Root, "asked.txt")));
    }

    [Fact]
    public async Task ACommitOrASwitchAfterTheReviewIsNotPushed()
    {
        Commit(_local, "one.txt");
        var before = Refs(_origin);
        var request = (await PlanAsync()).Request(follow: false);
        Commit(_local, "two.txt");
        Assert.EndsWith("Nothing was pushed.", (await Assert.ThrowsAsync<RefusedException>(() => PushAsync(request))).Message);
        _local.Run("reset", "--quiet", "--hard", request.Commit);
        _local.Run("switch", "--quiet", "private");
        await Assert.ThrowsAsync<RefusedException>(() => PushAsync(request));
        Assert.Equal(before, Refs(_origin));
    }

    // Stops the push once the hook on the remote runs, before or after the branch there moved.
    [Theory]
    [InlineData("pre-receive", false)]
    [InlineData("post-receive", true)]
    public async Task AStoppedPushIsUnknownUntilTheRemoteIsAsked(string hook, bool arrives)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a POSIX shell to hold the remote.");
        _local.Run("switch", "--quiet", "-c", "topic", "--no-track");
        var tip = Commit(_local, "mine.txt");
        var started = Path.Combine(_other.Root, "started");
        Hook(_origin, hook, $"echo asked >> \"{started}\"\nexec sleep 60\n");
        var request = (await PlanAsync()).Request(follow: true);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var push = PushAsync(request, stop.Token);
        while (!File.Exists(started) && !push.IsCompleted) await Task.Delay(20, Token);
        await stop.CancelAsync();
        await Assert.ThrowsAsync<PushLostException>(() => push);
        _local.RunExpecting(1, "config", "--get", "branch.topic.merge");

        var place = Assert.Single(await CheckAsync(request));
        Assert.Equal((_origin.Root, arrives ? tip : null, arrives), (place.Address, place.Tip, place.Arrived));
        // Asking sent nothing.
        Assert.Single(await File.ReadAllLinesAsync(started, Token));
        if (arrives)
        {
            Assert.Equal(tip, _local.Run("rev-parse", "origin/topic"));
            Assert.Equal(new(true), await _sync.FollowAsync(Local, request, Token));
            Assert.Equal("origin/topic", _local.Run("rev-parse", "--abbrev-ref", "@{upstream}"));
            // More on top of it still means that it arrived.
            _other.Run("fetch", "--quiet");
            _other.Run("switch", "--quiet", "topic");
            Commit(_other, "more.txt");
            Hook(_origin, hook, "exit 0\n");
            _other.Run("push", "--quiet");
            Assert.True(Assert.Single(await CheckAsync(request)).Arrived);
        }
        else
        {
            Assert.DoesNotContain("topic", Refs(_origin));
            // The user's own second try is a push like the first.
            Hook(_origin, hook, "exit 0\n");
            await PushAsync((await PlanAsync()).Request(follow: true));
            Assert.Equal(tip, _origin.Run("rev-parse", "topic"));
        }
    }

    [Theory]
    [InlineData("pre-receive", false)]
    [InlineData("post-receive", true)]
    public async Task AConnectionLostOnTheWayIsUnknownAndNotARefusal(string hook, bool arrives)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a POSIX shell to end the remote.");
        var tip = Commit(_local, "mine.txt");
        var before = _origin.Run("rev-parse", "main");
        var started = Path.Combine(_other.Root, "started");
        // The other end goes away in the middle.
        Hook(_origin, hook, $"echo asked >> \"{started}\"\nkill -9 $PPID\nsleep 1\n");
        var request = (await PlanAsync()).Request(follow: false);
        var ex = await Assert.ThrowsAsync<PushLostException>(() => PushAsync(request));
        Assert.NotEmpty(ex.Detail);
        Assert.Single(await File.ReadAllLinesAsync(started, Token));
        var place = Assert.Single(await CheckAsync(request));
        Assert.Equal((arrives ? tip : before, arrives), (place.Tip, place.Arrived));
    }

    [Fact]
    public async Task APushStoppedBeforeItBeganIsOnlyCanceled()
    {
        Commit(_local, "mine.txt");
        var request = (await PlanAsync()).Request(follow: false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PushAsync(request, new(canceled: true)));
    }

    [Fact]
    public async Task ARemoteThatRunsAProgramIsNeverPushedTo()
    {
        var command = "ext::sh -c \"touch% ran\"";
        _local.Run("config", "protocol.ext.allow", "always");
        _local.Run("remote", "add", "both", _fork.Root);
        _local.Run("remote", "set-url", "--add", "--push", "both", _fork.Root);
        _local.Run("remote", "set-url", "--add", "--push", "both", command);
        Commit(_local, "mine.txt");
        var before = Refs(_fork);
        var plan = await PlanAsync("both");
        Assert.Equal("RepoLark does not push to this remote. Its address runs a helper program.", plan.Blocked);
        var ex = await Assert.ThrowsAsync<SyncException>(() => PushAsync(plan.Request(follow: false)));
        Assert.Equal(plan.Blocked, ex.Detail);
        await Assert.ThrowsAsync<SyncException>(() => CheckAsync(plan.Request(follow: false)));
        Assert.Equal(before, Refs(_fork));
        Assert.False(File.Exists(Path.Combine(_local.Root, "ran")));
    }

    [Fact]
    public async Task AnAddressThatChangedSinceTheReviewIsNotPushedTo()
    {
        Commit(_local, "mine.txt");
        var request = (await PlanAsync()).Request(follow: false);
        _local.Run("remote", "set-url", "origin", _fork.Root);
        var before = Refs(_fork);
        await Assert.ThrowsAsync<RefusedException>(() => PushAsync(request));
        Assert.Equal(before, Refs(_fork));
    }

    [Fact]
    public async Task EveryAddressIsNamedAndOneThatRefusesDoesNotHideTheOthers()
    {
        _local.Run("remote", "set-url", "--add", "--push", "origin", _origin.Root);
        _local.Run("remote", "set-url", "--add", "--push", "origin", _fork.Root);
        var tip = Commit(_local, "mine.txt");
        Hook(_fork, "pre-receive", "exit 1\n");
        var plan = await PlanAsync();
        Assert.Equal([_origin.Root, _fork.Root], plan.Remote.PushUrls.Select(url => url.Display));
        var request = plan.Request(follow: false);
        var ex = await Assert.ThrowsAsync<PushPartlyException>(() => PushAsync(request));
        Assert.Equal($"{_origin.Root} was updated, but {_fork.Root} was not.", ex.Message);
        var places = await CheckAsync(request);
        Assert.Equal([(_origin.Root, true), (_fork.Root, false)], places.Select(place => (place.Address, place.Arrived == true)));

        // The one that is left can be pushed to again, though origin/main is up to date.
        File.Delete(Path.Combine(_fork.Root, "hooks", "pre-receive"));
        plan = await PlanAsync();
        Assert.Equal((BranchRelation.Equal, null), (plan.Comparison.Relation, plan.Blocked));
        await PushAsync(plan.Request(follow: false));
        Assert.Equal((tip, tip), (_origin.Run("rev-parse", "main"), _fork.Run("rev-parse", "main")));
    }

    [Fact]
    public async Task ARemoteWithoutCopiesOfItsBranchesIsPushedToAndSaysWhyItIsNotFollowed()
    {
        _local.Run("config", "remote.bare.url", _fork.Root);
        _local.Run("branch", "--unset-upstream");
        var tip = Commit(_local, "mine.txt");
        var plan = await PlanAsync("bare");
        Assert.Equal((null, null), (plan.Known, plan.Tracking));
        var result = await PushAsync(plan.Request(follow: true));
        Assert.Equal(new(false, "bare is set up without a copy of its branches here."), result);
        Assert.Equal(tip, _fork.Run("rev-parse", "main"));
        _local.RunExpecting(1, "config", "--get", "branch.main.merge");
    }

    [Fact]
    public async Task WithoutABranchACommitOrARemoteThereIsNothingToPlan()
    {
        _local.Run("switch", "--quiet", "--detach");
        Assert.Equal("No branch is checked out.", (await Assert.ThrowsAsync<RefusedException>(() => PlanAsync())).Message);
        _local.Run("switch", "--quiet", "--orphan", "empty");
        Assert.Equal("Make a commit first.", (await Assert.ThrowsAsync<RefusedException>(() => PlanAsync())).Message);
        _local.Run("switch", "--quiet", "main");
        _local.Run("remote", "remove", "origin");
        Assert.Equal("There is no remote to push to.", (await Assert.ThrowsAsync<RefusedException>(() => PlanAsync())).Message);
    }
}
