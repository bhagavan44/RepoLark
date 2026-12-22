using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// What waits at each stage, as of the last fetch. The work is done in a repository that stands for the server, and
// read from a clone of it.
public sealed class GitReleaseTests : IDisposable
{
    private readonly RepositoryFixture _remote = new(), _local = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public GitReleaseTests()
    {
        _remote.Initialize();
        _remote.Run("branch", "dev");
        _local.Run("clone", "--quiet", _remote.Root, ".");
    }

    public void Dispose()
    {
        _local.Dispose();
        _remote.Dispose();
    }

    private static Workflow Workflow(params string[] branches) => new("w", "Test",
        branches.Select((branch, i) => new Stage($"s{i}", branch, 14)).ToArray());

    private static Workflow Tagged(params string[] branches) =>
        Workflow(branches) with { Release = new(true, ReleaseSettings.DefaultTagFormat) };

    private void Commit(string branch, string file, string? message = null)
    {
        _remote.Run("switch", "--quiet", branch);
        File.WriteAllText(Path.Combine(_remote.Root, file), file + "\n");
        _remote.Run("add", "--", file);
        _remote.Run("commit", "--quiet", "-m", message ?? file);
    }

    private void Run(string branch, params string[] arguments)
    {
        _remote.Run("switch", "--quiet", branch);
        _remote.Run(arguments);
    }

    private async Task<ReleaseState> Read(Workflow workflow)
    {
        _local.Run("fetch", "--quiet", "--prune", "--tags", "origin");
        return await new GitReader(GitReader.Discover()!).ReleaseStateAsync(new(_local.Root), workflow, Token);
    }

    // What waits on dev for main, with the titles listed, newest first.
    private async Task<(int, string)> Waiting()
    {
        var changes = (await Read(Workflow("dev", "main"))).Stages[0].Changes!;
        return (changes.Count, string.Join(", ", changes.Commits.Select(commit => commit.Subject)));
    }

    [Fact]
    public async Task NewCommitsWaitAndAMergeMovesThemOn()
    {
        Assert.Equal((0, ""), await Waiting());

        Commit("dev", "a");
        Commit("dev", "b");
        Assert.Equal((2, "b, a"), await Waiting());

        Run("main", "merge", "--quiet", "--no-ff", "dev", "-m", "Release");
        Assert.Equal((0, ""), await Waiting());

        // Only what came after the merge is counted.
        Commit("dev", "c");
        Assert.Equal((1, "c"), await Waiting());
    }

    [Fact]
    public async Task ACommitCherryPickedUnchangedNoLongerWaits()
    {
        Commit("dev", "a");
        Commit("dev", "b");
        Commit("main", "other");
        Run("main", "cherry-pick", "dev~1");
        Assert.Equal((1, "b"), await Waiting());

        Run("main", "cherry-pick", "dev");
        // The content differs, by the commit main has of its own, and nothing on dev is missing from it.
        Assert.Equal((0, ""), await Waiting());
    }

    [Fact]
    public async Task ASquashBringsEverythingAcrossUntilTheNextCommitAndAMergeSetsItRight()
    {
        Commit("dev", "a");
        Commit("dev", "b");
        Run("main", "merge", "--quiet", "--squash", "dev");
        Run("main", "commit", "--quiet", "-m", "Squashed");
        Assert.Equal((0, ""), await Waiting());

        // Git cannot tell that the squash holds the older two, so they are counted again.
        Commit("dev", "c");
        Assert.Equal((3, "c, b, a"), await Waiting());

        Run("main", "merge", "--quiet", "--no-ff", "dev", "-m", "Release");
        Assert.Equal((0, ""), await Waiting());
    }

    [Fact]
    public async Task OnlyFetchedRemoteBranchesAreCompared()
    {
        Commit("dev", "a");
        _local.Run("fetch", "--quiet");
        // A local branch and a tag with the remote branch's name hold nothing back.
        _local.Run("branch", "dev", "origin/main");
        _local.Run("tag", "origin/dev", "origin/main");
        Assert.Equal((1, "a"), await Waiting());
    }

    [Fact]
    public async Task APartialCloneIsNeverFetchedIntoToCompareIt()
    {
        _remote.Run("config", "uploadpack.allowFilter", "true");
        Commit("dev", "a");
        Commit("main", "m");
        using var partial = new RepositoryFixture();
        partial.Run("clone", "--quiet", "--filter=blob:none", new Uri(_remote.Root).AbsoluteUri, ".");
        var reader = new GitReader(GitReader.Discover()!);

        var state = await reader.ReleaseStateAsync(new(partial.Root), Workflow("dev", "main"), Token);
        Assert.Equal(1, state.Stages[0].Changes!.Count);

        // To tell whether one change is the same as another, Git needs contents it was not given.
        Commit("dev", "hello world.txt");
        Commit("main", "hello world.txt", "another");
        partial.Run("fetch", "--quiet");
        var missing = partial.Run("rev-list", "--objects", "--all", "--missing=print").Split('\n').Count(l => l.StartsWith('?'));
        Assert.True(missing > 0);
        await Assert.ThrowsAsync<GitException>(() =>
            reader.ReleaseStateAsync(new(partial.Root), Workflow("dev", "main"), Token));
        Assert.Equal(missing,
            partial.Run("rev-list", "--objects", "--all", "--missing=print").Split('\n').Count(l => l.StartsWith('?')));
    }

