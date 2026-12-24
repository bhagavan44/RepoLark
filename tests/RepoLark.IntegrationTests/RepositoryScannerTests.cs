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
    public void ExplicitReviewFindsNestedAndLinkedTreesOnceAndReportsUnreadablePaths()
    {
        string Tree(params string[] parts)
        {
            var root = Repository(parts);
            File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/main");
            return root;
        }
        var parent = Tree("code", "parent");
        var child = Tree("code", "parent", "child");
        Tree("code", "obj", "generated");
        Tree("code", "custom", "ignored");
        var linked = Directory.CreateDirectory(At("code", "linked")).FullName;
        var data = Directory.CreateDirectory(At("linked-data")).FullName;
        File.WriteAllText(Path.Combine(data, "HEAD"), "ref: refs/heads/other");
        File.WriteAllText(Path.Combine(data, "commondir"), Path.Combine(parent, ".git"));
        File.WriteAllText(Path.Combine(linked, ".git"), "gitdir: " + data);
        Link(At("code", "link-loop"), At("code"));
        var report = RepositoryScanner.Discover([At("code"), parent, At("missing")], 2, ["custom"],
            TestContext.Current.CancellationToken);
        Assert.Equal(new[] { parent, child, linked }.Order(), report.Candidates.Select(c => c.Path).Order());
        Assert.Contains(report.Notices, n => n.Contains("link-loop"));
        Assert.Contains(report.Notices, n => n.Contains("missing"));
        Assert.Equal(Assert.Single(report.Candidates, c => c.Path == parent).Target.CommonDirectory,
            Assert.Single(report.Candidates, c => c.Path == linked).Target.CommonDirectory);
        var shallow = RepositoryScanner.Discover([At("code")], 1, ["custom"], TestContext.Current.CancellationToken);
        Assert.DoesNotContain(shallow.Candidates, c => c.Path == child);
        Assert.Throws<OperationCanceledException>(() =>
            RepositoryScanner.Discover([At("code")], 4, [], new CancellationToken(true)));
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
