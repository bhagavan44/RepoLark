using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// The versions behind a diff, and the state of Git LFS files, read with Git itself.
public sealed class GitContentTests : IDisposable
{
    private readonly RepositoryFixture _repo = new();
    private readonly DirectoryInfo _outside = Directory.CreateTempSubdirectory("RepoLark-content-");
    private readonly GitReader _reader = new(GitReader.Discover()!);

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private Repository Root => new(_repo.Root);

    public GitContentTests() => _repo.Initialize();

    public void Dispose()
    {
        _repo.Dispose();
        // The clone here holds Git objects, which are read-only, and Windows does not delete such a file.
        foreach (var file in _outside.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _outside.Delete(recursive: true);
    }

    private string At(string path) => Path.Combine(_repo.Root, path);
    private void Write(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllBytes(At(path), content);
    }

    private void Commit(string message = "Change")
    {
        _repo.Run("add", "--all");
        _repo.Run("commit", "-m", message);
    }

    private Commit Head() => new(_repo.Run("rev-parse", "HEAD"), _repo.Run("log", "-1", "--format=%P").Split(' ', StringSplitOptions.RemoveEmptyEntries), "", "", "");

    private static byte[] Bytes(byte seed) => [0, 1, 2, seed];
    private static string Oid(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));
    private static byte[] Pointer(byte[] content) =>
        Encoding.UTF8.GetBytes($"version https://git-lfs.github.com/spec/v1\noid sha256:{Oid(content)}\nsize {content.Length}\n");

