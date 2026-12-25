using System.Collections.Concurrent;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

// What the watcher says when Git itself changes the repository.
public sealed class RepositoryWatcherGitTests : IDisposable
{
    private readonly RepositoryFixture _fixture = new();
    private readonly DirectoryInfo _other = Directory.CreateTempSubdirectory("repolark-linked-");
    private readonly BlockingCollection<IReadOnlyCollection<string>?> _calls = [];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public RepositoryWatcherGitTests() => _fixture.Initialize();

    public void Dispose()
    {
        _fixture.Dispose();
        _other.Delete(recursive: true);
    }

    // Waits until a call names the path, or says that anything can have changed.
    private void Expect(string path)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        while (_calls.Take(limit.Token) is { } paths && !paths.Any(p => p.StartsWith(path, StringComparison.Ordinal)))
        {
        }
    }

    [Fact]
    public void AnEditAnIndexChangeAndACheckoutAreReported()
    {
        _fixture.Run("branch", "topic");
        using var watcher = new RepositoryWatcher(_fixture.Root, _calls.Add, RepositoryInspector.Locate(_fixture.Root));
        File.AppendAllText(Path.Combine(_fixture.Root, "hello world.txt"), "second\n");
        Expect("hello world.txt");
        _fixture.Run("add", "--", "hello world.txt");
        Expect(".git/index");
        _fixture.Run("checkout", "-q", "topic");
        Expect(".git/HEAD");
    }

    [Fact]
    public void ALinkedWorktreeReportsWhatGitKeepsElsewhere()
    {
        var linked = Path.Combine(_other.FullName, "linked");
        _fixture.Run("worktree", "add", "-q", "-b", "topic", linked);
        var target = RepositoryInspector.Locate(linked)!;
        Assert.True(RepositoryWatcher.KeepsGitElsewhere(target));
        Assert.False(RepositoryWatcher.KeepsGitElsewhere(RepositoryInspector.Locate(_fixture.Root)));
        File.WriteAllText(Path.Combine(linked, "new.txt"), "new\n");
        using var watcher = new RepositoryWatcher(linked, _calls.Add, target);
        _fixture.Run("-C", linked, "add", "--", "new.txt");
        Expect(".git/index");
        _fixture.Run("-C", linked, "checkout", "-q", "--detach");
        Expect(".git/HEAD");
        _fixture.Run("branch", "another");
        Expect(".git/refs/heads/another");
        _fixture.Run("pack-refs", "--all");
        Expect(".git/packed-refs");
    }

    [Fact]
    public async Task DroppedEventsAreReportedAsAnything()
    {
        using var watcher = new RepositoryWatcher(_fixture.Root, _calls.Add);
        File.WriteAllText(Path.Combine(_fixture.Root, "a.txt"), "a");
        watcher.Lose();
        Assert.True(_calls.TryTake(out var paths, TimeSpan.FromSeconds(20)));
        Assert.Null(paths);

        // More paths than are worth naming come to the same thing.
        await Task.Delay(500, Token);
        while (_calls.TryTake(out _)) { }
        for (var i = 0; i < 700; i++) File.WriteAllText(Path.Combine(_fixture.Root, $"{i}.txt"), "");
        var named = 0;
        while (_calls.TryTake(out paths, TimeSpan.FromSeconds(20)) && paths != null) named += paths.Count;
        Assert.Null(paths);
        Assert.True(named <= 700);
    }

    [Fact]
    public async Task NothingIsReportedOnceItIsClosed()
    {
        var watcher = new RepositoryWatcher(_fixture.Root, _calls.Add);
        File.WriteAllText(Path.Combine(_fixture.Root, "a.txt"), "a");
        watcher.Dispose();
        File.WriteAllText(Path.Combine(_fixture.Root, "b.txt"), "b");
        await Task.Delay(700, Token);
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task ReadingAStatusNeverContactsTheRemote()
    {
        // Git runs this in place of the remote's side of a fetch.
        var contacted = Path.Combine(_other.FullName, "contacted");
        _fixture.Run("remote", "add", "origin", _other.FullName.Replace('\\', '/'));
        _fixture.Run("config", "remote.origin.uploadpack", $"touch '{contacted.Replace('\\', '/')}'; false");
        _fixture.Run("update-ref", "refs/remotes/origin/main", "HEAD");
        _fixture.Run("branch", "--set-upstream-to=origin/main");

        var reader = new GitReader(GitReader.Discover()!);
        var summary = await reader.SummaryAsync(new Repository(_fixture.Root), Token);
        Assert.Equal("origin/main", summary.Status.Upstream);
        Assert.False(File.Exists(contacted));

        _fixture.RunExpecting(128, "fetch", "origin");
        Assert.True(File.Exists(contacted));
    }

    // The newest stash stays what it was, but Git writes its ref again all the same.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStashDroppedBelowTheTopIsReported(bool inLinked)
    {
        foreach (var text in new[] { "one\n", "two\n" })
        {
            File.WriteAllText(Path.Combine(_fixture.Root, "hello world.txt"), text);
            _fixture.Run("stash", "push", "-q");
        }
        var folder = _fixture.Root;
        if (inLinked) _fixture.Run("worktree", "add", "-q", "--detach", folder = Path.Combine(_other.FullName, "linked"));
        using var watcher = new RepositoryWatcher(folder, _calls.Add, RepositoryInspector.Locate(folder));
        _fixture.Run("stash", "drop", "-q", "stash@{1}");
        Expect(".git/refs/stash");
    }
}
