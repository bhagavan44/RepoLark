using System.Diagnostics;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class RepositoryScannerTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-scan-");

    public void Dispose()
    {
        // Links go first, so deleting never follows one.
        foreach (var link in _root.EnumerateDirectories("link*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            if (link.LinkTarget != null) link.Delete();
        _root.Delete(recursive: true);
    }

    private string At(params string[] parts) => Path.Combine([_root.FullName, .. parts]);

    private string Repository(params string[] parts)
    {
        Directory.CreateDirectory(Path.Combine(At(parts), ".git"));
        return At(parts);
    }

    // A junction on Windows, where symbolic links need a privilege.
    private static void Link(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
            { CreateNoWindow = true, RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public void FindsRepositoriesAndWorktreesButNotWhatIsInsideThemOrSkipped()
    {
        var one = Repository("code", "one");
        Repository("code", "one", "nested");
        var two = Repository("code", "team", "two");
        var worktree = At("code", "worktree");
        Directory.CreateDirectory(worktree);
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: elsewhere\n");
        Repository("code", "node_modules", "package");
        Repository("code", ".cache", "hidden");
        var deepest = Repository("code", "1", "2", "3", "deepest");
        Repository("code", "1", "2", "3", "4", "too-deep");
        Assert.Equal([deepest, one, two, worktree], RepositoryScanner.Scan(At("code"), TestContext.Current.CancellationToken).Order(StringComparer.Ordinal));
        Assert.Equal([one], RepositoryScanner.Scan(one, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void NeverFollowsALinkOutOfTheFolder()
    {
        var outside = Repository("outside", "private");
        Directory.CreateDirectory(At("code"));
        Link(At("code", "link-out"), At("outside"));
        Link(At("code", "link-loop"), At("code"));
        Assert.Empty(RepositoryScanner.Scan(At("code"), TestContext.Current.CancellationToken));
        // The path through the link is really the outside folder.
        Assert.Equal(RepositoryScanner.Resolve(outside), RepositoryScanner.Resolve(At("code", "link-out", "private")));
        Assert.Equal(At("code", "missing"), RepositoryScanner.Resolve(At("code", "missing")));
    }
}
