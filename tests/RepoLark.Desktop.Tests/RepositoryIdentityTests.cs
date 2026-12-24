using System.Diagnostics;
using Avalonia.Headless.XUnit;
using RepoLark.Core;
using RepoLark.Desktop;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop.Tests;

// Trust follows where a folder leads. These need only the files Git would look at.
public sealed class RepositoryIdentityTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-identity-");

    public void Dispose() => _root.Delete(recursive: true);

    private string GitDirectory(string name)
    {
        var path = Directory.CreateDirectory(Path.Combine(_root.FullName, name)).FullName;
        File.WriteAllText(Path.Combine(path, "HEAD"), "ref: refs/heads/main\n");
        return path;
    }

    private string Tree(string name, string gitDirectory)
    {
        var path = Directory.CreateDirectory(Path.Combine(_root.FullName, name)).FullName;
        File.WriteAllText(Path.Combine(path, ".git"), "gitdir: " + gitDirectory);
        return path;
    }

    private static void Point(string tree, string gitDirectory) =>
        File.WriteAllText(Path.Combine(tree, ".git"), "gitdir: " + gitDirectory);

    [Fact]
    public async Task ARepositoryThatLeadsSomewhereElseNeedsApprovalAgain()
    {
        var folder = Tree("project", GitDirectory("first"));
        var other = GitDirectory("second");
        var store = new Store { State = new() { Repositories = [new(folder, false, DateTimeOffset.UnixEpoch)] } };
        var state = new AppState(store);
        var item = Assert.Single(state.Repositories);
        var reader = new WindowTests.Reader();

        // Saved without a target by an earlier version, it gets one when first read.
        await state.RefreshAsync(state.Repositories, reader, TestContext.Current.CancellationToken);
        var saved = Assert.Single(store.State.Repositories).Target;
        Assert.Equal(RepositoryInspector.Locate(folder), saved);
        Assert.NotNull(saved);

        Point(folder, other);
        var restored = new AppState(store);
        var moved = Assert.Single(restored.Repositories);
        Assert.False(restored.IsTrusted(moved));
        await restored.RefreshAsync(restored.Repositories, reader, TestContext.Current.CancellationToken);
        // No status means Git did not run.
        Assert.Null(moved.Status);
        Assert.Equal("Folder changed", moved.Problem);
        Assert.Throws<RepositoryRefusedException>(() => moved.Repository.Verify!());
        Assert.Equal(saved, Assert.Single(store.State.Repositories).Target);
        // An open tab is held to what was approved too.
        Assert.False(state.IsTrusted(item));
        Assert.Throws<RepositoryRefusedException>(() => item.Repository.Verify!());
    }

    [Fact]
    public void CaseDistinctProjectsOnTheSameVolumeNeedSeparateApproval()
    {
        var first = Tree("Project", GitDirectory("first"));
        if (Directory.Exists(Path.Combine(_root.FullName, "project"))) return;
        var second = Tree("project", GitDirectory("second"));
        var state = new AppState();
        var item = state.Get(first);
        state.Note(item);
        state.Remember(item, new("main", "No upstream", []));
        Assert.NotSame(item, state.Get(second));
        Assert.False(state.IsTrusted(state.Get(second)));
    }

    [Fact]
    public void ATrustedFolderCoversARepositoryReplacedInsideIt()
    {
        var folder = Tree("project", GitDirectory("first"));
        var other = GitDirectory("second");
        var state = new AppState(new Store());
        state.AddFolder(_root.FullName);
        var item = Assert.Single(state.Found([folder]));
        Assert.True(state.Note(item));

        Point(folder, other);

        Assert.True(state.IsTrusted(item));
        Assert.True(state.Note(item));
        item.Repository.Verify!();
    }

    // A junction on Windows, which needs no special rights there as a symbolic link does.
    private static void Link(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public void ALinkToAKnownRepositoryOpensItsEntryAndARetargetedLinkIsNotTrusted()
    {
        var first = Tree("first", GitDirectory("first-data"));
        var second = Tree("second", GitDirectory("second-data"));
        var link = Path.Combine(_root.FullName, "link");
        Link(link, first);
        var state = new AppState(new Store());
        var item = state.Get(first);
        state.Note(item);
        state.Remember(item, new("main", "No upstream", []));

        Assert.Same(item, state.Get(link));

        // Trusted only by way of the link this time.
        state.Forget(item);
        var linked = state.Get(link);
        state.Note(linked);
        state.Remember(linked, new("main", "No upstream", []));
        Directory.Delete(link);
        Link(link, second);
        Assert.False(state.IsTrusted(linked));
        // The real folder is its own entry, not the link that now leads to it.
        Assert.NotSame(linked, state.Get(second));
        Directory.Delete(link);
    }

    [AvaloniaFact]
    public async Task ARepositoryThatLeadsSomewhereElseShowsTheTrustPromptWhenOpened()
    {
        var folder = Tree("project", GitDirectory("first"));
        var approved = RepositoryInspector.Locate(folder);
        var store = new Store
        {
            State = new() { Repositories = [new(folder, false, DateTimeOffset.UnixEpoch, Target: approved)] }
        };
        Point(folder, GitDirectory("second"));
        var window = new MainWindow(new WindowTests.Reader(), store);
        window.Show();

        window.OpenFolder(folder);

        Assert.True(window.ActiveView!.Trust.IsVisible);
        Assert.False(window.ActiveView.Workspace.IsVisible);

        await window.ActiveView.TrustAsync();

        // Approving keeps the new target, and the tab is restored next time.
        var kept = Assert.Single(store.State.Repositories).Target;
        Assert.NotEqual(approved, kept);
        Assert.Equal(RepositoryInspector.Locate(folder), kept);
        Assert.Equal([folder], store.State.OpenTabs);
        window.Close();
    }
}
