using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class RepositoryWatcherTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-watch-");

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData("src/a.cs", true)]
    [InlineData(".gitignore", true)]
    [InlineData(".git/HEAD", true)]
    [InlineData(".git/index", true)]
    [InlineData(".git/refs/heads/main", true)]
    [InlineData(".git", false)]
    [InlineData(".git/index.lock", false)]
    [InlineData(".git/objects/ab/cdef", false)]
    [InlineData(".git/config", false)]
    public void IgnoresWhatSaysNothingNew(string path, bool matters) => Assert.Equal(matters, RepositoryWatcher.Matters(path));

    [Fact]
    public async Task ABurstOfWritesIsReportedOnce()
    {
        var calls = new List<IReadOnlyCollection<string>?>();
        var first = new TaskCompletionSource();
        Directory.CreateDirectory(Path.Combine(_root.FullName, "src"));
        using var watcher = new RepositoryWatcher(_root.FullName, paths =>
        {
            lock (calls) calls.Add(paths);
            first.TrySetResult();
        });
        for (var i = 0; i < 5; i++) File.WriteAllText(Path.Combine(_root.FullName, "src", $"{i}.txt"), "text");
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await Task.Delay(700, TestContext.Current.CancellationToken);
        if (calls.Count != 1) Assert.Fail(string.Join(" | ", calls.Select(c => c == null ? "all" : string.Join(",", c))));
        var all = Assert.Single(calls)!;
        Assert.Contains("src/4.txt", all);
    }
}
