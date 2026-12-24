using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitCreateBranchTests
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string PathOf(RepositoryFixture repo, string name) => Path.Combine(repo.Root, name);

    private static string Commit(RepositoryFixture repo, string path, string text)
    {
        File.WriteAllText(PathOf(repo, path), text);
        repo.Run("add", "--", path);
        repo.Run("commit", "-m", path);
        return repo.Run("rev-parse", "HEAD");
    }

    private static void Configure(RepositoryFixture repo)
    {
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks"),
                     // The app never relies on this, so the tests ask for what it must not do by itself.
                     ("branch.autoSetupMerge", "always") })
            repo.Run("config", key, value);
    }

    // main has two commits and is checked out. origin/topic and the tag v1 are elsewhere. Returns the first commit.
    private static (Repository Root, string First) Prepare(RepositoryFixture remote, RepositoryFixture local)
    {
        remote.Initialize();
        remote.Run("switch", "--quiet", "-c", "topic");
        Commit(remote, "topic.txt", "topic\n");
        remote.Run("switch", "--quiet", "main");
        local.Run("clone", "--quiet", remote.Root, ".");
        Configure(local);
        var first = local.Run("rev-parse", "HEAD");
        local.Run("tag", "-a", "-m", "one", "v1");
        Commit(local, "later.txt", "later\n");
        return (new(local.Root), first);
    }

    // Everything a refusal must leave alone.
    private static string State(RepositoryFixture repo) => string.Join('\n',
        repo.Run("for-each-ref"), repo.Run("rev-parse", "--symbolic-full-name", "HEAD"), repo.Run("status", "--porcelain"),
        repo.Run("stash", "list"), File.ReadAllText(PathOf(repo, ".git/config")), File.ReadAllText(PathOf(repo, ".git/HEAD")));

    [Fact]
    public async Task ReadsTheCommitEachRefIsAt()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, first) = Prepare(remote, local);
        local.Run("tag", "tree", "HEAD^{tree}");

        var commits = (await Reader.RefsAsync(root, Token)).Commits;
        Assert.Equal(local.Run("rev-parse", "HEAD"), commits["refs/heads/main"]);
        Assert.Equal(remote.Run("rev-parse", "topic"), commits["refs/remotes/origin/topic"]);
        Assert.Equal(first, commits["refs/tags/v1"]); // The tag's own object is not the commit.
        Assert.False(commits.ContainsKey("refs/tags/tree"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MakesABranchAtACommitInTheHistory(bool switching)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, first) = Prepare(remote, local);
        var before = State(local);

        var created = await Writer.CreateBranchAtAsync(root, new("old/start", new(first)) { Switch = switching }, Token);
        Assert.Equal(new CreatedBranch("old/start", first, switching ? new("old/start", "main", false) : null), created);
        Assert.Equal(first, local.Run("rev-parse", "refs/heads/old/start"));
        Assert.Equal(switching ? "old/start" : "main", local.Run("branch", "--show-current"));
        Assert.Equal(!switching, File.Exists(PathOf(local, "later.txt")));
        local.RunExpecting(1, "config", "branch.old/start.merge");

        await Writer.UndoCreateBranchAtAsync(root, created, Token);
        Assert.Equal(before, State(local));
        Assert.Equal("later\n", File.ReadAllText(PathOf(local, "later.txt")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ChecksOutARemoteBranchAndFollowsItOnlyWhenAsked(bool follow, bool switching)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, _) = Prepare(remote, local);
        // A local branch that looks like the remote one must not be what is followed.
        local.Run("branch", "origin/topic");
        var before = State(local);
        const string start = "refs/remotes/origin/topic";
        var tip = (await Reader.RefsAsync(root, Token)).Commits[start];

        var created = await Writer.CreateBranchAtAsync(root,
            new("topic", new(tip, start)) { Switch = switching, Follow = follow }, Token);
        Assert.Equal((follow, null), (created.Follows, created.Problem));
        Assert.Equal(tip, local.Run("rev-parse", "refs/heads/topic"));
        Assert.Equal(switching ? "topic" : "main", local.Run("branch", "--show-current"));
        Assert.Equal(follow ? start : "", local.Run("for-each-ref", "--format=%(upstream)", "refs/heads/topic"));

        await Writer.UndoCreateBranchAtAsync(root, created, Token);
        Assert.Equal(before, State(local));
    }

    [Theory]
    [InlineData("main")]
    [InlineData("main/more")]
    [InlineData("two words")]
    [InlineData("-f")]
    [InlineData("release/*")]
    [InlineData("a@{1}")]
    public async Task ANameThatCannotBeUsedChangesNothing(string name)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, first) = Prepare(remote, local);
        var before = State(local);

        foreach (var switching in new[] { false, true })
            await Assert.ThrowsAsync<RefusedException>(() =>
                Writer.CreateBranchAtAsync(root, new(name, new(first)) { Switch = switching }, Token));
        Assert.Equal(before, State(local));
    }

    [Theory]
    [InlineData("refs/remotes/origin/topic", "moved")]
    [InlineData("refs/remotes/origin/topic", "gone")]
    [InlineData("refs/tags/v1", "moved")]
    public async Task AStartThatIsNoLongerWhatWasShownIsRefused(string start, string since)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, _) = Prepare(remote, local);
        var tip = (await Reader.RefsAsync(root, Token)).Commits[start];
        if (since == "gone") local.Run("update-ref", "-d", start);
        else local.Run("update-ref", start, local.Run("rev-parse", "main"));
        var before = State(local);

        var refused = await Assert.ThrowsAsync<RefusedException>(() =>
            Writer.CreateBranchAtAsync(root, new("mine", new(tip, start)) { Switch = true }, Token));
        Assert.Contains(since == "gone" ? "no longer in this repository" : "has moved", refused.Message);
        Assert.Equal(before, State(local));
    }

    [Fact]
    public async Task ACommitThatIsNotThereIsRefused()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var root = new Repository(repo.Root);
        await Assert.ThrowsAsync<RefusedException>(() =>
            Writer.CreateBranchAtAsync(root, new("mine", new(new string('1', 40))), Token));
        // Neither a file's ID nor a name in place of an ID is a commit.
        await Assert.ThrowsAsync<RefusedException>(() =>
            Writer.CreateBranchAtAsync(root, new("mine", new(repo.Run("rev-parse", "HEAD:hello world.txt"))), Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => Writer.CreateBranchAtAsync(root, new("mine", new("main")), Token));
        Assert.Equal("main", repo.Run("branch", "--format=%(refname:short)"));
    }

    [Fact]
    public async Task ADetachedHeadIsComeBackTo()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, first) = Prepare(remote, local);
        local.Run("switch", "--quiet", "--detach", "HEAD");
        var before = State(local);
        var from = local.Run("rev-parse", "HEAD");

        var created = await Writer.CreateBranchAtAsync(root, new("mine", new(first)) { Switch = true }, Token);
        Assert.Equal(new BranchSwitch("mine", from, true), created.Switched);
        Assert.Equal("refs/heads/mine", local.Run("symbolic-ref", "HEAD"));
        await Writer.UndoCreateBranchAtAsync(root, created, Token);
        Assert.Equal(before, State(local));
    }

    [Theory]
    [InlineData("main")] // The branch HEAD already names, which has no commit yet.
    [InlineData("other")]
    public async Task ARepositoryWithoutCommitsTakesARemoteBranch(string name)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        remote.Initialize();
        local.Run("init", "--quiet", "--initial-branch=main", "--object-format=sha1", "--template=");
        Configure(local);
        local.Run("remote", "add", "origin", remote.Root);
        local.Run("fetch", "--quiet");
        var root = new Repository(local.Root);
        const string start = "refs/remotes/origin/main";
        var request = new BranchRequest(name, new((await Reader.RefsAsync(root, Token)).Commits[start], start))
        {
            Switch = true, Follow = true
        };

        // A file of the user's in the way stops it.
        File.WriteAllText(PathOf(local, "hello world.txt"), "mine\n");
        await Assert.ThrowsAsync<GitException>(() => Writer.CreateBranchAtAsync(root, request, Token));
        Assert.Equal("mine\n", File.ReadAllText(PathOf(local, "hello world.txt")));
        Assert.Equal("", local.Run("for-each-ref", "refs/heads"));
        File.Delete(PathOf(local, "hello world.txt"));

        // Made without its files, it would look as if they had all been deleted.
        if (name == "main")
            await Assert.ThrowsAsync<RefusedException>(() =>
                Writer.CreateBranchAtAsync(root, request with { Switch = false }, Token));

        var created = await Writer.CreateBranchAtAsync(root, request, Token);
        Assert.Equal((true, false), (created.Follows, created.Switched!.CanUndo));
        Assert.Equal(name, local.Run("branch", "--show-current"));
        Assert.Equal("first\n", File.ReadAllText(PathOf(local, "hello world.txt")));
        Assert.Equal("", local.Run("status", "--porcelain"));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.UndoCreateBranchAtAsync(root, created, Token));
        Assert.Equal(name, local.Run("branch", "--show-current"));
    }

    [Fact]
    public async Task ABranchInAnotherWorktreeIsLeftToIt()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, first) = Prepare(remote, local);
        local.Run("branch", "busy");
        var tree = local.Root + "-tree";
        local.Run("worktree", "add", "--quiet", tree, "busy");
        try
        {
            var refused = await Assert.ThrowsAsync<RefusedException>(() => Writer.SwitchBranchAsync(root, "busy", Token));
            Assert.StartsWith("busy is checked out in ", refused.Message);
            Assert.EndsWith(Path.GetFileName(tree) + ".", refused.Message);
            Assert.Equal("main", local.Run("branch", "--show-current"));

            // A branch without a commit has no ref, so only the worktree says it is taken.
            local.Run("-C", tree, "symbolic-ref", "HEAD", "refs/heads/unborn");
            var before = State(local);
            foreach (var switching in new[] { false, true })
                await Assert.ThrowsAsync<RefusedException>(() =>
                    Writer.CreateBranchAtAsync(root, new("unborn", new(first)) { Switch = switching }, Token));
            Assert.Equal(before, State(local));

            // Once another worktree has the new branch, undo leaves it.
            var created = await Writer.CreateBranchAtAsync(root, new("shared", new(first)), Token);
            local.Run("-C", tree, "switch", "--quiet", "--discard-changes", "shared");
            await Assert.ThrowsAsync<RefusedException>(() => Writer.UndoCreateBranchAtAsync(root, created, Token));
            Assert.Equal(first, local.Run("rev-parse", "refs/heads/shared"));
        }
        finally
        {
            local.Run("worktree", "remove", "--force", tree);
        }
    }

    [Fact]
    public async Task ABranchThatMovedSinceTheListIsNotSwitchedTo()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, first) = Prepare(remote, local);
        local.Run("branch", "open", first);
        var listed = (await Reader.BranchesAsync(root, Token)).Branches.Single(b => b.Name == "open").Tip;
        local.Run("branch", "--force", "open", "main");
        var before = State(local);

        await Assert.ThrowsAsync<RefusedException>(() => Writer.SwitchBranchAsync(root, "open", Token, listed));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.SwitchBranchAsync(root, "missing", Token));
        Assert.Equal(before, State(local));
        await Writer.SwitchBranchAsync(root, "open", Token, local.Run("rev-parse", "open"));
        Assert.Equal("open", local.Run("branch", "--show-current"));
    }

    [Fact]
    public async Task ATagOfTheSameNameDoesNotConfuseASwitch()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, first) = Prepare(remote, local);
        local.Run("branch", "open", first);
        local.Run("tag", "main", first);
        local.Run("tag", "open", "refs/heads/main");

        var switched = await Writer.SwitchBranchAsync(root, "open", Token);
        Assert.Equal(new BranchSwitch("open", "main", false), switched);
        Assert.Equal(first, local.Run("rev-parse", "HEAD"));
        await Writer.UndoSwitchAsync(root, switched, Token);
        Assert.Equal("refs/heads/main", local.Run("symbolic-ref", "HEAD"));
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("staged")]
    [InlineData("untracked")]
    [InlineData("ignored")]
    public async Task ChangesInTheWayStopItAndAreKept(string kind)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, first) = Prepare(remote, local);
        const string start = "refs/remotes/origin/topic";
        var request = new BranchRequest("mine", new(first)) { Switch = true };
        var file = "later.txt"; // Not there at the first commit.
        if (kind is "untracked" or "ignored")
        {
            file = "topic.txt"; // Only there on origin/topic.
            request = request with { Start = new(remote.Run("rev-parse", "topic"), start) };
            Directory.CreateDirectory(PathOf(local, ".git/info"));
            if (kind == "ignored") File.AppendAllText(PathOf(local, ".git/info/exclude"), "topic.txt\n");
        }
        File.WriteAllText(PathOf(local, file), "mine\n");
        if (kind == "staged") local.Run("add", "--", file);
        var before = State(local);

        var refused = await Assert.ThrowsAsync<GitException>(() => Writer.CreateBranchAtAsync(root, request, Token));
        Assert.Contains(file, refused.Detail);
        Assert.Equal(before, State(local));
        Assert.Equal("mine\n", File.ReadAllText(PathOf(local, file)));
    }

    [Fact]
    public async Task OneOfTwoEditsIsCommittedOnAFeatureBranchAndTheOtherComesBack()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        Configure(repo);
        Commit(repo, "one.txt", "one\n");
        var main = Commit(repo, "two.txt", "two\n");
        var root = new Repository(repo.Root);
        File.WriteAllText(PathOf(repo, "one.txt"), "one, edited\n");
        File.WriteAllText(PathOf(repo, "two.txt"), "two, edited\n");

        var created = await Writer.CreateBranchAtAsync(root, new("feature/one", new(main, "refs/heads/main")) { Switch = true }, Token);
        var status = await Reader.ReadAsync(root, Token);
        await Writer.StageAsync(root, [status.Files.Single(f => f.Path == "one.txt")], Token);
        await Writer.CommitAsync(root, "feat: edit one", Token);
        // It has a commit now, so undo leaves it alone.
        await Assert.ThrowsAsync<RefusedException>(() => Writer.UndoCreateBranchAtAsync(root, created, Token));
        await Writer.SwitchBranchAsync(root, "main", Token, main);

        Assert.Equal("refs/heads/main", repo.Run("symbolic-ref", "HEAD"));
        Assert.Equal(main, repo.Run("rev-parse", "HEAD"));
        Assert.Equal(main, repo.Run("rev-parse", "feature/one^"));
        Assert.Equal("one.txt", repo.Run("diff-tree", "-r", "--name-only", "--no-commit-id", "feature/one"));
        Assert.Equal("hello world.txt\none.txt\ntwo.txt", repo.Run("ls-tree", "-r", "--name-only", "feature/one").ReplaceLineEndings("\n"));
        Assert.Equal("one, edited", repo.Run("cat-file", "blob", "feature/one:one.txt"));
        Assert.Equal("two", repo.Run("cat-file", "blob", "feature/one:two.txt"));
        Assert.Equal("one", repo.Run("cat-file", "blob", "main:one.txt"));
        Assert.Equal("one\n", File.ReadAllText(PathOf(repo, "one.txt")));
        Assert.Equal("two, edited\n", File.ReadAllText(PathOf(repo, "two.txt")));
        Assert.Equal("two.txt", repo.Run("diff", "--name-only"));
        Assert.Equal("", repo.Run("diff", "--cached", "--name-only"));
        Assert.Equal("", repo.Run("stash", "list"));
    }

    [Fact]
    public async Task AHookThatFailsAfterwardsIsReportedWithoutHidingTheSwitch()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, first) = Prepare(remote, local);
        var hook = PathOf(local, ".git/hooks/post-checkout");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, "#!/bin/sh\necho \"not happy\" >&2\nexit 3\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var created = await Writer.CreateBranchAtAsync(root, new("mine", new(first)) { Switch = true }, Token);
        Assert.Equal("not happy", created.Problem);
        Assert.Equal("mine", local.Run("branch", "--show-current"));
        var switched = await Writer.SwitchBranchAsync(root, "main", Token);
        Assert.Equal("not happy", switched.Problem);
        Assert.Equal("main", local.Run("branch", "--show-current"));
    }

    [Fact]
    public async Task ARemoteWithoutAFetchRuleIsNotFollowedButTheBranchIsMade()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, _) = Prepare(remote, local);
        local.Run("config", "--unset-all", "remote.origin.fetch");
        const string start = "refs/remotes/origin/topic";
        var tip = remote.Run("rev-parse", "topic");

        var created = await Writer.CreateBranchAtAsync(root, new("topic", new(tip, start)) { Follow = true }, Token);
        Assert.False(created.Follows);
        Assert.NotEmpty(created.Problem!);
        Assert.Equal(tip, local.Run("rev-parse", "refs/heads/topic"));
    }

    [Fact]
    public async Task NothingIsMadeWhileAMergeIsStopped()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var (root, first) = Prepare(remote, local);
        local.Run("merge", "--no-commit", "--no-ff", "origin/topic");
        var before = State(local);

        await Assert.ThrowsAsync<InterruptedException>(() =>
            Writer.CreateBranchAtAsync(root, new("mine", new(first)) { Switch = true }, Token));
        Assert.Equal(before, State(local));
    }

    [Fact]
    public async Task ACanceledRequestMakesNothing()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Writer.CreateBranchAtAsync(new(repo.Root),
            new("mine", new(repo.Run("rev-parse", "HEAD"))) { Switch = true }, canceled.Token));
        Assert.Equal("main", repo.Run("branch", "--format=%(refname:short)"));
    }
}
