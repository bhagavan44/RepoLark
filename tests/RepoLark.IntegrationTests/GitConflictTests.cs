using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public sealed class GitConflictTests : IDisposable
{
    private readonly RepositoryFixture _repo = new();
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static GitRemoteSync Sync => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _repo.Dispose();

    private Repository Root => new(_repo.Root);
    private string At(string path) => Path.Combine(_repo.Root, path);
    private void Write(string path, string text) => File.WriteAllText(At(path), text);
    private string Read(string path) => File.ReadAllText(At(path));
    private string Status => _repo.Run("status", "--porcelain", "--untracked-files=no");
    private bool Marker(string name) => Path.Exists(Path.Combine(_repo.Root, ".git", name));
    private async Task<ConflictState> State() => (await Reader.ConflictsAsync(Root, Token))!;
    private Task Resolve(string path, ConflictSide side, bool replace = false) => Writer.ResolveAsync(Root, path, side, replace, Token);

    private Commit Head(string revision = "HEAD")
    {
        var parts = _repo.Run("rev-list", "--parents", "--max-count=1", revision).Trim().Split(' ');
        return new(parts[0], parts[1..], "Fixture", "", "");
    }

    private void Commit(string message, params (string Path, string? Text)[] files)
    {
        foreach (var (path, text) in files)
        {
            if (text == null) _repo.Run("rm", "--quiet", "--", path);
            else
            {
                Write(path, text);
                _repo.Run("add", "--", path);
            }
        }
        _repo.Run("commit", "--quiet", "-m", message);
    }

    // main and dev change the same line of one file, and main removes a file dev changes. The user is on main.
    private void Diverge()
    {
        _repo.Initialize();
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            _repo.Run("config", key, value);
        Commit("Base", ("both.txt", "a\nb\nc\n"), ("gone.txt", "x\n"));
        _repo.Run("switch", "--quiet", "-c", "dev");
        Commit("#12 Theirs", ("both.txt", "a\ntheirs\nc\n"), ("gone.txt", "x\nchanged\n"), ("only-theirs.txt", "new\n"));
        _repo.Run("switch", "--quiet", "main");
        Commit("#13 Mine", ("both.txt", "a\nmine\nc\n"), ("gone.txt", null));
    }

    private void Merge() => _repo.RunExpecting(1, "merge", "dev");

    [Fact]
    public async Task ACleanRepositoryHasNothingToResolve()
    {
        Diverge();
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
    }

    [Fact]
    public async Task ListsTheFilesOfAMergeAndWhichSideRemovedOne()
    {
        Diverge();
        Merge();
        var state = await State();
        Assert.Equal((GitOperation.Merge, "dev", 2), (state.Operation, state.Theirs, state.Unresolved));
        Assert.Equal([new("both.txt", false) { Markers = 1 }, new("gone.txt", false) { MineDeleted = true }], state.Files);
    }

    [Theory]
    [InlineData(ConflictSide.Mine, "a\nmine\nc\n", false)]
    [InlineData(ConflictSide.Theirs, "a\ntheirs\nc\n", true)]
    public async Task TakesASideAndFinishesTheMergeWithItsOwnMessage(ConflictSide side, string text, bool keepsFile)
    {
        Diverge();
        Merge();
        await Resolve("both.txt", side);
        await Resolve("gone.txt", side);
        var state = await State();
        Assert.Equal((0, 2), (state.Unresolved, state.Files.Count));
        Assert.Equal(text, Read("both.txt"));
        Assert.Equal(keepsFile, File.Exists(At("gone.txt")));

        Assert.True(await Writer.FinishAsync(Root, Token));
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
        Assert.Equal("Merge branch 'dev'", _repo.Run("log", "-1", "--format=%B").Trim());
        Assert.Equal(2, Head().Parents.Length);
        Assert.Equal("", Status);
    }

    [Theory]
    [InlineData("both.txt")]
    [InlineData("gone.txt")]
    public async Task AChoiceCanBeTakenBackAndMadeAgain(string path)
    {
        Diverge();
        Merge();
        var conflicted = Read(path);
        await Resolve(path, ConflictSide.Mine);

        await Writer.ReopenAsync(Root, path, Token);
        Assert.Contains((await State()).Files, f => f.Path == path && !f.Resolved);
        Assert.Equal(conflicted.Replace("HEAD", "ours").Replace(" dev", " theirs"), Read(path));

        await Resolve(path, ConflictSide.Theirs);
        // Changing the choice does not need it taken back first.
        await Resolve(path, ConflictSide.Mine);
        Assert.Contains((await State()).Files, f => f.Path == path && f.Resolved);
    }

    [Fact]
    public async Task AFileEditedByHandIsNotReplacedUnlessAsked()
    {
        Diverge();
        Merge();
        var edited = Read("both.txt").Replace("mine", "mine, edited");
        Write("both.txt", edited);
        await Assert.ThrowsAsync<EditedException>(() => Resolve("both.txt", ConflictSide.Theirs));
        Assert.Equal(edited, Read("both.txt"));
        Assert.Equal(2, (await State()).Unresolved);
        await Resolve("both.txt", ConflictSide.Theirs, replace: true);
        Assert.Equal("a\ntheirs\nc\n", Read("both.txt"));
    }

    [Fact]
    public async Task AFixByHandIsMarkedResolvedOnceTheMarkersAreGoneAndKeptWhenReopened()
    {
        Diverge();
        Merge();
        await Assert.ThrowsAsync<RefusedException>(() => Writer.MarkResolvedAsync(Root, "both.txt", Token));
        Write("both.txt", "a\nboth\nc\n");
        Assert.Equal(0, (await State()).Files[0].Markers);
        await Writer.MarkResolvedAsync(Root, "both.txt", Token);
        Assert.Equal(1, (await State()).Unresolved);

        await Writer.ReopenAsync(Root, "both.txt", Token);
        Assert.Equal(2, (await State()).Unresolved);
        Assert.Equal("a\nboth\nc\n", Read("both.txt"));
    }

    [Fact]
    public async Task FinishWaitsForEveryFileAndAbortPutsEverythingBack()
    {
        Diverge();
        var head = _repo.Run("rev-parse", "HEAD");
        Merge();
        await Resolve("both.txt", ConflictSide.Theirs);
        await Assert.ThrowsAsync<RefusedException>(() => Writer.FinishAsync(Root, Token));
        await Writer.AbortAsync(Root, Token);
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
        Assert.Equal(head, _repo.Run("rev-parse", "HEAD"));
        Assert.Equal("", Status);
        Assert.Equal("a\nmine\nc\n", Read("both.txt"));
    }

    [Theory]
    [InlineData(ConflictSide.Mine, "a\nmine\nc\n")]
    [InlineData(ConflictSide.Theirs, "a\ntheirs\nc\n")]
    public async Task InARebaseMineIsStillTheUsersCommit(ConflictSide side, string text)
    {
        Diverge();
        _repo.RunExpecting(1, "rebase", "dev");
        var state = await State();
        Assert.Equal((GitOperation.Rebase, "dev", 1, 1), (state.Operation, state.Theirs, state.Step, state.Steps));
        // The file the user removed was changed on dev.
        Assert.True(state.Files.Single(f => f.Path == "gone.txt").MineDeleted);

        await Resolve("both.txt", side);
        await Resolve("gone.txt", side);
        Assert.Equal(text, Read("both.txt"));
        Assert.True(await Writer.FinishAsync(Root, Token));
        Assert.False(Marker("rebase-merge"));
        // A subject starting with # is kept, unless nothing was left of the commit.
        Assert.Equal(side == ConflictSide.Mine ? "#13 Mine" : "#12 Theirs", _repo.Run("log", "-1", "--format=%s"));
        Assert.Equal("main", _repo.Run("branch", "--show-current"));
        Assert.Equal("", Status);
    }

    [Fact]
    public async Task ARebaseStopsAgainForEachCommitThatConflicts()
    {
        Diverge();
        Commit("Mine again", ("both.txt", "a\nmine again\nc\n"));
        _repo.RunExpecting(1, "rebase", "dev");
        await Resolve("both.txt", ConflictSide.Theirs);
        await Resolve("gone.txt", ConflictSide.Theirs);
        Assert.False(await Writer.FinishAsync(Root, Token));
        var state = await State();
        Assert.Equal((2, 2, 1), (state.Step, state.Steps, state.Unresolved));
        await Resolve("both.txt", ConflictSide.Mine);
        Assert.True(await Writer.FinishAsync(Root, Token));
        Assert.Equal("a\nmine again\nc\n", Read("both.txt"));
    }

    [Fact]
    public async Task ACherryPickThatConflictsRemembersWhereTheUserWas()
    {
        Diverge();
        var picked = Head("dev");
        _repo.Run("branch", "release", "main");
        var error = await Assert.ThrowsAsync<ConflictsException>(() => Writer.CherryPickAsync(Root, picked, "release", Token));
        Assert.Equal("main", error.From);
    }

    [Theory]
    [InlineData(ConflictSide.Theirs, 2)]
    [InlineData(ConflictSide.Mine, 1)]
    public async Task ACherryPickIsCommittedOrSkippedWhenNothingIsLeftOfIt(ConflictSide side, int commitsAfter)
    {
        Diverge();
        var dev = Head("dev");
        _repo.Run("branch", "release", "main");
        await Assert.ThrowsAsync<ConflictsException>(() => Writer.CherryPickAsync(Root, dev, "release", Token));
        Assert.Equal("release", _repo.Run("branch", "--show-current"));
        var state = await State();
        Assert.Equal((GitOperation.CherryPick, dev.Id[..8]), (state.Operation, state.Theirs));
        await Resolve("both.txt", side);
        await Resolve("gone.txt", side);
        // Keeping all of mine would leave only the new file, so take that away too.
        if (side == ConflictSide.Mine) _repo.Run("rm", "--quiet", "--force", "only-theirs.txt");

        Assert.True(await Writer.FinishAsync(Root, Token));
        Assert.False(Marker("CHERRY_PICK_HEAD"));
        if (side == ConflictSide.Theirs) Assert.Equal("#12 Theirs", _repo.Run("log", "-1", "--format=%s"));
        Assert.Equal((commitsAfter - 1).ToString(), _repo.Run("rev-list", "--count", "main..release"));
        Assert.Equal("", Status);
    }

    [Fact]
    public async Task ARevertIsLeftStagedWhenFinishedAndUndoneWhenAborted()
    {
        Diverge();
        var mine = Head();
        Commit("Later", ("both.txt", "a\nlater\nc\n"));
        var head = _repo.Run("rev-parse", "HEAD");
        await Assert.ThrowsAsync<ConflictsException>(() => Writer.RevertAsync(Root, mine, Token));
        Assert.Equal(GitOperation.Revert, (await State()).Operation);
        await Writer.AbortAsync(Root, Token);
        Assert.Equal("", Status);
        Assert.Equal("a\nlater\nc\n", Read("both.txt"));

        await Assert.ThrowsAsync<ConflictsException>(() => Writer.RevertAsync(Root, mine, Token));
        await Resolve("both.txt", ConflictSide.Theirs);
        Assert.True(await Writer.FinishAsync(Root, Token));
        Assert.Equal(head, _repo.Run("rev-parse", "HEAD"));
        Assert.False(Marker("REVERT_HEAD"));
        Assert.Equal("A  gone.txt", Status.Split('\n').Single(line => line.Contains("gone.txt")).Trim());
    }

    [Fact]
    public async Task AStashThatDoesNotApplyHasFilesButNothingToAbort()
    {
        Diverge();
        Write("both.txt", "a\nstashed\nc\n");
        _repo.Run("stash", "push", "--quiet");
        Commit("Later", ("both.txt", "a\nlater\nc\n"));
        _repo.RunExpecting(1, "stash", "pop");
        var state = await State();
        Assert.Equal((GitOperation.None, 1), (state.Operation, state.Unresolved));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.AbortAsync(Root, Token));
        await Resolve("both.txt", ConflictSide.Theirs);
        Assert.Equal("a\nstashed\nc\n", Read("both.txt"));
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
    }

    // origin/main is where dev is, so main has diverged from the branch it follows.
    private async Task<PullState> Diverged()
    {
        Diverge();
        _repo.Run("remote", "add", "origin", At("nowhere"));
        _repo.Run("update-ref", "refs/remotes/origin/main", "dev");
        _repo.Run("branch", "--quiet", "--set-upstream-to=origin/main", "main");
        return await Sync.ReadPullStateAsync(Root, Token);
    }

    [Theory]
    [InlineData(false, GitOperation.Merge)]
    [InlineData(true, GitOperation.Rebase)]
    public async Task PullingADivergedBranchStopsOnConflicts(bool rebase, GitOperation operation)
    {
        var state = await Diverged();
        Assert.False(await Sync.IntegrateAsync(Root, state, rebase, Token));
        Assert.Equal(operation, (await State()).Operation);
        Assert.Equal("dev", (await State()).Theirs); // A local branch at the commit is named first.
        // One commit of the user's is replayed, however many lines Git's own list has for it.
        Assert.Equal((rebase ? 1 : (int?)null, rebase ? 1 : (int?)null), ((await State()).Step, (await State()).Steps));
        await Writer.AbortAsync(Root, Token);
        Assert.Equal(state, await Sync.ReadPullStateAsync(Root, Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PullingADivergedBranchWithoutConflictsBringsBothSidesTogether(bool rebase)
    {
        _repo.Initialize();
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false") })
            _repo.Run("config", key, value);
        _repo.Run("switch", "--quiet", "-c", "dev");
        Commit("Theirs", ("theirs.txt", "theirs\n"));
        _repo.Run("switch", "--quiet", "main");
        Commit("Mine", ("mine.txt", "mine\n"));
        _repo.Run("remote", "add", "origin", At("nowhere"));
        _repo.Run("update-ref", "refs/remotes/origin/main", "dev");
        _repo.Run("branch", "--quiet", "--set-upstream-to=origin/main", "main");
        var state = await Sync.ReadPullStateAsync(Root, Token);

        Assert.True(await Sync.IntegrateAsync(Root, state, rebase, Token));
        var after = await Sync.ReadPullStateAsync(Root, Token);
        Assert.Equal((rebase ? 1 : 2, 0), (after.Ahead, after.Behind));
        Assert.Equal(rebase ? "Mine" : "Merge remote-tracking branch 'origin/main'", _repo.Run("log", "-1", "--format=%s"));
    }

    [Theory]
    [InlineData("changes")]
    [InlineData("ignored file")]
    [InlineData("moved")]
    public async Task ADivergedPullThatWouldLoseSomethingDoesNothing(string why)
    {
        var state = await Diverged();
        if (why == "changes")
        {
            Write("both.txt", "edited\n");
            state = await Sync.ReadPullStateAsync(Root, Token);
        }
        if (why == "ignored file")
        {
            Directory.CreateDirectory(At(".git/info"));
            File.AppendAllText(At(".git/info/exclude"), "only-theirs.txt\n");
            Write("only-theirs.txt", "mine\n");
        }
        if (why == "moved") Commit("Later", ("later.txt", "later\n"));
        var head = _repo.Run("rev-parse", "HEAD");

        if (why == "moved") Assert.Null(await Sync.IntegrateAsync(Root, state, false, Token));
        else await Assert.ThrowsAsync<RefusedException>(() => Sync.IntegrateAsync(Root, state, true, Token));
        Assert.Equal(head, _repo.Run("rev-parse", "HEAD"));
        Assert.False(Marker("MERGE_HEAD"));
        if (why == "ignored file") Assert.Equal("mine\n", Read("only-theirs.txt"));
    }
}
