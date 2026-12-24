using System.Security.AccessControl;
using System.Security.Principal;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class NewRepositoryTests : IDisposable
{
    private readonly RepositoryFixture _fixture = new();
    private static readonly string Git = GitReader.Discover()!;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    private GitInitializer Initializer() => new(Git, Path.Combine(_fixture.Root, "empty.gitconfig"));

    private string Folder(string name = "project") => Directory.CreateDirectory(Path.Combine(_fixture.Root, name)).FullName;

    private static NewRepository At(string folder, string branch = "main") =>
        new(folder, branch) { Verify = () => NewRepositoryFolder.Require(folder) };

    private static IEnumerable<string> Entries(string folder) =>
        Directory.EnumerateFileSystemEntries(folder).Select(path => Path.GetFileName(path));

    [Theory]
    [InlineData("new project", "main")]
    [InlineData("-überraschung 项目", "feature/ça-va")]
    public async Task MakesAnUnbornRepositoryThatTakesItsFirstCommit(string name, string branch)
    {
        var folder = Folder(name);
        await Initializer().InitializeAsync(At(folder, branch), Token);

        Assert.Equal([".git"], Entries(folder));
        var repository = new Repository(folder);
        var reader = new GitReader(Git);
        var status = await reader.ReadAsync(repository, Token);
        Assert.Equal((branch + " · No commits", null), (status.Branch, status.Head));

        _fixture.Run("-C", folder, "config", "user.name", "Fixture");
        _fixture.Run("-C", folder, "config", "user.email", "test@example.invalid");
        _fixture.Run("-C", folder, "config", "commit.gpgsign", "false");
        File.WriteAllText(Path.Combine(folder, "first file.txt"), "first\n");
        var writer = new GitWriter(Git);
        var files = (await reader.ReadAsync(repository, Token)).Files;
        await writer.StageAsync(repository, files, Token);
        await writer.UnstageAsync(repository, (await reader.ReadAsync(repository, Token)).Files, Token);
        Assert.True(Assert.Single((await reader.ReadAsync(repository, Token)).Files).Untracked);
        await writer.StageAsync(repository, files, Token);
        _fixture.Run("-C", folder, "commit", "--quiet", "-m", "First");

        Assert.Equal("refs/heads/" + branch, _fixture.Run("-C", folder, "symbolic-ref", "HEAD"));
        Assert.Equal("first file.txt", _fixture.Run("-C", folder, "ls-tree", "-r", "--name-only", "HEAD"));
        Assert.Equal("1", _fixture.Run("-C", folder, "rev-list", "--count", "HEAD"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("-option")]
    [InlineData("a..b")]
    [InlineData("HEAD")]
    [InlineData("release/*")]
    [InlineData("name.lock")]
    public async Task RefusesANameGitDoesNotAllow(string branch)
    {
        var folder = Folder();
        await Assert.ThrowsAsync<RefusedException>(() => Initializer().InitializeAsync(At(folder, branch), Token));
        Assert.Empty(Entries(folder));
    }

    [Fact]
    public async Task RefusesAFolderThatIsNotFreeAndLeavesItAsItWas()
    {
        var initializer = Initializer();
        async Task Refused(string folder, string why)
        {
            var before = Directory.EnumerateFileSystemEntries(_fixture.Root, "*", SearchOption.AllDirectories).Order().ToArray();
            var error = await Assert.ThrowsAsync<RepositoryRefusedException>(
                () => initializer.InitializeAsync(At(folder), Token));
            Assert.Contains(why, error.Message);
            Assert.Equal(before, Directory.EnumerateFileSystemEntries(_fixture.Root, "*", SearchOption.AllDirectories).Order());
        }

        var taken = Folder("taken");
        File.WriteAllText(Path.Combine(taken, ".hidden"), "mine");
        await Refused(taken, "not empty");

        var existing = Folder("existing");
        await initializer.InitializeAsync(At(existing), Token);
        await Refused(existing, "already holds a repository");
        await Refused(Path.Combine(existing, ".git"), "bare repository");
        var inside = Directory.CreateDirectory(Path.Combine(existing, "sub", "inner")).FullName;
        await Refused(inside, "inside the repository");

        var bare = Folder("bare.git");
        _fixture.Run("init", "--bare", "--template=", bare);
        await Refused(bare, "bare repository");
        await Refused(Directory.CreateDirectory(Path.Combine(bare, "refs", "mine")).FullName, "inside the repository");

        await Refused(Path.Combine(_fixture.Root, "absent"), "does not exist");
        await Refused(Path.Combine(taken, ".hidden"), "is a file");
        Assert.Equal("Enter the full path of a folder.", NewRepositoryFolder.Problem("relative"));
    }

    [Theory]
    [InlineData("readme.txt")]
    [InlineData(".git")]
    public async Task GivesUpWhenSomethingAppearsInTheFolderMeanwhile(string appears)
    {
        var folder = Folder();
        var initializer = Initializer();
        initializer.Prepared = () => File.WriteAllText(Path.Combine(folder, appears), "theirs");

        await Assert.ThrowsAsync<RefusedException>(() => initializer.InitializeAsync(At(folder), Token));

        Assert.Equal([appears], Entries(folder));
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(folder, appears)));
    }

    [Fact]
    public async Task StoppingLeavesTheFolderEmpty()
    {
        var folder = Folder();
        var initializer = Initializer();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        initializer.Prepared = stop.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initializer.InitializeAsync(At(folder), stop.Token));

        Assert.Empty(Entries(folder));
    }

    [Fact]
    public async Task SaysWhenTheFolderCannotBeWrittenTo()
    {
        var folder = Folder();
        using var denied = Deny(folder);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Initializer().InitializeAsync(At(folder), Token));
        Assert.Empty(Entries(folder));
    }

    // Takes away the right to add to a folder until disposed.
    private static IDisposable Deny(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            var directory = new DirectoryInfo(folder);
            var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,
                FileSystemRights.CreateDirectories | FileSystemRights.CreateFiles, AccessControlType.Deny);
            var security = directory.GetAccessControl();
            security.AddAccessRule(rule);
            directory.SetAccessControl(security);
            return new Restore(() =>
            {
                if (!OperatingSystem.IsWindows()) return;
                security.RemoveAccessRule(rule);
                directory.SetAccessControl(security);
            });
        }
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Root writes anywhere.");
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new Restore(() =>
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, mode);
        });
    }

    private sealed class Restore(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    [Fact]
    public async Task SuggestsTheBranchNameGitIsSetTo()
    {
        Assert.Equal("main", await Initializer().DefaultBranchAsync(Token));
        File.WriteAllText(Path.Combine(_fixture.Root, "empty.gitconfig"), "[init]\n\tdefaultBranch = trunk\n");
        Assert.Equal("trunk", await Initializer().DefaultBranchAsync(Token));
    }

    [Fact]
    public void ShowsWhereALinkedFolderLeads()
    {
        var real = Folder("real");
        var link = Path.Combine(_fixture.Root, "link");
        try
        {
            Directory.CreateSymbolicLink(link, real);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This account cannot make links.");
        }
        Assert.Null(NewRepositoryFolder.Problem(link));
        Assert.Equal(NewRepositoryFolder.Resolve(real), NewRepositoryFolder.Resolve(link));
        Directory.Delete(link);
    }
}
