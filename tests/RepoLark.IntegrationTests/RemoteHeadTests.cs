using System.Text.Json;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// The alias refs/remotes/origin/HEAD, which newer Git makes by itself when it fetches. Older Git makes it only in a clone.
public sealed class RemoteHeadTests : IDisposable
{
    private readonly RepositoryFixture _server = new();
    private readonly RepositoryFixture _local = new();
    private static GitReader Reader => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private Repository Local => new(_local.Root);

    public RemoteHeadTests()
    {
        _server.Run("init", "--bare", "--initial-branch=main", "--object-format=sha1", "--template=");
        _local.Initialize();
        _local.Run("push", "--quiet", _server.Root, "main", "main:topic");
    }

    public void Dispose()
    {
        _server.Dispose();
        _local.Dispose();
    }

    // As newer Git leaves it.
    private async Task FetchAsync(string remote)
    {
        await new GitRemoteSync(GitReader.Discover()!).FetchRemoteAsync(Local, remote, true, false, null, Token);
        if (!File.Exists(Path.Combine(_local.Root, ".git", "refs", "remotes", remote, "HEAD"))) _local.Run("remote", "set-head", remote, "main");
    }

    private void Add(string remote) => _local.Run("remote", "add", remote, _server.Root);

    private async Task<string?> BaseAsync() => (await Reader.BranchesAsync(Local, Token)).Base;

    [Fact]
    public async Task AnAliasThatAFetchMadeIsNoBranchAndNoChange()
    {
        Add("origin");
        await FetchAsync("origin");
        _local.Run("branch", "--quiet", "--set-upstream-to=origin/main");
        _local.Run("remote", "set-head", "origin", "--delete");
        async Task<string> Shown() => JsonSerializer.Serialize(new object?[]
        {
            await Reader.RefsAsync(Local, Token), (await Reader.HistoryAsync(Local, _local.Run("rev-parse", "HEAD"), 0, Token)).LabelsById, await Reader.RemoteSetupAsync(Local, "origin", Token),
            await new GitRemoteSync(GitReader.Discover()!).ReadPullStateAsync(Local, Token)
        });
        var before = await Shown();
        Assert.Null(await BaseAsync());

        await FetchAsync("origin");
        Assert.Contains("refs/remotes/origin/HEAD", _local.Run("for-each-ref", "--format=%(refname)"));
        Assert.Equal(before, await Shown());
        Assert.Equal("refs/remotes/origin/main", await BaseAsync());
    }

    [Fact]
    public async Task WithSeveralRemotesTheOneTheBranchFollowsNamesTheDefault()
    {
        Add("upstream");
        await FetchAsync("upstream");
        _local.Run("branch", "--quiet", "--set-upstream-to=upstream/topic");
        Assert.Equal("refs/remotes/upstream/main", await BaseAsync());
        // Fetching another remote does not take it away.
        Add("fork");
        await FetchAsync("fork");
        Assert.Equal("refs/remotes/upstream/main", await BaseAsync());

        _local.Run("branch", "--quiet", "--unset-upstream");
        Assert.Null(await BaseAsync());
        Add("origin");
        await FetchAsync("origin");
        _local.Run("branch", "--quiet", "--set-upstream-to=fork/main");
        Assert.Equal("refs/remotes/origin/main", await BaseAsync());
    }
}
