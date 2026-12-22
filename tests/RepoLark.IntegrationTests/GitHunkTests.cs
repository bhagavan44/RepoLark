using System.Text;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitHunkTests
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Lines far enough apart that each change is a hunk of its own.
    private static string Lines(string newline = "\n", params int[] changed) => string.Concat(
        Enumerable.Range(1, 40).Select(i => (changed.Contains(i) ? $"changed {i}" : $"line {i}") + newline));

    private static Repository Prepare(RepositoryFixture repo, string path = "file.txt", string? text = null)
    {
        repo.Initialize();
        repo.Run("config", "core.autocrlf", "false");
        Write(repo, path, text ?? Lines());
        repo.Run("add", ".");
        repo.Run("commit", "-m", "Forty lines");
        return new(repo.Root);
    }

    private static void Write(RepositoryFixture repo, string path, string text) =>
        File.WriteAllText(Path.Combine(repo.Root, path), text);

    private static async Task<FileChange> FileAsync(Repository root) =>
        Assert.Single((await Reader.ReadAsync(root, Token)).Files);

    private static async Task<IReadOnlyList<DiffHunk>> HunksAsync(Repository root, bool staged) =>
        PatchBuilder.Hunks(await Reader.WorkingDiffAsync(root, await FileAsync(root), staged, Token));

    // The index holds exactly these bytes. Comparing object names keeps trailing newlines in the comparison.
    private static void AssertIndexed(RepositoryFixture repo, string path, string expected)
    {
        var copy = Path.Combine(repo.Root, ".git", "expected");
        File.WriteAllText(copy, expected);
        Assert.Equal(repo.Run("hash-object", "--no-filters", ".git/expected"), repo.Run("rev-parse", $":{path}"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task StagesOneOfSeveralHunksAndUnstagesOne(string newline)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, text: Lines(newline));
        Write(repo, "file.txt", Lines(newline, 2, 20, 38));

        var hunks = await HunksAsync(root, staged: false);
        Assert.Equal(3, hunks.Count);
        await Writer.StageHunkAsync(root, await FileAsync(root), hunks[1], Token);
        AssertIndexed(repo, "file.txt", Lines(newline, 20));
        Assert.Equal(Lines(newline, 2, 20, 38), File.ReadAllText(Path.Combine(repo.Root, "file.txt")));

        await Writer.StageHunkAsync(root, await FileAsync(root), (await HunksAsync(root, staged: false))[1], Token);
        AssertIndexed(repo, "file.txt", Lines(newline, 20, 38));

        await Writer.UnstageHunkAsync(root, await FileAsync(root), (await HunksAsync(root, staged: true))[0], Token);
        AssertIndexed(repo, "file.txt", Lines(newline, 38));
    }

    // Removed lines shift the lines below, and repeated text must not move a hunk to the wrong copy.
    [Fact]
    public async Task AppliesALaterHunkWhereItBelongsInRepeatedText()
    {
        using var repo = new RepositoryFixture();
        var block = "a\nb\nc\nd\ne\nf\ng\nh\n";
        var root = Prepare(repo, text: string.Concat(Enumerable.Repeat(block, 6)));
        var lines = string.Concat(Enumerable.Repeat(block, 6)).Split('\n').ToList();
        lines[36] = "later"; // The fifth "e".
        lines.RemoveRange(0, 6);
        Write(repo, "file.txt", string.Join('\n', lines));

        var hunks = await HunksAsync(root, staged: false);
        await Writer.StageHunkAsync(root, await FileAsync(root), hunks[^1], Token);
        var expected = string.Concat(Enumerable.Repeat(block, 6)).Split('\n');
        expected[36] = "later";
        AssertIndexed(repo, "file.txt", string.Join('\n', expected));
    }

    [Fact]
    public async Task KeepsAMissingFinalNewlineAndBytesThatAreNotUtf8()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, text: Lines().TrimEnd('\n'));
        var path = Path.Combine(repo.Root, "file.txt");
        // 0xE9 is not UTF-8 on its own.
        var bytes = Encoding.Latin1.GetBytes(Lines().TrimEnd('\n').Replace("line 40", "café 40"));
        File.WriteAllBytes(path, bytes);

        await Writer.StageHunkAsync(root, await FileAsync(root), Assert.Single(await HunksAsync(root, staged: false)), Token);
        Assert.Equal("", repo.Run("diff", "--name-only")); // The index has exactly the file's bytes.

        await Writer.UnstageHunkAsync(root, await FileAsync(root), Assert.Single(await HunksAsync(root, staged: true)), Token);
        Assert.Equal("", repo.Run("diff", "--cached", "--name-only"));
    }

    [Fact]
    public async Task StagesAndUnstagesNewAndDeletedFiles()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "new file.txt", "one\ntwo\n");

        await Writer.StageHunkAsync(root, await FileAsync(root), Assert.Single(await HunksAsync(root, staged: false)), Token);
        Assert.Equal("A.", (await FileAsync(root)).Code);
        await Writer.UnstageHunkAsync(root, await FileAsync(root), Assert.Single(await HunksAsync(root, staged: true)), Token);
        Assert.Equal("??", (await FileAsync(root)).Code);

        File.Delete(Path.Combine(repo.Root, "new file.txt"));
        File.Delete(Path.Combine(repo.Root, "file.txt"));
        await Writer.StageHunkAsync(root, await FileAsync(root), Assert.Single(await HunksAsync(root, staged: false)), Token);
        Assert.Equal("D.", (await FileAsync(root)).Code);
        await Writer.UnstageHunkAsync(root, await FileAsync(root), Assert.Single(await HunksAsync(root, staged: true)), Token);
        Assert.Equal(".D", (await FileAsync(root)).Code);
    }

    [Fact]
    public async Task UnstagingAHunkOfARenamedFileKeepsTheNewName()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, "old name.txt");
        repo.Run("mv", "old name.txt", "東京 new.txt");
        Write(repo, "東京 new.txt", Lines("\n", 2, 38));
        repo.Run("add", ".");

        var hunks = await HunksAsync(root, staged: true);
        Assert.Equal(2, hunks.Count);
        await Writer.UnstageHunkAsync(root, await FileAsync(root), hunks[0], Token);
        var file = await FileAsync(root);
        Assert.Equal(("RM", "東京 new.txt", "old name.txt"), (file.Code, file.Path, file.OriginalPath));
        AssertIndexed(repo, "東京 new.txt", Lines("\n", 38));

        await Writer.StageHunkAsync(root, file, Assert.Single(await HunksAsync(root, staged: false)), Token);
        AssertIndexed(repo, "東京 new.txt", Lines("\n", 2, 38));
    }

    [Fact]
    public async Task RefusesAHunkTheFileNoLongerHas()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "file.txt", Lines("\n", 2, 38));
        var shown = (await HunksAsync(root, staged: false))[0];
        var file = await FileAsync(root);
        Write(repo, "file.txt", Lines("\n", 2, 3, 38));

        await Assert.ThrowsAsync<StaleDiffException>(() => Writer.StageHunkAsync(root, file, shown, Token));
        await Assert.ThrowsAsync<StaleDiffException>(() => Writer.UnstageHunkAsync(root, file, shown, Token));
        AssertIndexed(repo, "file.txt", Lines());

        await Assert.ThrowsAsync<InvalidDataException>(
            () => Writer.StageHunkAsync(root, new("bad�.txt", ".M"), shown, Token));
    }

    [Fact]
    public async Task TheUsersDiffSettingsDoNotChangeWhatIsStaged()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        foreach (var (key, value) in new[]
                 {
                     ("diff.noprefix", "true"), ("diff.mnemonicPrefix", "true"), ("diff.context", "0"),
                     ("diff.interHunkContext", "50"), ("diff.suppressBlankEmpty", "true"), ("apply.whitespace", "fix")
                 })
            repo.Run("config", key, value);
        var text = Lines("\n", 2, 38).Replace("changed 2\n", "changed 2  \n\n");
        Write(repo, "file.txt", text);

        var hunks = await HunksAsync(root, staged: false);
        Assert.Equal(2, hunks.Count);
        await Writer.StageHunkAsync(root, await FileAsync(root), hunks[0], Token);
        AssertIndexed(repo, "file.txt", Lines().Replace("line 2\n", "changed 2  \n\n"));
    }

    [Fact]
    public async Task IgnoringSpacingLeavesOutLinesThatOnlyMoved()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "file.txt", Lines().Replace("line 2\n", "    line 2\n"));
        var file = await FileAsync(root);
        Assert.Contains("@@", await Reader.WorkingDiffAsync(root, file, false, Token));
        Assert.DoesNotContain("@@", await Reader.WorkingDiffAsync(root, file, false, Token, ignoreSpacing: true));
    }
}
