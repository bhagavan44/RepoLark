namespace RepoLark.Core.Tests;

public class RepositoryPageTests
{
    private static string? Page(string url, IReadOnlyList<HostSetting>? own = null) =>
        WebRemote.FromUrl(url) is { } remote && HostLinks.TypeOf(remote, own) is { } type
            ? HostLinks.Home(remote, type)?.AbsoluteUri : null;

    [Theory]
    [InlineData("https://user:secret-token@github.com/owner/app.git?token=x#readme", "https://github.com/owner/app")]
    [InlineData("http://user@github.com:8080/owner/app", "https://github.com/owner/app")]
    [InlineData("git@github.com:owner/app.git", "https://github.com/owner/app")]
    [InlineData("git@github.com:owner/app.git?token=x#y", "https://github.com/owner/app")]
    [InlineData("ssh://git@ssh.github.com:443/owner/app.git", "https://github.com/owner/app")]
    [InlineData("https://oauth2:abc@gitlab.com/group/sub/app.git", "https://gitlab.com/group/sub/app")]
    [InlineData("ssh://git@altssh.gitlab.com:443/group/app.git", "https://gitlab.com/group/app")]
    [InlineData("git@bitbucket.org:team/app.git", "https://bitbucket.org/team/app")]
    [InlineData("https://org@dev.azure.com/org/project/_git/app", "https://dev.azure.com/org/project/_git/app")]
    [InlineData("git@ssh.dev.azure.com:v3/org/My%20Project/app", "https://dev.azure.com/org/My%2520Project/_git/app")]
    [InlineData("https://github.com/owner/a b;$(x)", "https://github.com/owner/a%20b%3B%24%28x%29")]
    public void MapsARecognizedRemoteToAnHttpsPageWithoutItsSecrets(string url, string page) => Assert.Equal(page, Page(url));

    [Theory]
    [InlineData("https://git.example.com/owner/app")]        // Unknown host.
    [InlineData("git@bitbucket.example.com:team/app")]       // Not bitbucket.org.
    [InlineData("file:///srv/git/app.git")]
    [InlineData("ftp://github.com/owner/app")]
    [InlineData("javascript://github.com/%0Aalert(1)")]
    [InlineData("ext::sh -c calc")]
    [InlineData("/srv/git/app")]
    [InlineData("github.com:secret@other/owner/app")]        // A password where the path belongs.
    [InlineData("https://github.com/only-owner")]
    public void GivesNoPageForAnythingElse(string url) => Assert.Null(Page(url));

    [Fact]
    public void TheUsersHostTypeDecides()
    {
        Assert.Equal("https://git.example.com:8443/group/app",
            Page("https://git.example.com:8443/group/app.git", [new("git.example.com", HostType.GitLab)]));
        Assert.Null(Page("https://github.com/owner/app", [new("github.com", HostType.Other)]));
    }
}
