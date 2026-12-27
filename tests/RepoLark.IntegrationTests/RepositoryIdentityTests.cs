using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class RepositoryIdentityTests : IDisposable
{
    private readonly RepositoryFixture _repo = new();
    // Holds what the tests put outside the fixture's own repository.
    private readonly DirectoryInfo _other = Directory.CreateTempSubdirectory("RepoLark-identity-");

    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _repo.Dispose();
        foreach (var file in _other.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _other.Delete(recursive: true);
    }

    private static Repository Approved(string folder)
    {
        var target = RepositoryInspector.Locate(folder);
        Assert.NotNull(target);
        return new(folder)
        {
            Verify = () => RepositoryInspector.Require(folder, target),
            VerifyGitTarget = actual => RepositoryInspector.CheckGitTarget(target, actual)
        };
    }

    [Fact]
    public async Task LinkedWorktreesShareTheCommonDirectoryAndKeepTheirOwnIdentity()
    {
        _repo.Initialize();
        var linked = Path.Combine(_other.FullName, "linked tree");
        _repo.Run("worktree", "add", "--quiet", "-b", "other", linked);

        var main = RepositoryInspector.Locate(_repo.Root)!;
        var tree = RepositoryInspector.Locate(linked)!;

        Assert.Equal(main.CommonDirectory, tree.CommonDirectory);
        Assert.Equal(main.GitDirectory, main.CommonDirectory);
        Assert.NotEqual(main.GitDirectory, tree.GitDirectory);
        Assert.NotEqual(main.WorkTree, tree.WorkTree);
        Assert.Equal("other", (await Reader.ReadAsync(Approved(linked), Token)).Branch);
    }

    // A Mac's own volume ignores case, so the folders go on a disk image that does not.
    [Fact]
    public async Task FoldersThatDifferOnlyInCaseKeepTheirOwnIdentity()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows folders ignore case.");
        var volume = Path.Combine(_other.FullName, "volume");
        Directory.CreateDirectory(volume);
        var image = Path.Combine(_other.FullName, "case.dmg");
        if (OperatingSystem.IsMacOS())
        {
            Tool("hdiutil", "create", "-quiet", "-size", "64m", "-fs", "Case-sensitive APFS", "-volname", "RepoLarkCase", image);
            Tool("hdiutil", "attach", "-quiet", "-nobrowse", "-mountpoint", volume, image);
        }
        try
        {
            string upper = Path.Combine(volume, "Tree"), lower = Path.Combine(volume, "tree");
            _repo.Initialize();
            // Git set this for the volume the repository is on. It is not true of the one the folders go to.
            _repo.Run("config", "core.ignorecase", "false");
            _repo.Run("worktree", "add", "--quiet", "-b", "upper", upper);
            _repo.Run("worktree", "add", "--quiet", "-b", "lower", lower);
            var (first, second) = (RepositoryInspector.Locate(upper)!, RepositoryInspector.Locate(lower)!);
            Assert.NotEqual(first.WorkTree, second.WorkTree);
            Assert.NotEqual(first.GitDirectory, second.GitDirectory);
            Assert.Equal(first.CommonDirectory, second.CommonDirectory);
            Assert.Equal("upper", (await Reader.ReadAsync(Approved(upper), Token)).Branch);
            Assert.Equal("lower", (await Reader.ReadAsync(Approved(lower), Token)).Branch);
            // Approval of one is not approval of the other.
            Assert.Throws<RepositoryRefusedException>(() => RepositoryInspector.Require(lower, first));
        }
        finally
        {
            if (OperatingSystem.IsMacOS()) Tool("hdiutil", "detach", "-quiet", "-force", volume);
        }
    }

    private static void Tool(string program, params string[] arguments)
    {
        using var process = System.Diagnostics.Process.Start(program, arguments);
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task GitMustConfirmTheApprovedCommonDirectory()
    {
        _repo.Initialize();
        var target = RepositoryInspector.Locate(_repo.Root)!;
        var other = target with { CommonDirectory = _other.FullName };
        var root = Approved(_repo.Root) with
        {
            VerifyGitTarget = actual => RepositoryInspector.CheckGitTarget(other, actual)
        };
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => Reader.ReadAsync(root, Token));
        Assert.Equal("main", (await Reader.ReadAsync(Approved(_repo.Root), Token)).Branch);
    }

    [Fact]
    public async Task RefusalPrecedesStartingTheGitProgram()
    {
        _repo.Initialize();
        var missing = new GitReader(Path.Combine(_other.FullName, "no-such-git"));
        var root = new Repository(_repo.Root)
        {
            Verify = () => throw new RepositoryRefusedException("Unapproved")
        };
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => missing.ReadAsync(root, Token));
    }

    [Fact]
    public async Task NothingRunsOnceTheFolderLeadsToAnotherGitDirectory()
    {
        _repo.Initialize();
        var repository = Approved(_repo.Root);
        await Reader.ReadAsync(repository, Token);

        var moved = Path.Combine(_other.FullName, "moved");
        Directory.Move(Path.Combine(_repo.Root, ".git"), moved);
        File.WriteAllText(Path.Combine(_repo.Root, ".git"), "gitdir: " + moved);
        File.WriteAllText(Path.Combine(_repo.Root, "new.txt"), "new\n");

        await Assert.ThrowsAsync<RepositoryRefusedException>(() => Reader.ReadAsync(repository, Token));
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => new GitWriter(GitReader.Discover()!)
            .StageAsync(repository, [new("new.txt", "??")], Token));
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => new GitRemoteSync(GitReader.Discover()!)
            .ReadPullStateAsync(repository, Token));
        Assert.Equal("?? new.txt", _repo.Run("status", "--porcelain", "--", "new.txt"));
        // Approving what is there now lets Git run again.
        await Reader.ReadAsync(Approved(_repo.Root), Token);
    }

    [Fact]
    public async Task BareRepositoriesAreRefused()
    {
        var bare = Path.Combine(_other.FullName, "bare.git");
        _repo.Run("init", "--quiet", "--bare", "--template=", bare);

        Assert.True(RepositoryInspector.IsBare(bare));
        Assert.Null(RepositoryInspector.Locate(bare));
        Assert.Contains("bare", RepositoryInspector.Read(bare).Unread);
        var error = await Assert.ThrowsAsync<RepositoryRefusedException>(() =>
            Reader.ReadAsync(new(bare) { Verify = () => RepositoryInspector.Require(bare, null) }, Token));
        Assert.Contains("bare", error.Message);
    }

    [Fact]
    public async Task AFolderThatGitWouldNotWorkInIsRefused()
    {
        _repo.Initialize();
        // Git passes over an empty .git and uses the repository further up.
        var inner = Path.Combine(_repo.Root, "inner");
        Directory.CreateDirectory(Path.Combine(inner, ".git"));
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => Reader.ReadAsync(new(inner), Token));

        _repo.Run("config", "core.worktree", _other.FullName);
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => Reader.ReadAsync(new(_repo.Root), Token));
    }
}
