using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitBranchTests
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void Commit(RepositoryFixture repo, string path, string text)
    {
        File.WriteAllText(Path.Combine(repo.Root, path), text);
        repo.Run("add", "--", path);
        repo.Run("commit", "-m", path);
    }

    private static void Configure(RepositoryFixture repo)
    {
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            repo.Run("config", key, value);
    }

    // A clone, so that origin/HEAD names main. "done" is on main already and "open" is not.
    private static Repository Prepare(RepositoryFixture remote, RepositoryFixture local)
    {
        remote.Initialize();
        local.Run("clone", "--quiet", remote.Root, ".");
        Configure(local);
        local.Run("branch", "done");
        local.Run("branch", "--set-upstream-to=origin/main", "done");
        local.Run("config", "branch.done.description", "Old work");
        local.Run("switch", "--quiet", "-c", "open");
        Commit(local, "open.txt", "open\n");
        local.Run("switch", "--quiet", "main");
        Commit(local, "unpushed.txt", "unpushed\n");
        return new(local.Root);
    }

    private static string Branches(RepositoryFixture repo) => repo.Run("for-each-ref", "--format=%(refname:short)", "refs/heads")
        .ReplaceLineEndings(" ").Trim();

    [Fact]
    public async Task ComparesEachBranchWithTheRemotesDefault()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);

        var report = await Reader.BranchesAsync(root, Token);
        Assert.Equal(("refs/remotes/origin/main", "main"), (report.Base, report.BaseName));
        var byName = report.Branches.ToDictionary(b => b.Name);
        Assert.Equal((1, 0), (byName["main"].Ahead, byName["main"].Behind));
        Assert.Equal((0, 0), (byName["done"].BaseAhead, byName["done"].BaseBehind));
        Assert.Equal((1, 0), (byName["open"].BaseAhead, byName["open"].BaseBehind));
        Assert.Null(byName["open"].Upstream);
        Assert.NotNull(byName["main"].Worktree);
        Assert.Equal(["done"], report.Merged("main").Select(b => b.Name));
    }

    [Fact]
    public async Task WithoutADefaultBranchNothingCountsAsMerged()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        repo.Run("branch", "other");

        var report = await Reader.BranchesAsync(new(repo.Root), Token);
        Assert.Null(report.Base);
        Assert.Empty(report.Merged("main"));
        Assert.All(report.Branches, b => Assert.Null(b.BaseAhead));
    }

    [Fact]
    public async Task DeletesMergedBranchesAndBringsThemBackWithTheirSettings()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var report = await Reader.BranchesAsync(root, Token);
        var config = local.Run("config", "--local", "--get-regexp", @"^branch\.done\.");

        var deleted = await Writer.DeleteMergedAsync(root, report.Base!, report.Merged("main"), Token);
        Assert.Equal("done", Assert.Single(deleted).Name);
        Assert.Equal("main open", Branches(local));
        local.RunExpecting(1, "config", "--local", "--get-regexp", @"^branch\.done\.");

        Assert.Empty(await Writer.RestoreBranchesAsync(root, deleted, Token));
        Assert.Equal("done main open", Branches(local));
        Assert.Equal(config, local.Run("config", "--local", "--get-regexp", @"^branch\.done\."));

        // A branch of the same name made since is not written over.
        Assert.Equal(["done"], await Writer.RestoreBranchesAsync(root, deleted, Token));
    }

    [Theory]
    [InlineData("new commit")]
    [InlineData("checked out")]
    [InlineData("other worktree")]
    [InlineData("not merged")]
    public async Task LeavesABranchThatIsNoLongerSafeToDelete(string since)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var report = await Reader.BranchesAsync(root, Token);
        var listed = report.Merged("main");
        var elsewhere = local.Root + "-tree";

        if (since == "new commit")
        {
            local.Run("switch", "--quiet", "done");
            Commit(local, "late.txt", "late\n");
            local.Run("switch", "--quiet", "main");
        }
        else if (since == "checked out") local.Run("switch", "--quiet", "done");
        else if (since == "other worktree") local.Run("worktree", "add", "--quiet", elsewhere, "done");
        // A list that wrongly names an unmerged branch is checked again.
        else listed = report.Branches.Where(b => b.Name == "open").ToArray();

        try
        {
            Assert.Empty(await Writer.DeleteMergedAsync(root, report.Base!, listed, Token));
            Assert.Equal("done main open", Branches(local));
        }
        finally
        {
            if (since == "other worktree") local.Run("worktree", "remove", "--force", elsewhere);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchKeepsChangesAndUndoGoesBack(bool detached)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        if (detached) local.Run("switch", "--quiet", "--detach");
        var from = detached ? local.Run("rev-parse", "HEAD") : "main";
        File.WriteAllText(Path.Combine(local.Root, "notes.txt"), "mine\n");

        var switched = await Writer.SwitchBranchAsync(root, "open", Token);
        Assert.Equal(new BranchSwitch("open", from, detached), switched);
        Assert.Equal("open", local.Run("branch", "--show-current"));
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(local.Root, "notes.txt")));

        await Writer.UndoSwitchAsync(root, switched, Token);
        Assert.Equal(detached ? "" : "main", local.Run("branch", "--show-current"));
        if (detached) Assert.Equal(from, local.Run("rev-parse", "HEAD"));
    }

    [Fact]
    public async Task ANewBranchTakesTheChangesAndUndoRemovesIt()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        File.WriteAllText(Path.Combine(local.Root, "unpushed.txt"), "staged\n");
        local.Run("add", "--", "unpushed.txt");
        File.WriteAllText(Path.Combine(local.Root, "unpushed.txt"), "edited\n");
        File.WriteAllText(Path.Combine(local.Root, "notes.txt"), "mine\n");
        var status = local.Run("status", "--porcelain");
        var head = local.Run("rev-parse", "HEAD");

        var created = await Writer.CreateBranchAsync(root, "feature/moved", Token);
        Assert.Equal(new NewBranch(new("feature/moved", "main", false), head), created);
        Assert.Equal("feature/moved", local.Run("branch", "--show-current"));
        Assert.Equal(status, local.Run("status", "--porcelain"));
        Assert.Equal(head, local.Run("rev-parse", "HEAD"));
        // It follows nothing, so the first push publishes it.
        local.RunExpecting(1, "config", "branch.feature/moved.remote");

        await Writer.UndoCreateBranchAsync(root, created, Token);
        Assert.Equal("main", local.Run("branch", "--show-current"));
        Assert.Equal("done main open", Branches(local));
        Assert.Equal(status, local.Run("status", "--porcelain"));
    }

    [Theory]
    [InlineData("open")]
    [InlineData("two words")]
    [InlineData("-f")]
    [InlineData("release/*")]
    public async Task ANewBranchNeedsAFreeNameThatGitAllows(string name)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);

        await Assert.ThrowsAsync<RefusedException>(() => Writer.CreateBranchAsync(root, name, Token));
        Assert.Equal("main", local.Run("branch", "--show-current"));
        Assert.Equal("done main open", Branches(local));
    }

    [Fact]
    public async Task ANewBranchWithACommitOnItIsNotUndone()
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        var created = await Writer.CreateBranchAsync(root, "moved", Token);
        Commit(local, "later.txt", "later\n");

        await Assert.ThrowsAsync<RefusedException>(() => Writer.UndoCreateBranchAsync(root, created, Token));
        Assert.Equal("moved", local.Run("branch", "--show-current"));
        Assert.Equal("done main moved open", Branches(local));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchNeverWritesOverAUsersFile(bool ignored)
    {
        using var remote = new RepositoryFixture();
        using var local = new RepositoryFixture();
        var root = Prepare(remote, local);
        if (ignored)
        {
            Directory.CreateDirectory(Path.Combine(local.Root, ".git", "info"));
            File.AppendAllText(Path.Combine(local.Root, ".git", "info", "exclude"), "open.txt\n");
        }
        // "open" tracks a file the user has made here.
        File.WriteAllText(Path.Combine(local.Root, "open.txt"), "mine\n");

        await Assert.ThrowsAsync<GitException>(() => Writer.SwitchBranchAsync(root, "open", Token));
        Assert.Equal("main", local.Run("branch", "--show-current"));
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(local.Root, "open.txt")));
    }
}
