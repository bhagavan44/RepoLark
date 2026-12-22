using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// What later stages have that the first lacks, such as a hotfix made on main. The work is done in a repository that
// stands for the server, and read from a clone of it.
public sealed class GitMissingCommitTests : IDisposable
{
    private readonly RepositoryFixture _remote = new(), _local = new();
    private readonly GitReader _reader = new(GitReader.Discover()!);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public GitMissingCommitTests()
    {
        _remote.Initialize();
        Commit("main", "shared", "one\ntwo\nthree\n");
        _remote.Run("branch", "dev");
        _local.Run("clone", "--quiet", _remote.Root, ".");
    }

    public void Dispose()
    {
        _local.Dispose();
        _remote.Dispose();
    }

    private void Commit(string branch, string file, string? content = null, string? message = null)
    {
        _remote.Run("switch", "--quiet", branch);
        File.WriteAllText(Path.Combine(_remote.Root, file), content ?? file + "\n");
        _remote.Run("add", "--", file);
        _remote.Run("commit", "--quiet", "-m", message ?? file);
    }

    private void Run(string branch, params string[] arguments)
    {
        _remote.Run("switch", "--quiet", branch);
        _remote.Run(arguments);
    }

    private async Task<MissingCheck?> Check(params string[] stages)
    {
        _local.Run("fetch", "--quiet", "--prune", "origin");
        var workflow = new Workflow("w", "Test",
            (stages.Length > 0 ? stages : ["dev", "main"]).Select((branch, i) => new Stage($"s{i}", branch, 14)).ToArray());
        var state = await _reader.ReleaseStateAsync(new(_local.Root), workflow, Token);
        return await _reader.MissingCommitsAsync(new(_local.Root), state, Token);
    }

    private async Task<string> Missing(params string[] stages) =>
        string.Join(", ", (await Check(stages))!.Commits.Select(missing => missing.Commit.Subject));

    [Fact]
    public async Task AMergedReleaseLeavesNothingMissing()
    {
        Commit("dev", "a");
        Run("main", "merge", "--quiet", "--no-ff", "dev", "-m", "Release");
        Commit("dev", "b");

        Assert.Equal("", await Missing());
    }

    [Fact]
    public async Task AChangeCherryPickedForwardIsNotMissing()
    {
        Commit("dev", "a");
        Commit("dev", "b");
        Run("main", "cherry-pick", "dev");

        Assert.Equal("", await Missing());
    }

    [Fact]
    public async Task AChangeSquashedForwardIsNotMissing()
    {
        Commit("dev", "a");
        Commit("dev", "b");
        Run("main", "merge", "--quiet", "--squash", "dev");
        Run("main", "commit", "--quiet", "-m", "Release a and b");
        Commit("dev", "c");

        Assert.Equal("", await Missing());
    }

    [Fact]
    public async Task AHotfixIsMissingUntilItIsMergedBack()
    {
        Commit("main", "fix", message: "fix: hotfix");
        Commit("dev", "a");

        var found = Assert.Single((await Check())!.Commits);
        Assert.Equal(("fix: hotfix", 1), (found.Commit.Subject, found.Stage));

        Run("dev", "merge", "--quiet", "--no-ff", "main", "-m", "Back");
        Assert.Equal("", await Missing());
    }

    [Theory]
    [InlineData("cherry-pick")]
    [InlineData("squash")]
    public async Task AHotfixBroughtBackAnotherWayIsNotMissing(string way)
    {
        Commit("main", "fix", message: "fix: hotfix");
        Commit("dev", "a");
        if (way == "cherry-pick") Run("dev", "cherry-pick", "main");
        else
        {
            Run("dev", "merge", "--quiet", "--squash", "main");
            Run("dev", "commit", "--quiet", "-m", "Bring back");
        }

        Assert.Equal("", await Missing());
    }

    [Fact]
    public async Task ALineThatTheFirstStageChangedOtherwiseIsReported()
    {
        Commit("main", "shared", "one\nHOTFIX\nthree\n", "fix: on main");
        Commit("dev", "shared", "one\nrewritten\nthree\n", "feat: on dev");

        Assert.Equal("fix: on main", await Missing());
        // Nothing in the working copy or the index moved to find that out.
        Assert.Equal("", _local.Run("status", "--porcelain"));
    }

    // Its net effect is nothing, and it is listed all the same. The revert changes nothing on dev.
    [Fact]
    public async Task AHotfixRevertedOnItsOwnStageIsStillListed()
    {
        Commit("main", "fix", message: "fix: hotfix");
        Run("main", "revert", "--no-edit", "HEAD");
        Commit("main", "other");

        Assert.Equal("other, fix: hotfix", await Missing());
    }

    [Fact]
    public async Task ACommitIsListedOnceUnderTheEarliestStageThatHasIt()
    {
        _remote.Run("branch", "qa", "main");
        Commit("qa", "q", message: "fix: found on qa");
        Run("main", "merge", "--quiet", "--no-ff", "qa", "-m", "Release");
        Commit("main", "m", message: "fix: only on main");

        var found = (await Check("dev", "qa", "main"))!.Commits;

        Assert.Equal([("fix: found on qa", 1), ("fix: only on main", 2)],
            found.Select(missing => (missing.Commit.Subject, missing.Stage)));
    }

    [Fact]
    public async Task AMissingFirstStageLeavesTheNextOneInItsPlace()
    {
        _remote.Run("branch", "qa", "main");
        Commit("main", "fix", message: "fix: hotfix");

        var found = Assert.Single((await Check("develop", "qa", "main"))!.Commits);
        Assert.Equal(2, found.Stage);
        Assert.Equal(MissingCheck.None, await Check("develop", "main"));
        Assert.Equal(MissingCheck.None, await Check("main"));
    }

