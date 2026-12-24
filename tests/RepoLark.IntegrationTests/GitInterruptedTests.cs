using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Work that Git, run outside RepoLark, stopped part way through.
public sealed class GitInterruptedTests : IDisposable
{
    private readonly RepositoryFixture _repo = new();
    private readonly string _outside = Directory.CreateTempSubdirectory("RepoLark-linked-").FullName;
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static GitRemoteSync Sync => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Repository Root => new(_repo.Root);

    public void Dispose()
    {
        _repo.Dispose();
        foreach (var file in new DirectoryInfo(_outside).EnumerateFiles("*", SearchOption.AllDirectories))
            file.IsReadOnly = false;
        Directory.Delete(_outside, recursive: true);
    }

    private string Git(params string[] arguments) => _repo.Run(arguments);

    private void Commit(string message, string path, string text)
    {
        File.WriteAllText(Path.Combine(_repo.Root, path), text);
        Git("add", "--", path);
        Git("commit", "--quiet", "-m", message);
    }

    // main and dev change the same line. dev has a second commit that applies cleanly. The user is on main.
    private void Diverge()
    {
        _repo.Initialize();
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks"),
                     ("core.editor", "true") })
            Git("config", key, value);
        Commit("Base", "both.txt", "base\n");
        Git("switch", "--quiet", "-c", "dev");
        Commit("Theirs", "both.txt", "theirs\n");
        Commit("More", "more.txt", "more\n");
        Git("switch", "--quiet", "main");
        Commit("Mine", "both.txt", "mine\n");
    }

    private void Resolve()
    {
        File.WriteAllText(Path.Combine(_repo.Root, "both.txt"), "resolved\n");
        Git("add", "--", "both.txt");
    }

    // Everything a refused write must leave as it was.
    private string Everything() => string.Join('\n', Git("rev-parse", "HEAD"), Git("status", "--porcelain=v2", "--branch"),
        Git("for-each-ref"), Git("ls-files", "--stage"));

    private async Task Refused(string reason, Func<Task> write)
    {
        var before = Everything();
        var operation = (await Reader.ConflictsAsync(Root, Token))?.Operation;
        Assert.Equal(reason, (await Assert.ThrowsAsync<InterruptedException>(write)).Message);
        Assert.Equal(before, Everything());
        Assert.Equal(operation, (await Reader.ConflictsAsync(Root, Token))?.Operation);
    }

    [Theory]
    [InlineData("merge", GitOperation.Merge, "Finish or abort the merge first.")]
    [InlineData("rebase", GitOperation.Rebase, "Finish or abort the rebase first.")]
    [InlineData("cherry-pick", GitOperation.CherryPick, "Finish or abort the cherry-pick first.")]
    [InlineData("revert", GitOperation.Revert, "Finish or abort the revert first.")]
    public async Task AResolvedButUnfinishedOperationRefusesCheckouts(string command, GitOperation operation, string reason)
    {
        Diverge();
        if (command == "revert") Commit("Later", "both.txt", "later\n");
        _repo.RunExpecting(1, command, command == "revert" ? "HEAD~1" : command == "cherry-pick" ? "dev~1" : "dev");
        Resolve();

        var state = (await Reader.ConflictsAsync(Root, Token))!;
        Assert.Equal((operation, 0), (state.Operation, state.Unresolved));
        Assert.Equal("both.txt", Assert.Single(state.Files).Path);

        // Git itself would switch away here and forget a cherry-pick or revert.
        await Refused(reason, () => Writer.SwitchBranchAsync(Root, "dev", Token));
        await Refused(reason, () => Writer.CreateBranchAsync(Root, "topic", Token));
        if (operation != GitOperation.Merge) await Refused(reason, () => Writer.CommitAsync(Root, "Too soon", Token));
    }

    [Fact]
    public async Task UnresolvedFilesRefuseACommit()
    {
        Diverge();
        _repo.RunExpecting(1, "merge", "dev");
        await Refused("Finish or abort the merge first.", () => Writer.CommitAsync(Root, "Too soon", Token));
    }

    [Fact]
    public async Task AStashThatDidNotApplyIsAnOrdinaryConflictUntilResolved()
    {
        Diverge();
        File.WriteAllText(Path.Combine(_repo.Root, "both.txt"), "stashed\n");
        Git("stash");
        Commit("Moved on", "both.txt", "moved\n");
        _repo.RunExpecting(1, "stash", "pop");

        Assert.Equal(GitOperation.None, (await Reader.ConflictsAsync(Root, Token))!.Operation);
        await Refused("Resolve the conflicts first.", () => Writer.CommitAsync(Root, "Too soon", Token));
        Resolve();
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
        await Writer.CommitAsync(Root, "Stash applied", Token);
    }

    [Theory]
    [InlineData("cherry-pick", GitOperation.CherryPick)]
    [InlineData("revert", GitOperation.Revert)]
    public async Task AQueueLeftByACommitMadeByHandIsStillUnderWayAndCanBeFinished(string command, GitOperation operation)
    {
        Diverge();
        if (command == "cherry-pick") _repo.RunExpecting(1, "cherry-pick", "dev~1", "dev");
        else
        {
            Commit("Added", "more.txt", "added\n");
            Commit("Later", "both.txt", "later\n");
            _repo.RunExpecting(1, "revert", "--no-edit", "HEAD~2", "HEAD~1");
        }
        Resolve();
        Git("commit", "--quiet", "-m", "By hand");

        var state = (await Reader.ConflictsAsync(Root, Token))!;
        Assert.Equal((operation, "the remaining commits", 0), (state.Operation, state.Theirs, state.Files.Count));
        Assert.True((await Sync.ReadPullStateAsync(Root, Token)).InProgress);
        await Assert.ThrowsAsync<InterruptedException>(() => Writer.SwitchBranchAsync(Root, "dev", Token));

        Assert.True(await Writer.FinishAsync(Root, Token));
        // A revert started here is left to be committed, and the next read finds nothing under way.
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
        Assert.Equal(command == "cherry-pick", File.Exists(Path.Combine(_repo.Root, "more.txt")));
    }

    [Fact]
    public async Task PatchesBeingAppliedAreNotFinishedHere()
    {
        Diverge();
        var patch = Path.Combine(_outside, "theirs.patch");
        File.WriteAllText(patch, Git("format-patch", "-1", "--stdout", "dev~1") + "\n");
        _repo.RunExpecting(128, "am", patch);

        Assert.Equal(GitOperation.Other, (await Reader.ConflictsAsync(Root, Token))!.Operation);
        await Refused("Finish or abort applying the patches first.", () => Writer.SwitchBranchAsync(Root, "dev", Token));
    }

    [Fact]
    public async Task AnUnclearRecordIsReportedAsUnknown()
    {
        Diverge();
        Directory.CreateDirectory(Path.Combine(_repo.Root, ".git", "rebase-apply"));

        Assert.Equal(GitOperation.Unknown, (await Reader.ConflictsAsync(Root, Token))!.Operation);
        await Assert.ThrowsAsync<InterruptedException>(() => Writer.SwitchBranchAsync(Root, "dev", Token));
        await Assert.ThrowsAsync<RefusedException>(() => Writer.AbortAsync(Root, Token));
    }

    [Fact]
    public async Task ALinkedWorktreeHasItsOwnState()
    {
        Diverge();
        var linked = Path.Combine(_outside, "linked");
        Git("worktree", "add", "--quiet", "-b", "other", linked, "main");
        _repo.RunExpecting(1, "-C", linked, "merge", "dev");

        var state = (await Reader.ConflictsAsync(new(linked), Token))!;
        Assert.Equal((GitOperation.Merge, "dev"), (state.Operation, state.Theirs));
        Assert.Equal(Git("-C", linked, "diff", "--name-only", "--diff-filter=U"), Assert.Single(state.Files).Path);
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
        await Writer.CreateBranchAsync(Root, "topic", Token);

        Git("-C", linked, "merge", "--abort");
        Assert.Null(await Reader.ConflictsAsync(new(linked), Token));
    }
}
