namespace RepoLark.Core.Tests;

public class HostLinkTests
{
    [Theory]
    [InlineData("https://someone:secret@github.com/acme/web.git", "https", "github.com", null, "acme/web")]
    [InlineData("git@github.com:acme/web.git", "https", "github.com", null, "acme/web")]
    [InlineData("ssh://git@gitlab.example.com:2222/group/sub/web", "https", "gitlab.example.com", null, "group/sub/web")]
    [InlineData("http://token@gitlab.example.com:8080/group/web.git", "http", "gitlab.example.com", 8080, "group/web")]
    public void AWebAddressKeepsNoSignIn(string url, string scheme, string host, int? port, string path) =>
        Assert.Equal(new WebRemote(scheme, host, port, path), WebRemote.FromUrl(url));

    [Theory]
    [InlineData(@"C:\code\web")]
    [InlineData("../web.git")]
    [InlineData("file:///code/web.git")]
    [InlineData("ext::ssh git@example.com")]
    [InlineData("https://github.com")]
    [InlineData("git@github.com:acme/../other")]
    [InlineData("https://github.com/acme/web\nmore")]
    public void WhatIsNotOnTheWebHasNoAddress(string url) => Assert.Null(WebRemote.FromUrl(url));

    private static string? Request(string url, string source = "feature/a#1", string target = "main",
        HostType? type = null)
    {
        var remote = WebRemote.FromUrl(url)!;
        return (type ?? HostLinks.TypeOf(remote)) is { } known
            ? HostLinks.ReviewRequest(remote, known, source, target)?.AbsoluteUri : null;
    }

    [Theory]
    [InlineData("git@github.com:acme/web.git",
        "https://github.com/acme/web/compare/main...feature/a%231?expand=1")]
    [InlineData("https://gitlab.com/group/sub/web.git",
        "https://gitlab.com/group/sub/web/-/merge_requests/new?merge_request%5Bsource_branch%5D=feature%2Fa%231&merge_request%5Btarget_branch%5D=main")]
    [InlineData("git@bitbucket.org:acme/web.git",
        "https://bitbucket.org/acme/web/pull-requests/new?source=feature%2Fa%231&dest=main")]
    [InlineData("https://acme@dev.azure.com/acme/Big%20Project/_git/web",
        "https://dev.azure.com/acme/Big%20Project/_git/web/pullrequestcreate?sourceRef=feature%2Fa%231&targetRef=main")]
    [InlineData("git@ssh.dev.azure.com:v3/acme/Project/web",
        "https://dev.azure.com/acme/Project/_git/web/pullrequestcreate?sourceRef=feature%2Fa%231&targetRef=main")]
    [InlineData("https://acme.visualstudio.com/Project/_git/web",
        "https://acme.visualstudio.com/Project/_git/web/pullrequestcreate?sourceRef=feature%2Fa%231&targetRef=main")]
    public void AReviewRequestOpensWithBothBranches(string url, string page) => Assert.Equal(page, Request(url));

    [Theory]
    [InlineData("git@git.example.com:acme/web.git")]
    [InlineData("git@github.com:web.git")]
    [InlineData("https://dev.azure.com/acme/web")]
    public void AnUnknownHostOrAddressHasNoLink(string url) => Assert.Null(Request(url));

    [Fact]
    public void TheTypeTheUserGaveAHostWins()
    {
        var remote = WebRemote.FromUrl("git@git.example.com:acme/web.git")!;
        Assert.Equal(HostType.GitLab, HostLinks.TypeOf(remote, [new("git.example.com", HostType.GitLab)]));
        Assert.Null(HostLinks.TypeOf(remote, [new("git.example.com", HostType.Other)]));
        Assert.Null(HostLinks.TypeOf(WebRemote.FromUrl("git@github.com:a/b")!, [new("github.com", HostType.Other)]));
        // A server of one's own is not bitbucket.org, whose addresses differ.
        Assert.Null(HostLinks.ReviewRequest(remote, HostType.Bitbucket, "dev", "main"));
        Assert.Equal("merge request", HostLinks.RequestName(HostType.GitLab));
        Assert.Equal("pull request", HostLinks.RequestName(HostType.AzureDevOps));
    }

    [Fact]
    public void ANewReleasePageCarriesWhatTheHostCanTake()
    {
        var github = WebRemote.FromUrl("git@github.com:acme/web.git")!;
        Assert.Equal("https://github.com/acme/web/releases/new?tag=v2.4.0&title=v2.4.0&target=release%2F2",
            HostLinks.Release(github, HostType.GitHub, "v2.4.0", "release/2")!.AbsoluteUri);
        Assert.Equal("https://github.com/acme/web/releases/new?target=main",
            HostLinks.Release(github, HostType.GitHub, null, "main")!.AbsoluteUri);
        var gitlab = WebRemote.FromUrl("git@gitlab.com:acme/web.git")!;
        Assert.Equal("https://gitlab.com/acme/web/-/releases/new?tag_name=v2.4.0",
            HostLinks.Release(gitlab, HostType.GitLab, "v2.4.0", "main")!.AbsoluteUri);
        Assert.Null(HostLinks.Release(github, HostType.AzureDevOps, "v2.4.0", "main"));
    }
}
