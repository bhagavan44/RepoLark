using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitWriterTests
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The writer drops inherited GIT_ variables, so identity and hooks come from the repository's own settings.
    private static Repository Prepare(RepositoryFixture repo, bool commit = true)
    {
        if (commit) repo.Initialize();
        else repo.Run("init", "--initial-branch=main", "--object-format=sha1", "--template=");
        repo.Run("config", "user.name", "Fixture");
        repo.Run("config", "user.email", "test@example.invalid");
        repo.Run("config", "commit.gpgSign", "false");
        repo.Run("config", "core.hooksPath", ".git/hooks");
        repo.Run("config", "core.autocrlf", "false");
        return new(repo.Root);
    }

    private static void Write(RepositoryFixture repo, string path, string text) =>
        File.WriteAllText(Path.Combine(repo.Root, path), text);

    private static async Task<IReadOnlyDictionary<string, string>> CodesAsync(Repository root) =>
        (await Reader.ReadAsync(root, Token)).Files.ToDictionary(f => f.Path, f => f.Code);

    private static async Task<IReadOnlyList<FileChange>> FilesAsync(Repository root) =>
        (await Reader.ReadAsync(root, Token)).Files;

    [Fact]
    public async Task StagesAndUnstagesOnlyTheNamedFiles()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "gone.txt", "gone\n");
        Write(repo, "a", "a\n");
        repo.Run("add", ".");
        repo.Run("commit", "-m", "More");
        File.Delete(Path.Combine(repo.Root, "gone.txt"));
        Write(repo, "hello world.txt", "second\n");
        Write(repo, "a", "changed\n");
        Write(repo, "[a]", "literal\n");
        Write(repo, "-東京.txt", "new\n");

        var files = await FilesAsync(root);
        // "[a]" is a name, not a pattern that matches "a".
        await Writer.StageAsync(root, files.Where(f => f.Path != "a").ToArray(), Token);
        var codes = await CodesAsync(root);
        Assert.Equal(("D.", "M.", "A.", "A.", ".M"),
            (codes["gone.txt"], codes["hello world.txt"], codes["[a]"], codes["-東京.txt"], codes["a"]));

        await Writer.UnstageAsync(root, (await FilesAsync(root)).Where(f => f.Path is "[a]" or "gone.txt").ToArray(), Token);
        codes = await CodesAsync(root);
        Assert.Equal((".D", "??", "M.", "A."), (codes["gone.txt"], codes["[a]"], codes["hello world.txt"], codes["-東京.txt"]));

        // No files must never mean every file.
        await Writer.StageAsync(root, [], Token);
        await Writer.UnstageAsync(root, [], Token);
        Assert.Equal(codes, await CodesAsync(root));
    }

    [Fact]
    public async Task UnstagesBothNamesOfARenameAndStagesEditsToIt()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        // Long enough that one more line still reads as a rename.
        var lines = string.Concat(Enumerable.Range(0, 20).Select(i => $"line {i}\n"));
        Write(repo, "hello world.txt", lines);
        repo.Run("commit", "-a", "-m", "Longer");
        repo.Run("mv", "hello world.txt", "renamed.txt");
        Write(repo, "renamed.txt", lines + "last\n");
        var renamed = Assert.Single(await FilesAsync(root));
        Assert.Equal("RM", renamed.Code);
        await Writer.StageAsync(root, [renamed], Token);
        renamed = Assert.Single(await FilesAsync(root));
        Assert.True(renamed is { Staged: true, Unstaged: false });

        await Writer.UnstageAsync(root, [renamed], Token);
        var codes = await CodesAsync(root);
        Assert.Equal((".D", "??"), (codes["hello world.txt"], codes["renamed.txt"]));
    }

    [Fact]
    public async Task WorksBeforeTheFirstCommit()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, commit: false);
        Write(repo, "one.txt", "one\n");
        Write(repo, "two.txt", "two\n");
        await Writer.StageAsync(root, await FilesAsync(root), Token);
        await Writer.UnstageAsync(root, (await FilesAsync(root)).Where(f => f.Path == "two.txt").ToArray(), Token);
        var codes = await CodesAsync(root);
        Assert.Equal(("A.", "??"), (codes["one.txt"], codes["two.txt"]));
        await Writer.CommitAsync(root, "First", Token);
        Assert.Equal("one.txt", repo.Run("ls-tree", "--name-only", "HEAD"));
        Assert.Equal("??", (await CodesAsync(root))["two.txt"]);
    }

    [Fact]
    public async Task StagesMorePathsThanACommandLineHolds()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var name = new string('n', 100);
        for (var i = 0; i < 400; i++) Write(repo, $"{name}{i}", "x\n");
        await Writer.StageAsync(root, await FilesAsync(root), Token);
        Assert.All(await FilesAsync(root), file => Assert.Equal("A.", file.Code));
        await Writer.UnstageAsync(root, await FilesAsync(root), Token);
        Assert.All(await FilesAsync(root), file => Assert.Equal("??", file.Code));
    }

    [Fact]
    public async Task CommitsOnlyStagedContentWithTheWholeMessage()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "hello world.txt", "staged\n");
        await Writer.StageAsync(root, await FilesAsync(root), Token);
        Write(repo, "hello world.txt", "later\n");
        Write(repo, "other.txt", "other\n");
        await Writer.CommitAsync(root, "--amend 東京\n\n# kept line\nSecond \"quoted\" line", Token);
        Assert.Equal("--amend 東京\n\n# kept line\nSecond \"quoted\" line", repo.Run("log", "-1", "--format=%B"));
        Assert.Equal("2", repo.Run("rev-list", "--count", "HEAD"));
        Assert.Equal("staged", repo.Run("show", "HEAD:hello world.txt"));
        var codes = await CodesAsync(root);
        Assert.Equal((".M", "??"), (codes["hello world.txt"], codes["other.txt"]));

        var error = await Assert.ThrowsAsync<GitException>(() => Writer.CommitAsync(root, "Nothing staged", Token));
        Assert.Contains("no changes added to commit", error.Detail);
        await Assert.ThrowsAsync<ArgumentException>(() => Writer.CommitAsync(root, "  ", Token));
    }

    [Fact]
    public async Task PreviewCommitsOneOfTwoTrackedEditsAndKeepsTheOther()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "other.txt", "original\n");
        repo.Run("add", "other.txt");
        repo.Run("commit", "-m", "second tracked file");
        Write(repo, "hello world.txt", "selected\n");
        Write(repo, "other.txt", "keep this edit\n");
        var files = await FilesAsync(root);
        Assert.Equal(2, files.Count);
        await Writer.StageAsync(root, [Assert.Single(files, file => file.Path == "hello world.txt")], Token);
        await Writer.CommitAsync(root, "Only the selected file", Token);
        Assert.Equal("hello world.txt", repo.Run("diff", "--name-only", "HEAD^", "HEAD"));
        Assert.Equal("selected", repo.Run("show", "HEAD:hello world.txt"));
        Assert.Equal("original", repo.Run("show", "HEAD:other.txt"));
        Assert.Equal(" M other.txt", repo.Run("status", "--porcelain"));
        Assert.Equal("keep this edit\n", await File.ReadAllTextAsync(Path.Combine(repo.Root, "other.txt"), Token));
    }

    [Fact]
    public async Task HooksRunAndCanRefuseACommit()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var hooks = Directory.CreateDirectory(Path.Combine(repo.Root, ".git", "hooks"));
        var hook = Path.Combine(hooks.FullName, "pre-commit");
        File.WriteAllText(hook, "#!/bin/sh\necho 'blocked by the hook'\nexit 1\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Write(repo, "hello world.txt", "second\n");
        await Writer.StageAsync(root, await FilesAsync(root), Token);
        var error = await Assert.ThrowsAsync<GitException>(() => Writer.CommitAsync(root, "Refused", Token));
        Assert.Contains("blocked by the hook", error.Detail);
        Assert.Equal("1", repo.Run("rev-list", "--count", "HEAD"));
        Assert.Equal("M.", (await CodesAsync(root))["hello world.txt"]);
    }

    [Fact]
    public async Task StatusTellsWhenStagedContentChanges()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "hello world.txt", "second\n");
        await Writer.StageAsync(root, await FilesAsync(root), Token);
        var shown = await Reader.ReadAsync(root, Token);

        // Edits that are not staged do not change what a commit takes.
        Write(repo, "hello world.txt", "third\n");
        Write(repo, "new.txt", "new\n");
        Assert.True(shown.SameStagedAs(await Reader.ReadAsync(root, Token)));

        repo.Run("add", "hello world.txt");
        Assert.False(shown.SameStagedAs(await Reader.ReadAsync(root, Token)));
        shown = await Reader.ReadAsync(root, Token);
        repo.Run("checkout", "-b", "other");
        Assert.False(shown.SameStagedAs(await Reader.ReadAsync(root, Token)));
    }

    [Fact]
    public async Task CanceledWritesDoNothing()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "hello world.txt", "second\n");
        var files = await FilesAsync(root);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Writer.StageAsync(root, files, new CancellationToken(true)));
        Assert.Equal(".M", (await CodesAsync(root))["hello world.txt"]);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            Writer.StageAsync(new(Path.Combine(repo.Root, "missing")), files, Token));
    }
}
