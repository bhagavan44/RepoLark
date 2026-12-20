using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitReaderTests
{
    private static GitReader Git => new(GitReader.Discover() ?? throw new FileNotFoundException());

    [Fact]
    public async Task DetectsVersionAndReportsMissingGit()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.NotEmpty(await Git.VersionAsync(token));
        var missing = new GitReader(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));
        await Assert.ThrowsAsync<FileNotFoundException>(() => missing.VersionAsync(token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Git.VersionAsync(new CancellationToken(true)));
    }

    [Fact]
    public async Task ReadsUnbornAndDetachedBranches()
    {
        using var repo = new RepositoryFixture();
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => Git.ReadAsync(new(repo.Root), token));
        repo.Run("init", "-b", "main");
        var empty = await Git.ReadAsync(new(repo.Root), token);
        Assert.Equal("main · No commits", empty.Branch);
        Assert.Empty(empty.Files);
        repo.Run("commit", "--allow-empty", "-m", "First");
        repo.Run("checkout", "--detach");
        Assert.StartsWith("Detached at ", (await Git.ReadAsync(new(repo.Root), token)).Branch);
    }

    [Fact]
    public async Task CountsBothSidesOfEditsAndConsumesOriginalRenamePath()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var token = TestContext.Current.CancellationToken;
        repo.Run("mv", "hello world.txt", "new name.txt");
        File.AppendAllText(Path.Combine(repo.Root, "new name.txt"), "extra\n");
        File.WriteAllText(Path.Combine(repo.Root, "東京.txt"), "new");
        var status = await Git.ReadAsync(new(repo.Root), token);
        Assert.Equal("main", status.Branch);
        Assert.Equal("No upstream", status.Tracking);
        Assert.Equal(2, status.Files.Count);
        Assert.Contains(status.Files, f => f.Path == "東京.txt" && f.Code == "??");
        var rename = Assert.Single(status.Files, f => f.Staged);
        Assert.True(rename.Unstaged);
        Assert.Equal("Renamed", rename.Action);
        Assert.Equal("hello world.txt → new name.txt", rename.DisplayPath);
    }

    [Fact]
    public async Task ConflictIsSeparateFromNormalEdits()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var file = Path.Combine(repo.Root, "hello world.txt");
        repo.Run("checkout", "-b", "other");
        File.WriteAllText(file, "left\n");
        repo.Run("commit", "-am", "Left");
        repo.Run("checkout", "main");
        File.WriteAllText(file, "right\n");
        repo.Run("commit", "-am", "Right");
        repo.RunExpecting(1, "merge", "other");
        var change = Assert.Single((await Git.ReadAsync(new(repo.Root), TestContext.Current.CancellationToken)).Files);
        Assert.True(change.Conflict);
        Assert.False(change.Staged);
        Assert.False(change.Unstaged);
    }

    [Fact]
    public void HandlesOptionalHeadersAndRejectsTruncatedRecords()
    {
        var status = StatusParser.Parse("# branch.oid abc\0# branch.head dev\0# new.header value\0# branch.upstream origin/dev\0# branch.ab +2 -1\01 M. N... 100644 100644 100644 a b file name\0"u8, TestContext.Current.CancellationToken);
        Assert.Equal("origin/dev  +2 -1", status.Tracking);
        Assert.True(Assert.Single(status.Files).Staged);
        Assert.Throws<InvalidDataException>(() => StatusParser.Parse("? incomplete"u8, TestContext.Current.CancellationToken));
    }
}
