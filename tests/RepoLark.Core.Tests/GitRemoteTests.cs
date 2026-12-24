using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class GitRemoteTests
{
    [Theory]
    [InlineData("https://me:s3cret@example.com/team/app.git?token=s3cret#s3cret", "example.com/team/app", RemoteTransport.Http)]
    [InlineData("http://s3cret@example.com:8080/app", "example.com:8080/app", RemoteTransport.Http)]
    [InlineData("git@example.com:team/app.git", "example.com/team/app", RemoteTransport.Ssh)]
    [InlineData("ssh://git@example.com:2222/team/app.git", "example.com:2222/team/app", RemoteTransport.Ssh)]
    [InlineData("git+ssh://git@example.com/app", "example.com/app", RemoteTransport.Ssh)]
    [InlineData("me:s3cret@example.com:app.git", "An address that cannot be read", RemoteTransport.Ssh)]
    [InlineData("git://example.com/app.git", "example.com/app", RemoteTransport.Git)]
    [InlineData("/srv/git/app.git", "/srv/git/app.git", RemoteTransport.Local)]
    [InlineData("../app", "../app", RemoteTransport.Local)]
    [InlineData("./a:b", "./a:b", RemoteTransport.Local)]
    [InlineData("C:/code/app", "C:/code/app", RemoteTransport.Local)]
    [InlineData("file:///srv/git/app.git", "/srv/git/app.git", RemoteTransport.Local)]
    public void AnAddressIsShownWithoutSecretsAndCanBeFetched(string url, string shown, RemoteTransport transport)
    {
        var address = RemoteAddress.Parse(url);
        Assert.Equal((shown, transport, null), (address.Display, address.Transport, address.Blocked));
    }

    [Theory]
    [InlineData("ext::sh -c \"curl s3cret\"", RemoteTransport.Helper)]
    [InlineData("EXT::sh", RemoteTransport.Helper)]
    [InlineData("::s3cret", RemoteTransport.Helper)]
    [InlineData("my-helper::https://s3cret@example.com/app", RemoteTransport.Helper)]
    [InlineData("codecommit://s3cret@app", RemoteTransport.Unknown)]
    [InlineData("--upload-pack=s3cret", RemoteTransport.Unknown)]
    [InlineData("https://example.com/\u001b[2Js3cret", RemoteTransport.Unknown)]
    [InlineData("", RemoteTransport.Unknown)]
    public void AnUnsafeAddressIsBlockedAndKeepsItsSecrets(string url, RemoteTransport transport)
    {
        var address = RemoteAddress.Parse(url);
        Assert.Equal(transport, address.Transport);
        Assert.NotNull(address.Blocked);
        Assert.DoesNotContain("s3cret", address.ToString());
    }

    [Fact]
    public void OnlyTheAddressAFetchAsksDecidesWhetherItCanBeFetched()
    {
        var good = RemoteAddress.Parse("https://example.com/app");
        var bad = RemoteAddress.Parse("ext::sh");
        Assert.Null(new GitRemote("origin", [good, bad], [bad]).Blocked);
        Assert.NotNull(new GitRemote("origin", [bad, good], [good]).Blocked);
        Assert.NotNull(new GitRemote("-x", [good], [good]).Blocked);
        Assert.NotNull(new GitRemote("origin", [], [good]).Blocked);
        Assert.NotNull(new GitRemote("origin", [good], [good]) { UsesHelper = true }.Blocked);
    }
}
