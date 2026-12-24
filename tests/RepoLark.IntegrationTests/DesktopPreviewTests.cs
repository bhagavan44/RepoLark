using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class DesktopPreviewTests
{
    [Fact]
    public async Task PageBoundaryAndRefreshOnDisposableHistory()
    {
        var report = Environment.GetEnvironmentVariable("REPOLARK_PREVIEW_REPORT");
        var count = report == null ? 203 : 100_000;
        var files = report == null ? 10 : 10_000;
        var token = TestContext.Current.CancellationToken;
        using var fixture = new RepositoryFixture();
        fixture.Run("init", "-b", "main", "--template=", "--object-format=sha1");
        fixture.Run("config", "core.autocrlf", "false");
        var data = new StringBuilder("blob\nmark :1\ndata 5\ntest\n\n");
        var merge = count - 199;
        for (var i = 1; i <= count; i++)
        {
            data.Append($"commit refs/heads/main\nmark :{i + 1}\ncommitter Fixture <test@example.invalid> {1700000000 + i} +0000\ndata 5\nrow {i % 10}\n");
            if (i > 1) data.Append($"from :{(i == merge - 1 ? i - 1 : i)}\n");
            if (i == merge) data.Append($"merge :{i - 1}\n");
            if (i == 1)
                for (var j = 0; j < files; j++) data.Append($"M 100644 :1 files/{j:D5}.txt\n");
            data.Append('\n');
        }
        fixture.Import(data.ToString());
        fixture.Run("reset", "--hard", "HEAD");
        Assert.Equal(count.ToString(), fixture.Run("rev-list", "--count", "HEAD"));
        Assert.Equal(files, fixture.Run("ls-files").Split('\n').Length);

        var git = new GitReader(GitReader.Discover()!);
        var root = new Repository(fixture.Root);
        var head = fixture.Run("rev-parse", "HEAD");
        var page = await git.HistoryAsync(root, head, 0, token);
        var next = await git.HistoryAsync(root, head, 200, token);
        Assert.Equal(200, page.Commits.Count);
        Assert.Equal(page.Commits[^1].Parents.Order(), next.Commits.Take(2).Select(c => c.Id).Order());
        Assert.Empty((await git.ReadAsync(root, token)).Files);
        if (report == null) return;

        var lines = new List<string>
        {
            $"{RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}, {fixture.Run("--version")}",
            $"{count} commits, {files} files. Merge at row 200 verified across pages.",
            "Iteration,cold index status ms,warm index status ms,history first page ms"
        };
        var cold = new List<long>();
        var warm = new List<long>();
        var history = new List<long>();
        for (var run = 1; run <= 20; run++)
        {
            // Drop only the disposable index's cached file timestamps. Leave the OS page cache alone.
            fixture.Run("read-tree", "--empty");
            fixture.Run("read-tree", "HEAD");
            var clock = Stopwatch.StartNew();
            Assert.Empty((await git.ReadAsync(root, token)).Files);
            cold.Add(clock.ElapsedMilliseconds);
            fixture.Run("update-index", "--refresh");
            clock.Restart();
            Assert.Empty((await git.ReadAsync(root, token)).Files);
            warm.Add(clock.ElapsedMilliseconds);
            clock.Restart();
            Assert.Equal(200, (await git.HistoryAsync(root, head, 0, token)).Commits.Count);
            history.Add(clock.ElapsedMilliseconds);
            lines.Add($"{run},{cold[^1]},{warm[^1]},{history[^1]}");
        }
        // Nearest rank, ceil(0.95 * 20).
        lines.Add($"p95,{cold.Order().ElementAt(18)},{warm.Order().ElementAt(18)},{history.Order().ElementAt(18)}");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var refresh = git.ReadAsync(root, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        Assert.Empty((await git.ReadAsync(root, token)).Files);
        Assert.False(File.Exists(Path.Combine(fixture.Root, ".git", "index.lock")));
        lines.Add("Refresh cancellation, subsequent status and index lock check passed.");
        await File.WriteAllLinesAsync(report, lines, token);
    }
}