    [Fact]
    public async Task ACommitWithoutAParentIsReported()
    {
        _remote.Run("switch", "--quiet", "--orphan", "import");
        File.WriteAllText(Path.Combine(_remote.Root, "imported"), "imported\n");
        _remote.Run("add", "--", "imported");
        _remote.Run("commit", "--quiet", "-m", "Import");
        Run("main", "merge", "--quiet", "--allow-unrelated-histories", "--no-ff", "import", "-m", "Bring in");

        Assert.Equal("Import", await Missing());
    }

    [Fact]
    public async Task OnlyTheNewestCandidatesAreTried()
    {
        // Made in one go: one Git process for each would take minutes.
        var commits = string.Concat(Enumerable.Range(0, MissingCheck.Checked + 1).Select(i =>
            $"commit refs/heads/main\ncommitter Test <test@example.invalid> {1_700_000_000 + i} +0000\ndata 1\nx\n"
            + (i == 0 ? "from refs/heads/main^0\n" : "") + "\n"));
        _remote.Import(commits);
        Commit("main", "fix", message: "fix: hotfix");

        var check = (await Check())!;

        Assert.False(check.Complete);
        Assert.Equal("fix: hotfix", Assert.Single(check.Commits).Commit.Subject);
    }

    // Picking onto a new branch is done in the clone, which has its own branches and files.
    private GitWriter Writer()
    {
        foreach (var (name, value) in new[] { ("user.name", "Test"), ("user.email", "test@example.invalid"),
                     ("commit.gpgsign", "false"), ("core.autocrlf", "false") })
            _local.Run("config", name, value);
        return new(GitReader.Discover()!);
    }

    private string Local(params string[] arguments) => _local.Run(arguments).Trim();

    [Fact]
    public async Task MissingCommitsCanBePickedOntoANewBranchAndUndone()
    {
        Commit("main", "a", message: "fix: a");
        Commit("main", "b", message: "fix: b");
        var found = (await Check())!.Commits.Select(missing => missing.Commit.Id).Reverse().ToArray();
        var writer = Writer();
        var start = Local("rev-parse", "origin/dev");

        var made = await writer.CherryPickToNewBranchAsync(new(_local.Root), found, "cherry-pick/fixes", start, Token);

        Assert.Equal("cherry-pick/fixes", Local("branch", "--show-current"));
        Assert.Equal("fix: b\nfix: a", Local("log", "--format=%s", $"{start}..HEAD").ReplaceLineEndings("\n"));
        // The new branch follows nothing, so nothing of it can reach a stage by a push.
        Assert.Equal("", Local("for-each-ref", "--format=%(upstream)", "refs/heads/cherry-pick/fixes"));
        Assert.Equal(start, Local("rev-parse", "origin/dev"));

        await writer.UndoCreateBranchAsync(new(_local.Root), made, Token);

        Assert.Equal("main", Local("branch", "--show-current"));
        Assert.Equal("", Local("branch", "--list", "cherry-pick/fixes"));
    }

    [Fact]
    public async Task AConflictStaysToBeResolvedAndTheSameNameWorksAgainAfterAborting()
    {
        Commit("main", "shared", "one\nHOTFIX\nthree\n", "fix: on main");
        Commit("dev", "shared", "one\nrewritten\nthree\n", "feat: on dev");
        var found = (await Check())!.Commits.Select(missing => missing.Commit.Id).ToArray();
        var writer = Writer();
        var start = Local("rev-parse", "origin/dev");

        var conflict = await Assert.ThrowsAsync<ConflictsException>(() =>
            writer.CherryPickToNewBranchAsync(new(_local.Root), found, "pick", start, Token));

        Assert.Equal("main", conflict.From);
        Assert.Equal("pick", Local("branch", "--show-current"));
        Assert.Equal("shared", Local("diff", "--name-only", "--diff-filter=U"));

        _local.Run("cherry-pick", "--abort");
        _local.Run("switch", "--quiet", "main");
        await Assert.ThrowsAsync<ConflictsException>(() =>
            writer.CherryPickToNewBranchAsync(new(_local.Root), found, "pick", start, Token));
    }

    [Fact]
    public async Task APickThatCannotBeMadePutsEverythingBack()
    {
        Commit("main", "a", message: "fix: a");
        var found = (await Check())!.Commits.Select(missing => missing.Commit.Id).ToArray();
        var writer = Writer();
        var start = Local("rev-parse", "origin/dev");
        var pick = () => writer.CherryPickToNewBranchAsync(new(_local.Root), found, "pick", start, Token);

        // A file that Git does not track is where the commit would put one.
        File.WriteAllText(Path.Combine(_local.Root, "a"), "mine\n");
        await Assert.ThrowsAsync<GitException>(pick);
        Assert.Equal("main", Local("branch", "--show-current"));
        Assert.Equal("", Local("branch", "--list", "pick"));
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(_local.Root, "a")));
        File.Delete(Path.Combine(_local.Root, "a"));

        // Uncommitted changes would travel with the switch.
        File.WriteAllText(Path.Combine(_local.Root, "shared"), "mine\n");
        await Assert.ThrowsAsync<RefusedException>(pick);
        _local.Run("checkout", "--", "shared");

        _local.Run("branch", "pick", "origin/main");
        await Assert.ThrowsAsync<RefusedException>(pick);
        await Assert.ThrowsAsync<RefusedException>(() =>
            writer.CherryPickToNewBranchAsync(new(_local.Root), found, "-x", start, Token));
    }

    [Fact]
    public async Task AnOlderGitLeavesTheCheckOut()
    {
        Commit("main", "fix");
        _reader.TriesCommitsSince = new(99, 0);

        Assert.Null(await Check());
    }
}
