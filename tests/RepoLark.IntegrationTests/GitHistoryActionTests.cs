using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitHistoryActionTests
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void Write(RepositoryFixture repo, string path, string text) =>
        File.WriteAllText(Path.Combine(repo.Root, path), text);

    private static string Read(RepositoryFixture repo, string path) => File.ReadAllText(Path.Combine(repo.Root, path));

    private static string Status(RepositoryFixture repo) => repo.Run("status", "--porcelain", "--untracked-files=all");

    private static Commit Head(RepositoryFixture repo, string revision = "HEAD")
    {
        var parts = repo.Run("rev-list", "--parents", "--max-count=1", revision).Trim().Split(' ');
        return new(parts[0], parts[1..], "Fixture", "", "");
    }

    private static string CommitFile(RepositoryFixture repo, string path, string text, string message)
    {
        Write(repo, path, text);
        repo.Run("add", "--", path);
        repo.Run("commit", "-m", message);
        return repo.Run("rev-parse", "HEAD");
    }

    // main and release start alike, and the returned repository is on main.
    private static Repository Prepare(RepositoryFixture repo)
    {
        repo.Initialize();
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            repo.Run("config", key, value);
        repo.Run("branch", "release");
        return new(repo.Root);
    }

    [Fact]
    public async Task CherryPicksOntoAnotherBranchAndUndoGoesBack()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        CommitFile(repo, "fix.txt", "fix\n", "Fix");
        Write(repo, "notes.txt", "untracked\n");
        var old = repo.Run("rev-parse", "release");

        var picked = await Writer.CherryPickAsync(root, Head(repo), "release", Token);
        Assert.Equal(("main", old, "refs/heads/release"), (picked.From, picked.Made.Parent, picked.Made.Branch));
        Assert.Equal("release", repo.Run("branch", "--show-current"));
        Assert.Equal("Fix", repo.Run("log", "-1", "--format=%s"));
        Assert.Equal("fix\n", Read(repo, "fix.txt"));

        await Writer.UndoCherryPickAsync(root, picked, Token);
        Assert.Equal("main", repo.Run("branch", "--show-current"));
        Assert.Equal(old, repo.Run("rev-parse", "release"));
        Assert.Equal("untracked\n", Read(repo, "notes.txt"));
    }

    [Theory]
    [InlineData("already there")]
    [InlineData("local changes")]
    [InlineData("current branch")]
    [InlineData("ignored file")]
    public async Task ARefusedCherryPickLeavesEverythingAsItWas(string why)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        CommitFile(repo, "hello world.txt", "main\n", "Change");
        var commit = Head(repo);
        if (why == "already there")
        {
            repo.Run("switch", "--quiet", "release");
            CommitFile(repo, "hello world.txt", "main\n", "Other");
            repo.Run("switch", "--quiet", "main");
        }
        if (why == "local changes") Write(repo, "hello world.txt", "edited\n");
        if (why == "ignored file")
        {
            // Release tracks a file that main ignores and the user has made.
            repo.Run("switch", "--quiet", "release");
            CommitFile(repo, "local.cfg", "theirs\n", "Config");
            repo.Run("switch", "--quiet", "main");
            Directory.CreateDirectory(Path.Combine(repo.Root, ".git", "info"));
            File.AppendAllText(Path.Combine(repo.Root, ".git", "info", "exclude"), "local.cfg\n");
            Write(repo, "local.cfg", "mine\n");
        }
        var before = (repo.Run("rev-parse", "main", "release"), Status(repo));

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Writer.CherryPickAsync(root, commit,
            why == "current branch" ? "main" : "release", Token));
        if (why == "ignored file") Assert.IsType<GitException>(error);
        else Assert.IsType<RefusedException>(error);
        Assert.Equal("main", repo.Run("branch", "--show-current"));
        Assert.Equal(before, (repo.Run("rev-parse", "main", "release"), Status(repo)));
        Assert.False(File.Exists(Path.Combine(repo.Root, ".git", "CHERRY_PICK_HEAD")));
        if (why == "ignored file") Assert.Equal("mine\n", Read(repo, "local.cfg"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevertStagesTheOppositeAndDoesNotCommit(bool merge)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        if (merge)
        {
            repo.Run("switch", "--quiet", "release");
            CommitFile(repo, "side.txt", "side\n", "Side");
            repo.Run("switch", "--quiet", "main");
            repo.Run("merge", "--no-ff", "-m", "Merge", "release");
        }
        else CommitFile(repo, "side.txt", "side\n", "Add");
        var head = repo.Run("rev-parse", "HEAD");

        if (merge)
        {
            // Which parent to compare a merge with is the user's to say.
            await Assert.ThrowsAsync<RefusedException>(() => Writer.RevertAsync(root, Head(repo), Token));
            await Assert.ThrowsAsync<InvalidDataException>(() => Writer.RevertAsync(root, Head(repo), Token, 3));
            Assert.Equal("", Status(repo));
        }
        await Writer.RevertAsync(root, Head(repo), Token, merge ? 1 : null);
        Assert.Equal(head, repo.Run("rev-parse", "HEAD"));
        Assert.Equal("D  side.txt", Status(repo));
        Assert.False(File.Exists(Path.Combine(repo.Root, ".git", "REVERT_HEAD")));
    }

    [Theory]
    [InlineData(1, "side.txt")]
    [InlineData(2, "mine.txt")]
    public async Task AMergeIsPickedAgainstTheChosenParent(int parent, string brought)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("branch", "side");
        CommitFile(repo, "mine.txt", "mine\n", "Mine");
        repo.Run("switch", "--quiet", "side");
        CommitFile(repo, "side.txt", "side\n", "Side");
        repo.Run("switch", "--quiet", "main");
        repo.Run("merge", "--no-ff", "-m", "Merge", "side");
        var before = repo.Run("rev-parse", "main", "release");

        await Assert.ThrowsAsync<RefusedException>(() => Writer.CherryPickAsync(root, Head(repo), "release", Token));
        Assert.Equal(before, repo.Run("rev-parse", "main", "release"));
        await Writer.CherryPickAsync(root, Head(repo), "release", Token, parent);
        Assert.Equal(brought, repo.Run("diff", "--name-only", "HEAD^", "HEAD"));
        Assert.Equal("release", repo.Run("branch", "--show-current"));
    }

    [Fact]
    public async Task RevertingAPickedCommitGivesTheEarlierTreeAndKeepsTheHistory()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        CommitFile(repo, "fix.txt", "fix\n", "Fix");
        var tree = repo.Run("rev-parse", "release^{tree}");
        await Writer.CherryPickAsync(root, Head(repo), "release", Token);
        var picked = Head(repo);
        await Writer.RevertAsync(root, picked, Token);
        repo.Run("commit", "-m", "Undo the fix");
        Assert.Equal(tree, repo.Run("rev-parse", "HEAD^{tree}"));
        Assert.Equal(picked.Id, repo.Run("rev-parse", "HEAD^"));
    }

    [Fact]
    public async Task CommitFilesCountTheirLines()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("mv", "hello world.txt", "renamed.txt");
        File.WriteAllBytes(Path.Combine(repo.Root, "image.bin"), [0, 1, 2, 0]);
        CommitFile(repo, "new.txt", "one\ntwo\n", "Mixed");
        repo.Run("add", "image.bin");
        repo.Run("commit", "--amend", "--no-edit");

        var files = await Reader.CommitFilesAsync(root, Head(repo), Token);
        Assert.Equal([("image.bin", null, null), ("new.txt", 2, 0), ("renamed.txt", 0, 0)],
            files.Select(f => (f.Path, f.Added, f.Removed)).OrderBy(f => f.Path, StringComparer.Ordinal));
    }
}