    [Fact]
    public async Task AgeIsTakenFromTheOldestWaitingCommit()
    {
        _remote.Date = "2025-03-01T00:00:00Z";
        Commit("dev", "newer");
        _remote.Date = "2025-02-01T00:00:00Z";
        Commit("dev", "older");

        var changes = (await Read(Workflow("dev", "main"))).Stages[0].Changes!;

        Assert.Equal(new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero), changes.Oldest);
    }

    [Fact]
    public async Task AMissingStageIsSkippedAndAPatternTakesTheNewestBranch()
    {
        _remote.Run("branch", "release/1");
        _remote.Run("branch", "release/2");
        _remote.Date = "2025-03-01T00:00:00Z";
        Commit("release/1", "one");
        _remote.Date = "2025-02-01T00:00:00Z";
        Commit("release/2", "two");
        Commit("dev", "a");

        var state = await Read(Workflow("dev", "qa", "release/*", "main"));

        Assert.Equal(["dev", null, "release/1", "main"], state.Stages.Select(stage => stage.Branch));
        Assert.Equal(["release/1", null, "main", null], state.Stages.Select(stage => stage.Next));
        Assert.Equal([1, null, 1, null], state.Stages.Select(stage => stage.Changes?.Count));
        Assert.Null(state.Unreleased);
    }

    [Fact]
    public async Task UnreleasedCountsFromTheHighestReleaseTagOnTheLastStage()
    {
        Commit("main", "a");
        _remote.Run("tag", "v1.9.0");
        Commit("main", "b");
        // Higher by number than by name, and made with a message of its own.
        _remote.Date = "2025-06-01T00:00:00Z";
        _remote.Run("tag", "-a", "v1.10.0", "-m", "Release");
        _remote.Run("tag", "v2.0.0-rc1");
        _remote.Run("tag", "latest");
        // A release on a branch that main does not hold.
        Commit("dev", "c");
        _remote.Run("tag", "v3.0.0");
        _remote.Date = "2025-07-01T00:00:00Z";
        Commit("main", "d", "feat: add d");
        Commit("main", "e", "fix: mend e");

        var unreleased = (await Read(Tagged("main"))).Unreleased!;

        Assert.Equal("v1.10.0", unreleased.Last!.Name);
        Assert.Equal(new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero), unreleased.Last.Date);
        Assert.Equal(["fix: mend e", "feat: add d"], unreleased.Changes.Commits.Select(commit => commit.Subject));
        Assert.Equal(2, unreleased.Changes.Count);
        Assert.Equal(new(1, 11, 0), unreleased.Suggested(CommitTitles.Conventional));
    }

    [Fact]
    public async Task ABreakingChangeInAMessageBodyRaisesMajor()
    {
        _remote.Run("tag", "v1.0.0");
        Commit("main", "a", "fix: change the shape\n\nBREAKING CHANGE: old files no longer open.");

        var unreleased = (await Read(Tagged("main"))).Unreleased!;

        Assert.Equal(new(2, 0, 0), unreleased.Suggested(CommitTitles.Conventional));
    }

    [Fact]
    public async Task WithoutAMatchingTagEverythingCountsAndATaggedTipHasNothingLeft()
    {
        Commit("main", "a");
        _remote.Run("tag", "build-7");

        var first = (await Read(Tagged("main"))).Unreleased!;
        Assert.Null(first.Last);
        Assert.Equal(2, first.Changes.Count);

        _remote.Run("tag", "v0.1.0");
        var released = (await Read(Tagged("main"))).Unreleased!;
        Assert.Equal("v0.1.0", released.Last!.Name);
        Assert.Equal(0, released.Changes.Count);
        Assert.Null(released.Suggested(CommitTitles.Conventional));
    }

    [Fact]
    public async Task WithoutTheLastStageOrARemoteThereIsNothingToCompare()
    {
        var missing = await Read(Tagged("dev", "production"));
        Assert.Equal("origin", missing.Remote);
        Assert.Null(missing.Stages[0].Changes);
        Assert.Null(missing.Stages[1].Branch);
        Assert.Null(missing.Unreleased);

        _local.Run("remote", "remove", "origin");
        var alone = await new GitReader(GitReader.Discover()!)
            .ReleaseStateAsync(new(_local.Root), Tagged("dev", "main"), Token);
        Assert.Null(alone.Remote);
        Assert.All(alone.Stages, stage => Assert.Null(stage.Branch));
        Assert.Null(alone.Unreleased);
    }
}
