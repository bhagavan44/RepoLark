using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// A direct merge of one stage into the next, made in a clone of a repository that stands for the server.
public sealed class GitStageMergeTests : IDisposable
{
    private readonly RepositoryFixture _remote = new(), _local = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public GitStageMergeTests()
    {
        _remote.Initialize();
        _remote.Run("branch", "dev");
        // Somewhere else, so that both branches can be pushed to.
        _remote.Run("switch", "--quiet", "-c", "elsewhere");
        _local.Run("clone", "--quiet", _remote.Root, ".");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks"),
                     ("merge.ff", "only") })
            _local.Run("config", key, value);
        _local.Run("switch", "--quiet", "-c", "work");
    }

    public void Dispose()
    {
        _local.Dispose();
        _remote.Dispose();
    }

    private void Commit(string branch, string file, string? text = null)
    {
        _remote.Run("switch", "--quiet", branch);
        File.WriteAllText(Path.Combine(_remote.Root, file), (text ?? file) + "\n");
        _remote.Run("add", "--", file);
        _remote.Run("commit", "--quiet", "-m", file);
        _remote.Run("switch", "--quiet", "elsewhere");
    }

    private StageMerge Shown()
    {
        _local.Run("fetch", "--quiet");
        return new("origin", "dev", _local.Run("rev-parse", "origin/dev"), "main", _local.Run("rev-parse", "origin/main"));
    }

    private Task<bool> Merge(StageMerge merge) =>
        new GitRemoteSync(GitReader.Discover()!).MergeStageAsync(new(_local.Root), merge, false, null, Token);

    private string Server(string what) => _remote.Run("rev-parse", what);

    // What the user has checked out and not committed, and the working trees Git knows of.
    private string State() => string.Join("\n", _local.Run("status", "--porcelain=v2", "--branch"),
        _local.Run("worktree", "list", "--porcelain"), _local.Run("for-each-ref", "refs/heads"));

    private void Dirty()
    {
        File.WriteAllText(Path.Combine(_local.Root, "hello world.txt"), "half done\n");
        File.WriteAllText(Path.Combine(_local.Root, "new.txt"), "not added\n");
    }

    // Parallel conflict tests create lowercase repolark-merge-* directories, which also match on Windows.
    private static HashSet<string> Leftovers() => Directory.GetDirectories(Path.GetTempPath(), "RepoLark-merge-*",
        new EnumerationOptions { MatchCasing = MatchCasing.CaseSensitive, AttributesToSkip = 0, IgnoreInaccessible = false })
        .ToHashSet();

    private static void AssertNoNewLeftovers(HashSet<string> before)
    {
        Assert.Empty(Leftovers().Except(before));
    }

    [Fact]
    public async Task MergesAndPushesWithoutTouchingTheUsersFiles()
    {
        Commit("dev", "a");
        Commit("main", "other");
        var merge = Shown();
        Dirty();
        var before = State();
        var leftovers = Leftovers();

        Assert.True(await Merge(merge));

        Assert.Equal($"{merge.TargetTip} {merge.SourceTip}", _remote.Run("log", "-1", "--format=%P", "main"));
        Assert.Equal("Merge branch 'dev' into main", _remote.Run("log", "-1", "--format=%s", "main"));
        // The stage it came from is kept as it was.
        Assert.Equal(merge.SourceTip, Server("dev"));
        Assert.Equal(before, State());
        Assert.Equal("half done\n", await File.ReadAllTextAsync(Path.Combine(_local.Root, "hello world.txt"), Token));
        Assert.Equal(Server("main"), _local.Run("rev-parse", "origin/main"));
        AssertNoNewLeftovers(leftovers);
    }

    [Fact]
    public async Task ABranchThatMovedSinceItWasShownIsNotMerged()
    {
        Commit("dev", "a");
        var merge = Shown();
        Commit("dev", "b");
        _local.Run("fetch", "--quiet");
        var main = Server("main");

        Assert.False(await Merge(merge));

        Assert.Equal(main, Server("main"));
    }

    [Fact]
    public async Task ThePushIsRefusedWhenTheTargetMovedOnTheServer()
    {
        Commit("dev", "a");
        var merge = Shown();
        Commit("main", "theirs");
        var main = Server("main");

        var refused = await Assert.ThrowsAsync<SyncException>(() => Merge(merge));

        Assert.Equal(SyncFailure.Refused, refused.Kind);
        Assert.Equal(main, Server("main"));
    }

    [Fact]
    public async Task AConflictPushesNothingAndNamesTheFile()
    {
        Commit("dev", "a", "from dev");
        Commit("main", "a", "from main");
        var merge = Shown();
        Dirty();
        var before = State();
        var leftovers = Leftovers();
        var main = Server("main");

        var conflict = await Assert.ThrowsAsync<RefusedException>(() => Merge(merge));

        Assert.Equal("dev and main conflict in a. Nothing was merged or pushed.", conflict.Message);
        Assert.Equal(main, Server("main"));
        Assert.Equal(before, State());
        AssertNoNewLeftovers(leftovers);
    }

    [Theory]
    [InlineData("pre-merge-commit")]
    [InlineData("commit-msg")]
    [InlineData("pre-push")]
    public async Task AHookThatSaysNoStopsIt(string hook)
    {
        Commit("dev", "a");
        Commit("main", "other");
        var merge = Shown();
        var hooks = Directory.CreateDirectory(Path.Combine(_local.Root, ".git", "hooks")).FullName;
        var path = Path.Combine(hooks, hook);
        File.WriteAllText(path, "#!/bin/sh\necho 'not today' >&2\nexit 1\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var before = State();
        var leftovers = Leftovers();
        var main = Server("main");

        var stopped = await Assert.ThrowsAnyAsync<GitException>(() => Merge(merge));

        Assert.Contains("not today", stopped.Detail);
        Assert.Equal(main, Server("main"));
        Assert.Equal(before, State());
        AssertNoNewLeftovers(leftovers);
    }

    [Fact]
    public async Task FetchesTheRemoteByName()
    {
        _local.Run("remote", "add", "upstream", _remote.Root);
        _local.Run("switch", "--quiet", "main");
        _local.Run("config", "branch.main.remote", "upstream");
        Commit("dev", "a");

        await new GitRemoteSync(GitReader.Discover()!).FetchRemoteAsync(new(_local.Root), "origin", true, false, null, Token);

        Assert.Equal(Server("dev"), _local.Run("rev-parse", "origin/dev"));
    }
}
