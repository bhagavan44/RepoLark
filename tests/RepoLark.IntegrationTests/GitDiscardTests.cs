using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public class GitDiscardTests
{
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Lines(string newline = "\n", params int[] changed) => string.Concat(
        Enumerable.Range(1, 40).Select(i => (changed.Contains(i) ? $"changed {i}" : $"line {i}") + newline));

    private static Repository Prepare(RepositoryFixture repo, string autocrlf = "false")
    {
        repo.Initialize();
        repo.Run("config", "core.autocrlf", autocrlf);
        Write(repo, "file.txt", Lines(autocrlf == "true" ? "\r\n" : "\n"));
        repo.Run("add", ".");
        repo.Run("commit", "-m", "Forty lines");
        return new(repo.Root);
    }

    private static string At(RepositoryFixture repo, string path) => Path.Combine(repo.Root, path);
    private static void Write(RepositoryFixture repo, string path, string text) => File.WriteAllText(At(repo, path), text);
    private static string Read(RepositoryFixture repo, string path) => File.ReadAllText(At(repo, path));
    private static string Status(RepositoryFixture repo) => repo.Run("status", "--porcelain", "--untracked-files=all");

    private static async Task<FileChange> FileAsync(Repository root, string path) =>
        Assert.Single((await Reader.ReadAsync(root, Token)).Files, f => f.Path == path);

    private static async Task<DiscardRecord> DiscardAsync(Repository root, string path)
    {
        var copy = await Writer.CopyAsync(root, await FileAsync(root, path), Token);
        return await Writer.DiscardFileAsync(root, copy, null, Token);
    }

    [Fact]
    public async Task UndoPutsBackStagedAndUnstagedWorkByteForByte()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "file.txt", Lines("\n", 2));
        repo.Run("add", "file.txt");
        var staged = repo.Run("rev-parse", ":file.txt");
        Write(repo, "file.txt", Lines("\r\n", 2, 38).TrimEnd());
        var bytes = File.ReadAllBytes(At(repo, "file.txt"));

        var record = await DiscardAsync(root, "file.txt");
        Assert.Equal("", Status(repo));
        Assert.Equal(Lines(), Read(repo, "file.txt"));

        Assert.Empty(await Writer.RestoreAsync(root, record, Token));
        Assert.Equal(bytes, File.ReadAllBytes(At(repo, "file.txt")));
        Assert.Equal(staged, repo.Run("rev-parse", ":file.txt"));
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("deleted")]
    [InlineData("new")]
    [InlineData("renamed")]
    public async Task DiscardingUnstagedWorkLeavesTheIndexAndOtherFilesAlone(string kind)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        var path = kind is "new" or "renamed" ? "[new] file.txt" : "file.txt";
        if (kind == "renamed") repo.Run("mv", "file.txt", path);
        if (kind != "renamed") Write(repo, path, Lines("\n", 2));
        repo.Run("--literal-pathspecs", "add", "--", path);
        if (kind == "deleted") File.Delete(At(repo, path));
        else Write(repo, path, Lines("\n", 2, 38));
        Write(repo, "hello world.txt", "other\n");
        var index = repo.Run("ls-files", "--stage");
        var staged = Lines("\n", kind == "renamed" ? [] : [2]);
        var status = Status(repo);

        var copy = await Writer.CopyAsync(root, await FileAsync(root, path), Token);
        var record = await Writer.DiscardUnstagedAsync(root, copy, null, Token);
        Assert.Equal(staged, Read(repo, path));
        Assert.Equal(index, repo.Run("ls-files", "--stage"));
        Assert.Equal("other\n", Read(repo, "hello world.txt"));

        Assert.Empty(await Writer.RestoreAsync(root, record, Token));
        Assert.Equal(status, Status(repo));
        Assert.Equal(index, repo.Run("ls-files", "--stage"));
    }

    [Fact]
    public async Task DiscardingUnstagedWorkRefusesWhatChangedOrHasNothingStaged()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "file.txt", Lines("\n", 2));
        var plain = await Writer.CopyAsync(root, await FileAsync(root, "file.txt"), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => Writer.DiscardUnstagedAsync(root, plain, null, Token));
        repo.Run("add", "file.txt");
        Write(repo, "file.txt", Lines("\n", 2, 38));
        var copy = await Writer.CopyAsync(root, await FileAsync(root, "file.txt"), Token);
        Write(repo, "file.txt", Lines("\n", 2, 39));
        await Assert.ThrowsAsync<StaleDiffException>(() => Writer.DiscardUnstagedAsync(root, copy, null, Token));
        Assert.Equal(Lines("\n", 2, 39), Read(repo, "file.txt"));
    }

    [Fact]
    public async Task DiscardsNewBinaryDeletedAndRenamedFiles()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Directory.CreateDirectory(At(repo, "new folder"));
        byte[] binary = [0, 159, 146, 150, 13, 10, 0];
        File.WriteAllBytes(At(repo, "new folder/[a] 東京.bin"), binary);
        File.WriteAllBytes(At(repo, "added.bin"), binary);
        repo.Run("add", "added.bin");
        File.Delete(At(repo, "hello world.txt"));
        repo.Run("mv", "file.txt", "moved.txt");
        // Someone else's file has taken the old name since.
        Write(repo, "file.txt", "in the way\n");
        var before = Status(repo);

        var records = new List<DiscardRecord>();
        foreach (var path in new[] { "new folder/[a] 東京.bin", "added.bin", "hello world.txt", "moved.txt" })
            records.Add(await DiscardAsync(root, path));
        Assert.Equal("", Status(repo));
        Assert.False(File.Exists(At(repo, "added.bin")));
        Assert.Equal(Lines(), Read(repo, "file.txt"));

        records.Reverse();
        foreach (var record in records) Assert.Empty(await Writer.RestoreAsync(root, record, Token));
        Assert.Equal(before, Status(repo));
        Assert.Equal(binary, File.ReadAllBytes(At(repo, "new folder/[a] 東京.bin")));
        Assert.Equal("in the way\n", Read(repo, "file.txt"));
    }

    [Fact]
    public async Task DiscardsAFileAddedBeforeTheFirstCommit()
    {
        using var repo = new RepositoryFixture();
        repo.Run("init", "--initial-branch=main", "--object-format=sha1", "--template=");
        var root = new Repository(repo.Root);
        Write(repo, "a.txt", "a\n");
        repo.Run("add", "a.txt");
        var record = await DiscardAsync(root, "a.txt");
        Assert.Equal("", Status(repo));
        await Writer.RestoreAsync(root, record, Token);
        Assert.Equal("A  a.txt", Status(repo));
    }

    [Theory]
    [InlineData("false", "\n")]
    [InlineData("true", "\r\n")]
    public async Task DiscardsOneHunkAndLeavesTheOther(string autocrlf, string newline)
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo, autocrlf);
        Write(repo, "file.txt", Lines(newline, 2, 38));
        var file = await FileAsync(root, "file.txt");
        var hunks = PatchBuilder.Hunks(await Reader.WorkingDiffAsync(root, file, false, Token));

        var copy = await Writer.CopyAsync(root, file, Token);
        var record = await Writer.DiscardHunkAsync(root, copy, hunks[0], staged: false, Token);
        Assert.Equal(Lines(newline, 38), Read(repo, "file.txt"));
        await Writer.RestoreAsync(root, record, Token);
        Assert.Equal(Lines(newline, 2, 38), Read(repo, "file.txt"));
    }

    [Fact]
    public async Task DiscardingAStagedHunkKeepsUnstagedEditsElsewhere()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "file.txt", Lines("\n", 2));
        repo.Run("add", "file.txt");
        Write(repo, "file.txt", Lines("\n", 2, 38));
        var file = await FileAsync(root, "file.txt");
        var hunk = Assert.Single(PatchBuilder.Hunks(await Reader.WorkingDiffAsync(root, file, true, Token)));

        var record = await Writer.DiscardHunkAsync(root, await Writer.CopyAsync(root, file, Token), hunk, true, Token);
        Assert.Equal(Lines("\n", 38), Read(repo, "file.txt"));
        Assert.Equal(" M file.txt", Status(repo));
        await Writer.RestoreAsync(root, record, Token);
        Assert.Equal("MM file.txt", Status(repo));
        Assert.Equal(Lines("\n", 2, 38), Read(repo, "file.txt"));

        // Lines edited again after staging stop all of it.
        Write(repo, "file.txt", Lines("\n", 38).Replace("line 2\n", "edited again\n"));
        file = await FileAsync(root, "file.txt");
        var copy = await Writer.CopyAsync(root, file, Token);
        var index = repo.Run("rev-parse", ":file.txt");
        await Assert.ThrowsAsync<GitException>(() => Writer.DiscardHunkAsync(root, copy, hunk, true, Token));
        Assert.Equal(index, repo.Run("rev-parse", ":file.txt"));
        Assert.Contains("edited again", Read(repo, "file.txt"));
    }

    [Fact]
    public async Task RefusesAFileThatChangedSinceItWasCopiedOrShown()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "file.txt", Lines("\n", 2));
        var file = await FileAsync(root, "file.txt");
        var shown = new DiffShown(null, await Reader.WorkingDiffAsync(root, file, false, Token));
        var copy = await Writer.CopyAsync(root, file, Token);
        Write(repo, "file.txt", Lines("\n", 2, 3));

        await Assert.ThrowsAsync<StaleDiffException>(() => Writer.DiscardFileAsync(root, copy, null, Token));
        await Assert.ThrowsAsync<StaleDiffException>(
            () => Writer.DiscardFileAsync(root, DiscardRecord.Without(file), shown, Token));
        Assert.Equal(Lines("\n", 2, 3), Read(repo, "file.txt"));
    }

    [Fact]
    public async Task UndoNeverOverwritesWhatWasEditedSince()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        Write(repo, "file.txt", Lines("\n", 2));
        var record = await DiscardAsync(root, "file.txt");
        Write(repo, "file.txt", "written afterwards\n");

        Assert.Equal(["file.txt.restored"], await Writer.RestoreAsync(root, record, Token));
        Assert.Equal("written afterwards\n", Read(repo, "file.txt"));
        Assert.Equal(Lines("\n", 2), Read(repo, "file.txt.restored"));
    }

    [Fact]
    public async Task LeavesAloneWhatGitWouldDeleteToMakeRoom()
    {
        using var repo = new RepositoryFixture();
        var root = Prepare(repo);
        File.Delete(At(repo, "file.txt"));
        Directory.CreateDirectory(At(repo, "file.txt"));
        Write(repo, "file.txt/precious", "keep me\n");

        var deleted = new FileChange("file.txt", ".D");
        await Assert.ThrowsAsync<IOException>(() => Writer.DiscardFileAsync(root, DiscardRecord.Without(deleted), null, Token));
        await Assert.ThrowsAsync<InvalidDataException>(
            () => Writer.DiscardFileAsync(root, DiscardRecord.Without(new("../outside", "??")), null, Token));
        Assert.Equal("keep me\n", Read(repo, "file.txt/precious"));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task TheStoreKeepsCopiesForTheChosenTime()
    {
        var folder = Directory.CreateTempSubdirectory("repolark-discards-");
        try
        {
            var clock = new Clock(new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
            var store = new DiscardStore(folder.FullName, clock);
            Directory.CreateDirectory(Path.Combine(folder.FullName, "not ours"));
            var record = new DiscardRecord(new("src/a.txt", "MM"),
                [new("src/a.txt") { Content = [1, 2], IndexContent = [3], IndexMode = "100644" }]);
            await store.SaveAsync(new("C:/code/orchard"), record, 7);

            var entry = Assert.Single(folder.GetDirectories(), d => d.Name != "not ours");
            Assert.Equal([1, 2], File.ReadAllBytes(Path.Combine(entry.FullName, "files", "src", "a.txt")));
            Assert.Equal([3], File.ReadAllBytes(Path.Combine(entry.FullName, "staged", "src", "a.txt")));
            Assert.Contains("orchard", File.ReadAllText(Path.Combine(entry.FullName, "record.json")));

            clock.Now = clock.Now.AddDays(6);
            store.Purge(7);
            Assert.True(Directory.Exists(entry.FullName));
            clock.Now = clock.Now.AddDays(2);
            store.Purge(7);
            Assert.False(Directory.Exists(entry.FullName));
            Assert.True(Directory.Exists(Path.Combine(folder.FullName, "not ours")));

            // A store that cannot write says so, so that the user can be asked.
            var blocked = Path.Combine(folder.FullName, "blocked");
            File.WriteAllText(blocked, "");
            await Assert.ThrowsAnyAsync<IOException>(() => new DiscardStore(blocked).SaveAsync(new("x"), record, 7));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
