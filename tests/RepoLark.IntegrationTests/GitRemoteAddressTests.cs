using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitRemoteAddressTests
{
    [Fact]
    public async Task TakesTheUpstreamsRemoteThenOriginThenTheOnlyOne()
    {
        using var fixture = new RepositoryFixture();
        fixture.Initialize();
        var git = new GitReader(GitReader.Discover()!);
        var repository = new Repository(fixture.Root);
        Task<string?> Address() => git.RemoteAddressAsync(repository, TestContext.Current.CancellationToken);

        Assert.Null(await Address());
        fixture.Run("remote", "add", "work", "https://example.invalid/work.git");
        Assert.Equal("https://example.invalid/work.git", await Address());
        fixture.Run("remote", "add", "other", "https://example.invalid/other.git");
        Assert.Null(await Address());
        fixture.Run("remote", "add", "origin", "short:origin.git");
        fixture.Run("config", "url.https://example.invalid/.insteadOf", "short:");
        Assert.Equal("https://example.invalid/origin.git", await Address());
        fixture.Run("update-ref", "refs/remotes/other/main", "HEAD");
        fixture.Run("branch", "--set-upstream-to=other/main");
        Assert.Equal("https://example.invalid/other.git", await Address());
    }
}
