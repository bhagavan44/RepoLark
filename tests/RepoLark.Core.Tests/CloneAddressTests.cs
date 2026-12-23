using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class CloneAddressTests
{
    [Theory]
    [InlineData("https://user:example@host.invalid/team/repo.git")]
    [InlineData(" HTTPS://example@host.invalid/repo.git ")]
    [InlineData("https://example:@host.invalid/repo.git")]
    [InlineData("https://user%3Aexample%40host.invalid/repo")]
    [InlineData("https://host.invalid/repo?access_token=example")]
    [InlineData("https://host.invalid/repo#example")]
    [InlineData("https://host.invalid/repo?signature=example")]
    [InlineData("ssh://user:example@host.invalid/repo")]
    [InlineData("ssh://user%3aexample@host.invalid/repo")]
    [InlineData("ssh://user@example@host.invalid/repo")]
    [InlineData("user:example@host.invalid:team/repo")]
    [InlineData("git@host.invalid:team/repo?token=example")]
    [InlineData("helper::https://example@host.invalid/team/repo")]
    [InlineData("https:///example@host.invalid/repo")]
    [InlineData("https://host.invalid/\nrepo")]
    public void RejectsUnsafeAddresses(string address) => Assert.False(CloneAddress.IsAllowed(address));

    [Theory]
    [InlineData("https://host.invalid/team/repo.git")]
    [InlineData("http://localhost:8080/org/repo")]
    [InlineData("https://host.invalid/team%20name/repo@v2.git")]
    [InlineData("git@host.invalid:team/repo.git")]
    [InlineData("git@[::1]:team/repo.git")]
    [InlineData("ssh://git@host.invalid:2222/team/repo")]
    [InlineData("ssh://git@[::1]:2222/team/repo")]
    [InlineData("git+ssh://alice@host.invalid/team/repo")]
    [InlineData("ssh://host.invalid/team/repo")]
    [InlineData("file:///tmp/team/repo.git")]
    [InlineData("/tmp/team@work/repo.git")]
    [InlineData(@"C:\Projects\repo.git")]
    public void AllowsCleanAddresses(string address) => Assert.True(CloneAddress.IsAllowed(address));
}
