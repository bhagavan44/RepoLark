using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public sealed class PullRequestGitTests : IDisposable
{
    private readonly RepositoryFixture _origin = new();
    private readonly RepositoryFixture _local = new();
    private readonly GitRemoteSync _sync = new(GitReader.Discover()!);
    private readonly GitReader _reader = new(GitReader.Discover()!);

    public PullRequestGitTests()
    {
        _origin.Run("init", "--bare", "--initial-branch=main", "--object-format=sha1", "--template=");
        _local.Initialize();
        _local.Run("remote", "add", "origin", _origin.Root);
        _local.Run("push", "--quiet", "--set-upstream", "origin", "main");
    }

    public void Dispose()
    {
        _origin.Dispose();
        _local.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private Repository Local => new(_local.Root);

    [Fact]
    public async Task TheRemoteSaysWhereABranchIsNow()
    {
        var plan = await _reader.PlanPushAsync(Local, null, null, Token);
        var (request, address) = (plan.Request(false), plan.Remote.PushUrls[0]);
        Assert.Equal(plan.Commit, await _sync.PublishedTipAsync(Local, request, address, false, Token));
        // Moved by someone else, which is not known here.
        var other = _origin.Run("commit-tree", "-m", "Other", "main^{tree}");
        _origin.Run("update-ref", "refs/heads/main", other);
        Assert.Equal(other, await _sync.PublishedTipAsync(Local, request, address, false, Token));
        Assert.Equal(plan.Commit, _local.Run("rev-parse", "origin/main"));
        Assert.Null(await _sync.PublishedTipAsync(Local, request with { Target = "gone" }, address, false, Token));

        // Another address than the reviewed one is not asked.
        _local.Run("remote", "set-url", "origin", _origin.Root + "-other");
        await Assert.ThrowsAsync<RefusedException>(() => _sync.PublishedTipAsync(Local, request, address, false, Token));
    }

    [Fact]
    public async Task ATemplateComesFromTheCommitAndNeverThroughALink()
    {
        string Commit(string path, string text)
        {
            var full = Path.Combine(_local.Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
            _local.Run("add", "--", path);
            _local.Run("commit", "--quiet", "-m", path);
            return _local.Run("rev-parse", "HEAD");
        }
        Task<string?> Template(string commit) => _reader.PullRequestTemplateAsync(Local, commit, Token);

        Assert.Null(await Template(_local.Run("rev-parse", "HEAD")));
        Assert.Equal("docs\n", await Template(Commit("docs/pull_request_template.md", "docs\n")));
        Assert.Equal("root\n", await Template(Commit("PULL_REQUEST_TEMPLATE.md", "root\r\n")));
        Assert.Equal("azure\n", await Template(Commit(".azuredevops/pull_request_template.md", "azure\n")));
        var github = Commit(".github/pull_request_template.md", "github\n");
        // What is on disk only does not count.
        File.WriteAllText(Path.Combine(_local.Root, ".github/pull_request_template.md"), "changed\n");
        Assert.Equal("github\n", await Template(github));
        Assert.Null(await Template(Commit(".github/pull_request_template.md", new string('x', 70_000))));

        var blob = _local.Run("rev-parse", "HEAD:hello world.txt");
        _local.Run("rm", "-r", "-q", "-f", ".github", ".azuredevops", "docs", "PULL_REQUEST_TEMPLATE.md");
        _local.Run("update-index", "--add", "--cacheinfo", $"120000,{blob},pull_request_template.md");
        _local.Run("commit", "--quiet", "-m", "Link");
        Assert.Null(await Template(_local.Run("rev-parse", "HEAD")));
    }
}
