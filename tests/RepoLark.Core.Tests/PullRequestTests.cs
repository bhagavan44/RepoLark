using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class PullRequestTests
{
    [Theory]
    [InlineData("https://github.com/acme/orchard.git", "github.com", "acme/orchard")]
    [InlineData("https://me:s3cret@github.com/acme/orchard", "github.com", "acme/orchard")]
    [InlineData("git@github.com:acme/orchard.git", "github.com", "acme/orchard")]
    [InlineData("ssh://git@ssh.github.com:443/acme/orchard.git", "github.com", "acme/orchard")]
    [InlineData("git@git.example.com:acme/orchard.git", "git.example.com", "acme/orchard")]
    // Nobody said what runs there, or it is something else.
    [InlineData("https://github.example.org/acme/orchard.git", null, null)]
    [InlineData("https://github.com.evil.example/acme/orchard.git", null, null)]
    [InlineData("https://gitlab.com/acme/orchard.git", null, null)]
    [InlineData("https://git.example.com:8443/acme/orchard.git", null, null)]
    [InlineData("https://github.com/acme", null, null)]
    [InlineData("https://github.com/acme/orchard/more", null, null)]
    [InlineData("https://github.com/acme/orch%3Fard", null, null)]
    [InlineData("https://github.com/acme/%2e%2e", null, null)]
    [InlineData("/srv/github.com/acme/orchard", null, null)]
    [InlineData("ext::ssh github.com/acme/orchard", null, null)]
    public void OnlyRepositoriesOnReviewedHostsMatch(string address, string? host, string? path)
    {
        HostSetting[] own = [new("git.example.com", HostType.GitHub), new("github.com", HostType.GitLab)];
        var found = HostedRepository.Match(RemoteAddress.Parse(address), own);
        Assert.Equal((host, path), (found?.Host, found?.Path));
    }

    [Theory]
    [InlineData("Fix the\r\nsidebar\t now", "Fix the sidebar now")]
    [InlineData("\u001b[31mred\u0007", "[31mred")]
    [InlineData("abc\u202Egnp.exe\u2066 x\u200F", "abcgnp.exe x")]
    [InlineData("a\u2028b\uFEFF\u200Bc", "a bc")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    [InlineData("family 👨‍👩‍👧", "family 👨‍👩‍👧")]
    public void TextFromAHostIsOnePlainLine(string? sent, string shown) => Assert.Equal(shown, HostText.Line(sent));

    [Fact]
    public void LongTextFromAHostIsCutBetweenCharacters()
    {
        Assert.Equal("aaa…", HostText.Line("aaa😀bbb", 4));
        Assert.Equal(257, HostText.Line(new string('x', 100_000)).Length);
        Assert.DoesNotContain("\uD83D", HostText.Line("\uD83D alone"), StringComparison.Ordinal);
    }

    [Fact]
    public void ATokenAndWhatIsWrittenAreNeverPrinted()
    {
        var token = HostToken.Parse(" github_pat_secret \n")!;
        Assert.Equal("github_pat_secret", token.Reveal());
        Assert.DoesNotContain("secret", $"{token} {new { token }}");
        Assert.Equal("Bad …!", token.RemoveFrom("Bad github_pat_secret!"));
        foreach (var bad in new[] { null, "", "  ", "a b", "a\r\nX-Evil: 1", "é", new string('x', 2000) }) Assert.Null(HostToken.Parse(bad));

        var repository = new HostedRepository(HostType.GitHub, "github.com", "acme/orchard");
        var printed = new PullRequestDraft(repository, "feature", "abc", repository, "main", "Hidden title", "Hidden text", false).ToString();
        Assert.Contains("acme/orchard:feature", printed);
        Assert.DoesNotContain("Hidden", printed);
    }

    [Fact]
    public void LinksAreMadeForTheReviewedHost()
    {
        var repository = new HostedRepository(HostType.GitHub, "github.com", "acme/orchard");
        Assert.Equal("https://github.com/acme/orchard/pull/12", repository.PageOf(12)!.AbsoluteUri);
        Assert.Equal("https://github.com/acme/orchard/pull/12/checks", repository.ChecksOf(12)!.AbsoluteUri);
    }

    [Fact]
    public void AFailureCountsMostAndWhatIsNotKnownIsNotHidden()
    {
        Assert.Equal(CheckState.Failed, PullRequestState.Combine(CheckState.Unknown, CheckState.Failed));
        Assert.Equal(CheckState.Unknown, PullRequestState.Combine(CheckState.Passed, CheckState.Unknown));
        Assert.Equal(CheckState.Running, PullRequestState.Combine(CheckState.Running, CheckState.Passed));
        Assert.Equal(CheckState.Passed, PullRequestState.Combine(CheckState.Passed, CheckState.None));
        Assert.Equal(CheckState.None, PullRequestState.Combine(CheckState.None, CheckState.None));
    }

    [Fact]
    public void EveryProblemHasWordsOfItsOwn()
    {
        var words = Enum.GetValues<HostProblem>().Select(problem => new HostException(HostType.GitHub, problem).Message).ToArray();
        Assert.Equal(words.Length, words.Distinct().Count());
        Assert.All(words, text => Assert.Contains("GitHub", text));
    }
}
