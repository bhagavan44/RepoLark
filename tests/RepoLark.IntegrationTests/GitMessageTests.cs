using System.Text;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitMessageTests
{
    [Theory]
    [InlineData("unable to access 'https://user:t0ken@host/repo/': 403", "unable to access 'https://host/repo/': 403")]
    [InlineData("clone ssh://git@host:22/repo and https://a@b@host/x", "clone ssh://host:22/repo and https://host/x")]
    [InlineData("GET https://host/repo?access_token=t0ken&x=1 failed", "GET https://host/repo failed")]
    [InlineData("'https://host/repo?sig=t0ken': error", "'https://host/repo': error")]
    [InlineData("> Authorization: Bearer t0ken\n> Accept: */*", "> Authorization: [removed]\n> Accept: */*")]
    [InlineData("proxy-authorization:Basic t0ken", "proxy-authorization: [removed]")]
    [InlineData("\u001b[31mfatal:\u001b[0m\u0007 bad\0 value\r\n\tat line 1\n", "fatal: bad value\n    at line 1")]
    [InlineData("https://user:t0\u001b[1mken@host/repo", "https://host/repo")]
    [InlineData("counting: 1\rcounting: 2\n", "counting: 1\ncounting: 2")]
    public void CredentialsAndControlCharactersAreRemoved(string raw, string expected) =>
        Assert.Equal(expected, GitMessage.Sanitize(raw));

    [Fact]
    public async Task OnlyTheEndIsKeptAndItStartsAtAWholeLine()
    {
        // The last 8 KiB start just after "https://", which leaves a password that no rule would recognize.
        const string start = "user:t0ken@host/repo\n", end = "fatal: stop";
        var padding = new string('x', 8 * 1024 - start.Length - end.Length);
        var raw = new string('a', 5000) + "\nhttps://" + start + padding + end;

        var message = await GitMessage.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(raw)));
        Assert.Equal(padding + end, message);
        // A single line longer than the limit leaves nothing that is safe to show.
        Assert.Equal("", await GitMessage.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(new string('a', 20000)))));
    }

    [Fact]
    public async Task ABrokenConfigReportsWhatGitSaid()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        File.AppendAllText(Path.Combine(repo.Root, ".git", "config"), "[broken\n");
        var git = new GitReader(Assert.IsType<string>(GitReader.Discover()));
        var error = await Assert.ThrowsAsync<GitException>(() =>
            git.ReadAsync(new(repo.Root), TestContext.Current.CancellationToken));
        Assert.Contains("bad config line", error.Detail);
        Assert.Contains(".git/config", error.Detail);
    }
}
