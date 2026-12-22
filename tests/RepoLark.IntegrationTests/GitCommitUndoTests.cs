using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitCommitUndoTests
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Repository Prepare(RepositoryFixture repo, bool commit = true)
    {
        if (commit) repo.Initialize();
        else repo.Run("init", "--initial-branch=main", "--object-format=sha1", "--template=");
        repo.Run("config", "user.name", "Fixture");
        repo.Run("config", "user.email", "test@example.invalid");
        repo.Run("config", "commit.gpgSign", "false");
        repo.Run("config", "core.autocrlf", "false");
        repo.Run("config", "core.hooksPath", ".git/hooks");
        return new(repo.Root);
    }

    private static void Write(RepositoryFixture repo, string path, string text) =>
        File.WriteAllText(Path.Combine(repo.Root, path), text);

    private static string Status(RepositoryFixture repo) => repo.Run("status", "--porcelain", "--untracked-files=all");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UndoStagesTheCommittedWorkAgainAndKeepsLaterEdits(bool detached)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        if (detached) repo.Run("checkout", "--quiet", "--detach");
        var head = repo.Run("rev-parse", "HEAD");
        Write(repo, "hello world.txt", "second\n");
        Write(repo, "new.txt", "new\n");
        repo.Run("add", ".");
        var tree = repo.Run("write-tree");
        Write(repo, "hello world.txt", "third\n");
        var status = Status(repo);

        var undo = await Writer.CommitAsync(root, "Second", Token);
        Assert.Equal((detached ? null : "refs/heads/main", head), (undo!.Branch, undo.Parent));

        await Writer.UndoCommitAsync(root, undo, Token);
        Assert.Equal(head, repo.Run("rev-parse", "HEAD"));
        Assert.Equal(tree, repo.Run("write-tree"));
        Assert.Equal(status, Status(repo));
    }

    [Fact]
    public async Task UndoesTheFirstCommit()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, commit: false);
        Write(repo, "a.txt", "a\n");
        repo.Run("add", ".");

        var undo = await Writer.CommitAsync(root, "First", Token);
        Assert.Null(undo!.Parent);

        await Writer.UndoCommitAsync(root, undo, Token);
        Assert.Equal("A  a.txt", Status(repo));
        Assert.Equal("refs/heads/main", repo.Run("symbolic-ref", "HEAD"));
    }

    [Theory]
    [InlineData("another commit")]
    [InlineData("another branch")]
    [InlineData("pushed")]
    public async Task LeavesACommitThatCannotSafelyBeUndone(string since)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "a.txt", "a\n");
        repo.Run("add", ".");
        var undo = await Writer.CommitAsync(root, "Second", Token);

        if (since == "another commit") repo.Run("commit", "--allow-empty", "-m", "Third");
        else if (since == "another branch") repo.Run("switch", "--quiet", "-c", "other");
        // What a push leaves behind.
        else repo.Run("update-ref", "refs/remotes/origin/main", "HEAD");
        var head = repo.Run("rev-parse", "HEAD");

        var refused = await Assert.ThrowsAsync<UndoRefusedException>(() => Writer.UndoCommitAsync(root, undo!, Token));
        Assert.Contains(since == "pushed" ? "pushed" : "moved", refused.Message);
        Assert.Equal(head, repo.Run("rev-parse", "HEAD"));
        Assert.Equal("", Status(repo));
    }

    [Fact]
    public async Task OffersNoUndoForAMerge()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        repo.Run("switch", "--quiet", "-c", "side");
        Write(repo, "side.txt", "side\n");
        repo.Run("add", ".");
        repo.Run("commit", "-m", "Side");
        repo.Run("switch", "--quiet", "main");
        repo.Run("merge", "--no-ff", "--no-commit", "side");

        Assert.Null(await Writer.CommitAsync(root, "Merge side", Token));
        Assert.Equal("Merge side", repo.Run("log", "-1", "--format=%s"));
    }
}