    private string Cache(string storage, byte[] content, byte[]? instead = null)
    {
        var oid = Oid(content);
        var path = Path.Combine(storage, "objects", oid[..2], oid[2..4], oid);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, instead ?? content);
        return path;
    }

    private async Task<FileChange> StatusOf(string path) => (await _reader.ReadAsync(Root, Token)).Files.Single(file => file.Path == path);

    private async Task<FileContents> Working(string path) => await _reader.WorkingContentsAsync(Root, await StatusOf(path), Token);

    [Fact]
    public async Task WorkingFilesCompareTheLastCommitTheIndexAndTheDisk()
    {
        Write("a.bin", Bytes(1));
        Commit();
        Write("a.bin", Bytes(2));
        _repo.Run("add", "a.bin");
        Write("a.bin", Bytes(3));
        var pairs = (await Working("a.bin")).Pairs;
        Assert.Equal([ComparedPart.Staged, ComparedPart.NotStaged], pairs.Select(pair => pair.Part));
        Assert.Equal([Bytes(1), Bytes(2), Bytes(2), Bytes(3)], pairs.SelectMany(pair => new[] { pair.Old.Content!, pair.New.Content! }));
        Assert.Equal(_repo.Run("rev-parse", "HEAD:a.bin"), pairs[0].Old.Id);
        Assert.Equal(_repo.Run("rev-parse", ":a.bin"), pairs[0].New.Id);
        Assert.Null(pairs[1].New.Id);
        Assert.False((await Working("a.bin")).UsesLfs);
    }

    [Fact]
    public async Task AddedDeletedRenamedAndUntrackedFilesHaveTheSidesTheyHave()
    {
        var long1 = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
        Write("old name.bin", long1);
        Write("gone.bin", Bytes(4));
        Write("lost.bin", Bytes(5));
        Commit();
        _repo.Run("mv", "old name.bin", "new 東京.bin");
        Write("new 東京.bin", [.. long1, 9]);
        _repo.Run("add", "new 東京.bin");
        _repo.Run("rm", "--quiet", "gone.bin");
        File.Delete(At("lost.bin"));
        Write("[new].bin", Bytes(6));
        Write("named.bin", Bytes(7));
        _repo.Run("add", "--intent-to-add", "named.bin");

        var renamed = Assert.Single((await Working("new 東京.bin")).Pairs);
        Assert.Equal((long1.Length, long1.Length + 1), ((int)renamed.Old.Size!, (int)renamed.New.Size!));
        Assert.Equal((ContentState.Read, ContentState.Absent), States(Assert.Single((await Working("gone.bin")).Pairs)));
        Assert.Equal((ContentState.Read, ContentState.Absent), States(Assert.Single((await Working("lost.bin")).Pairs)));
        Assert.Equal((ContentState.Absent, ContentState.Read), States(Assert.Single((await Working("[new].bin")).Pairs)));
        Assert.Equal((ContentState.Absent, ContentState.Read), States(Assert.Single((await Working("named.bin")).Pairs)));

        Commit();
        var commit = Head();
        foreach (var file in await _reader.CommitFilesAsync(Root, commit, Token))
        {
            var pair = Assert.Single((await _reader.CommitContentsAsync(Root, commit, file, Token)).Pairs);
            Assert.Equal((file.Code[0] == 'A' ? ContentState.Absent : ContentState.Read, file.Code[0] == 'D' ? ContentState.Absent : ContentState.Read), States(pair));
        }
    }

    private static (ContentState, ContentState) States(VersionPair pair) => (pair.Old.State, pair.New.State);

    [Fact]
    public async Task CommitsCompareWithTheParentOrTheChosenCommit()
    {
        Write("a.bin", Bytes(1));
        Commit();
        var first = Head();
        Write("a.bin", Bytes(2));
        Commit();
        Write("a.bin", Bytes(3));
        Commit();
        var last = Head();
        var file = new FileChange("a.bin", "M.");
        var parent = Assert.Single((await _reader.CommitContentsAsync(Root, last, file, Token)).Pairs);
        Assert.Equal([Bytes(2), Bytes(3)], new[] { parent.Old.Content!, parent.New.Content! });
        var chosen = Assert.Single((await _reader.CommitContentsAsync(Root, last, file, Token, first.Id)).Pairs);
        Assert.Equal([Bytes(1), Bytes(3)], new[] { chosen.Old.Content!, chosen.New.Content! });
        var root = new Commit(_repo.Run("rev-list", "--max-parents=0", "HEAD"), [], "", "", "");
        Assert.Equal((ContentState.Absent, ContentState.Read),
            States(Assert.Single((await _reader.CommitContentsAsync(Root, root, new("hello world.txt", "A."), Token)).Pairs)));
    }

    [Fact]
    public async Task StashesCompareTheirThreeCommits()
    {
        Write("a.bin", Bytes(1));
        Commit();
        Write("a.bin", Bytes(2));
        _repo.Run("add", "a.bin");
        Write("a.bin", Bytes(3));
        Write("new.bin", Bytes(4));
        _repo.Run("stash", "push", "--include-untracked", "--quiet");
        var stash = (await _reader.RefsAsync(Root, Token)).StashEntries[0];
        var files = await _reader.StashFilesAsync(Root, stash, Token);
        var pairs = (await _reader.StashContentsAsync(Root, stash, files.Single(file => file.Path == "a.bin"), Token)).Pairs;
        Assert.Equal([Bytes(1), Bytes(2), Bytes(2), Bytes(3)], pairs.SelectMany(pair => new[] { pair.Old.Content!, pair.New.Content! }));
        var added = Assert.Single((await _reader.StashContentsAsync(Root, stash, files.Single(file => file.Untracked), Token)).Pairs);
        Assert.Equal(ContentState.Absent, added.Old.State);
        Assert.Equal(Bytes(4), added.New.Content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConflictComparesTheTwoSides(bool rebase)
    {
        Write("a.bin", Bytes(1));
        Commit();
        _repo.Run("switch", "--quiet", "-c", "other");
        Write("a.bin", Bytes(2));
        Commit();
        _repo.Run("switch", "--quiet", "main");
        Write("a.bin", Bytes(3));
        Commit();
        _repo.RunExpecting(1, rebase ? "rebase" : "merge", "other");
        var pair = Assert.Single((await Working("a.bin")).Pairs);
        Assert.Equal(ComparedPart.Conflict, pair.Part);
        Assert.Equal([Bytes(3), Bytes(2)], new[] { pair.Old.Content!, pair.New.Content! });
    }

    [Fact]
    public async Task PointersSayWhetherTheirContentIsHereAndMatches()
    {
        byte[][] contents = [Bytes(10), Bytes(11), Bytes(12), Bytes(13)];
        for (var i = 0; i < contents.Length; i++) Write($"{i}.bin", Pointer(contents[i]));
        Commit();
        var storage = At(".git/lfs");
        Cache(storage, contents[0]);
        Cache(storage, contents[1], [0, 1, 2, 99]); // The right size and the wrong hash.
        Cache(storage, contents[2], [0]);
        var commit = Head();
        var versions = new List<FileVersion>();
        for (var i = 0; i < contents.Length; i++)
            versions.Add((await _reader.CommitContentsAsync(Root, commit, new($"{i}.bin", "A."), Token)).Pairs[0].New);
        Assert.Equal([LfsState.Cached, LfsState.Damaged, LfsState.Damaged, LfsState.NotCached], versions.Select(version => version.Lfs));
        Assert.Equal(contents[0], versions[0].Content);
        Assert.All(versions.Skip(1), version => Assert.Null(version.Content));
        Assert.All(versions.Zip(contents), pair => Assert.Equal(new LfsPointer(Oid(pair.Second), 4), pair.First.Pointer));
        Assert.All(versions, version => Assert.False(version.PointerOnDisk));
    }

    [Fact]
    public async Task TheStorageFolderIsOnlyFollowedToASafePlace()
    {
        var content = Bytes(20);
        Write("a.bin", Pointer(content));
        Commit();
        var commit = Head();
        async Task<LfsState> State() => (await _reader.CommitContentsAsync(Root, commit, new("a.bin", "A."), Token)).Pairs[0].New.Lfs;
        Cache(_outside.FullName, content);
        _repo.Run("config", "lfs.storage", _outside.FullName);
        Assert.Equal(LfsState.Cached, await State());
        Cache(At(".git/elsewhere"), content);
        _repo.Run("config", "lfs.storage", "elsewhere");
        Assert.Equal(LfsState.Cached, await State());
        foreach (var unsafePath in new[] { "../..", "//server/share", @"\\server\share" })
        {
            _repo.Run("config", "lfs.storage", unsafePath);
            Assert.Equal(LfsState.FolderUnknown, await State());
        }
        _repo.Run("config", "--unset", "lfs.storage");
        Assert.Equal(LfsState.NotCached, await State());
        // A link is not followed either.
        if (OperatingSystem.IsWindows()) return;
        var real = Cache(_outside.FullName, content);
        var link = Cache(At(".git/lfs"), content);
        File.Delete(link);
        File.CreateSymbolicLink(link, real);
        Assert.Equal(LfsState.NotCached, await State());
    }

    [Fact]
    public async Task ALinkedWorktreeUsesTheFolderOfTheRepository()
    {
        var content = Bytes(21);
        Write("a.bin", Pointer(content));
        Commit();
        Cache(At(".git/lfs"), content);
        var other = Path.Combine(_outside.FullName, "other");
        _repo.Run("worktree", "add", "--quiet", "--detach", other);
        var version = (await _reader.CommitContentsAsync(new(other), Head(), new("a.bin", "A."), Token)).Pairs[0].New;
        Assert.Equal(LfsState.Cached, version.Lfs);
    }

    [Fact]
    public async Task TheDiskHoldsThePointerOrTheContentAndTheIndexCanHoldEither()
    {
        var (before, after) = (Bytes(30), Bytes(31));
        Write(".gitattributes", "*.bin filter=lfs\n"u8.ToArray());
        Write("a.bin", Pointer(before));
        Write("plain.bin", Bytes(32));
        Commit();
        Write("a.bin", Pointer(after));
        var pointer = (await Working("a.bin")).Pairs[0].New;
        Assert.True(pointer.PointerOnDisk);
        Assert.Equal(LfsState.NotCached, pointer.Lfs);

        Write("a.bin", after);
        var pair = (await Working("a.bin")).Pairs[0];
        Assert.Equal((LfsState.NotCached, LfsState.OnDisk), (pair.Old.Lfs, pair.New.Lfs));
        Assert.Equal(new LfsPointer(Oid(after), after.Length), pair.New.Pointer);
        Assert.Equal(after, pair.New.Content);

        Write("plain.bin", Bytes(33));
        Assert.Equal((LfsState.NotUsed, LfsState.OnDisk), ((await Working("plain.bin")).Pairs[0].Old.Lfs, (await Working("plain.bin")).Pairs[0].New.Lfs));
        // What the attributes say now is not what they said for a commit.
        Assert.Equal(LfsState.None, (await _reader.CommitContentsAsync(Root, Head(), new("plain.bin", "A."), Token)).Pairs[0].New.Lfs);
    }

    [Fact]
    public async Task LargeFilesAreNotRead()
    {
        Write("a.bin", Bytes(1));
        Commit();
        using (var stream = File.Create(At("a.bin"))) stream.SetLength(FileContents.Limit + 1L);
        var disk = (await Working("a.bin")).Pairs[0].New;
        Assert.Equal((ContentState.TooLarge, FileContents.Limit + 1L, true), (disk.State, disk.Size!.Value, disk.Content == null));
        Commit();
        var blob = (await _reader.CommitContentsAsync(Root, Head(), new("a.bin", "M."), Token)).Pairs[0].New;
        Assert.Equal((ContentState.TooLarge, FileContents.Limit + 1L, true), (blob.State, blob.Size!.Value, blob.Content == null));
    }

    [Fact]
    public async Task LinksAreNeverFollowed()
    {
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllBytes(Path.Combine(_outside.FullName, "secret.bin"), Bytes(40));
        Write("a.bin", Bytes(1));
        Write("folder/b.bin", Bytes(2));
        Commit();
        File.Delete(At("a.bin"));
        File.CreateSymbolicLink(At("a.bin"), Path.Combine(_outside.FullName, "secret.bin"));
        Assert.Empty((await Working("a.bin")).Pairs);
        Directory.Delete(At("folder"), recursive: true);
        Directory.CreateSymbolicLink(At("folder"), _outside.FullName);
        File.WriteAllBytes(Path.Combine(_outside.FullName, "b.bin"), Bytes(41));
        Assert.Empty((await _reader.WorkingContentsAsync(Root, new("folder/b.bin", ".M"), Token)).Pairs);
        Commit();
        Assert.Empty((await _reader.CommitContentsAsync(Root, Head(), new("a.bin", "T."), Token)).Pairs);
    }

    [Fact]
    public async Task AFileThatKeepsChangingIsNeverHalfRead()
    {
        Write("a.bin", new byte[100]);
        Commit();
        byte[][] versions = [Enumerable.Repeat((byte)1, 300_000).ToArray(), Enumerable.Repeat((byte)2, 500_000).ToArray()];
        Write("a.bin", versions[0]);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var writer = Task.Run(async () =>
        {
            for (var i = 0; !stop.IsCancellationRequested; i++)
            {
                await File.WriteAllBytesAsync(At("next"), versions[i % 2], Token);
                try { File.Move(At("next"), At("a.bin"), overwrite: true); }
                catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException) { }
                await Task.Delay(5, Token);
            }
        }, Token);
        for (var i = 0; i < 10; i++)
        {
            var version = (await _reader.WorkingContentsAsync(Root, new("a.bin", ".M"), Token)).Pairs[0].New;
            if (version.State == ContentState.Changing) continue;
            Assert.Equal(ContentState.Read, version.State);
            Assert.Contains(versions, content => content.AsSpan().SequenceEqual(version.Content));
        }
        await stop.CancelAsync();
        await writer;
    }

    // Git is run through a script that notes each call. The filters and the transport note it if they ever run.
    [Fact]
    public async Task NothingIsDownloadedAndNoFilterRuns()
    {
        if (OperatingSystem.IsWindows()) return;
        var (calls, ran) = (Path.Combine(_outside.FullName, "calls"), Path.Combine(_outside.FullName, "ran"));
        var trap = Path.Combine(_outside.FullName, "trap");
        ShellScript.Write(trap, $"echo \"$@\" >> '{ran}'\nexit 1");
        var git = Path.Combine(_outside.FullName, "git");
        ShellScript.Write(git, $"echo \"$GIT_LFS_SKIP_SMUDGE $GIT_NO_LAZY_FETCH $@\" >> '{calls}'\nexec '{GitReader.Discover()}' \"$@\"");
        Write(".gitattributes", "*.bin filter=lfs diff=lfs\n"u8.ToArray());
        Write("a.bin", Pointer(Bytes(50)));
        Commit();
        foreach (var name in new[] { "smudge", "clean", "process" }) _repo.Run("config", $"filter.lfs.{name}", $"'{trap}' {name}");
        _repo.Run("config", "filter.lfs.required", "true");
        _repo.Run("config", "diff.lfs.textconv", $"'{trap}' textconv");
        _repo.Run("config", "diff.external", trap);
        // A missing object, in a clone that would get it from its remote.
        _repo.Run("remote", "add", "origin", "ext::" + trap + " remote");
        _repo.Run("config", "protocol.ext.allow", "always");
        _repo.Run("config", "remote.origin.promisor", "true");
        _repo.Run("config", "remote.origin.partialclonefilter", "blob:none");
        _repo.Run("config", "extensions.partialClone", "origin");
        _repo.Run("config", "core.repositoryFormatVersion", "1");
        Write("a.bin", Bytes(51));

        var reader = new GitReader(git);
        var commit = Head();
        var working = await reader.WorkingContentsAsync(Root, new("a.bin", ".M"), Token);
        Assert.Equal((LfsState.NotCached, LfsState.OnDisk), (working.Pairs[0].Old.Lfs, working.Pairs[0].New.Lfs));
        Assert.Equal(LfsState.NotCached, (await reader.CommitContentsAsync(Root, commit, new("a.bin", "A."), Token)).Pairs[0].New.Lfs);
        var blob = _repo.Run("rev-parse", "HEAD:a.bin");
        var stored = At($".git/objects/{blob[..2]}/{blob[2..]}");
        File.SetAttributes(stored, FileAttributes.Normal);
        File.Delete(stored);
        var missing = (await reader.CommitContentsAsync(Root, commit, new("a.bin", "A."), Token)).Pairs[0].New;
        Assert.Equal((ContentState.NotInRepository, blob), (missing.State, missing.Id));

        Assert.False(File.Exists(ran), File.Exists(ran) ? await File.ReadAllTextAsync(ran, Token) : null);
        string[] allowed = ["ls-files", "cat-file", "check-attr", "rev-parse", "config", "diff-tree"];
        foreach (var call in await File.ReadAllLinesAsync(calls, Token))
        {
            Assert.StartsWith("1 1 ", call);
            Assert.Contains(call[4..].Split(' '), allowed.Contains);
            Assert.DoesNotContain("--filters", call);
            Assert.DoesNotContain("--textconv", call);
        }
    }

    [Fact]
    public async Task APartialCloneSaysWhatItDoesNotHave()
    {
        Write("a.bin", Bytes(1));
        Commit();
        _repo.Run("config", "uploadpack.allowFilter", "true");
        var clone = Path.Combine(_outside.FullName, "clone");
        _repo.Run("clone", "--quiet", "--no-checkout", "--filter=blob:none", new Uri(_repo.Root).AbsoluteUri, clone);
        for (var i = 0; i < 2; i++)
        {
            var version = (await _reader.CommitContentsAsync(new(clone), Head(), new("a.bin", "A."), Token)).Pairs[0].New;
            Assert.Equal((ContentState.NotInRepository, null), (version.State, version.Size));
        }
    }

    [Fact]
    public async Task CancelingStopsTheRead()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _reader.WorkingContentsAsync(Root, new("hello world.txt", ".M"), canceled.Token));
    }
}
