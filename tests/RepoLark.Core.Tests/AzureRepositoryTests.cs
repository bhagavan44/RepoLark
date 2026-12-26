using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class AzureRepositoryTests
{
    [Theory]
    [InlineData("https://dev.azure.com/contoso/Fruit%20Trees/_git/orchard", "contoso/Fruit Trees/orchard")]
    [InlineData("https://contoso:s3cret@dev.azure.com/contoso/Fruit%20Trees/_git/My%20orchard", "contoso/Fruit Trees/My orchard")]
    [InlineData("git@ssh.dev.azure.com:v3/contoso/Fruit%20Trees/orchard", "contoso/Fruit Trees/orchard")]
    [InlineData("ssh://git@ssh.dev.azure.com:22/v3/contoso/Fruit%20Trees/orchard", "contoso/Fruit Trees/orchard")]
    [InlineData("contoso@vs-ssh.visualstudio.com:v3/contoso/Obstb%C3%A4ume/orchard", "contoso/Obstbäume/orchard")]
    [InlineData("https://contoso.visualstudio.com/Fruit%20Trees/_git/orchard", "contoso/Fruit Trees/orchard")]
    [InlineData("https://contoso.visualstudio.com/DefaultCollection/Fruit/_git/orchard", "contoso/Fruit/orchard")]
    // The project has the name of the repository.
    [InlineData("https://dev.azure.com/contoso/_git/orchard", "contoso/orchard/orchard")]
    [InlineData("https://contoso.visualstudio.com/_git/orchard", "contoso/orchard/orchard")]
    [InlineData("https://dev.azure.com/contoso/Fruit/_git/_optimized/orchard", "contoso/Fruit/orchard")]
    [InlineData("https://dev.azure.com/contoso/Fruit/orchard", null)]
    [InlineData("https://dev.azure.com/contoso/Fruit/_git/orchard/more", null)]
    [InlineData("https://dev.azure.com/con%20toso/Fruit/_git/orchard", null)]
    [InlineData("https://dev.azure.com/contoso/Fruit/_git/orch%3Fard", null)]
    [InlineData("https://dev.azure.com/contoso/Fr%E2%80%AEuit/_git/orchard", null)]
    [InlineData("https://dev.azure.com/contoso/%2e%2e/_git/orchard", null)]
    [InlineData("https://dev.azure.com:8443/contoso/Fruit/_git/orchard", null)]
    [InlineData("https://dev.azure.com.evil.example/contoso/Fruit/_git/orchard", null)]
    [InlineData("https://a.vssps.visualstudio.com/Fruit/_git/orchard", null)]
    [InlineData("git@ssh.dev.azure.com:v2/contoso/Fruit/orchard", null)]
    // A server of one's own is not supported.
    [InlineData("https://tfs.example.com/tfs/Main/Fruit/_git/orchard", null)]
    public void ARemoteNamesOrganizationProjectAndRepository(string address, string? path)
    {
        var found = HostedRepository.Match(RemoteAddress.Parse(address), [new("tfs.example.com", HostType.AzureDevOps)]);
        Assert.Equal(path, found?.Path);
        if (found != null) Assert.Equal((HostType.AzureDevOps, "dev.azure.com", "dev.azure.com/contoso"), (found.Type, found.Host, found.AccountHost));
    }

    [Theory]
    [InlineData("contoso", "dev.azure.com/contoso")]
    [InlineData(" Contoso ", "dev.azure.com/contoso")]
    [InlineData("dev.azure.com/Contoso/", "dev.azure.com/contoso")]
    [InlineData("https://dev.azure.com/contoso/Fruit%20Trees/_git/orchard", "dev.azure.com/contoso")]
    [InlineData("https://contoso.visualstudio.com", "dev.azure.com/contoso")]
    [InlineData("git@ssh.dev.azure.com:v3/contoso/Fruit/orchard", "dev.azure.com/contoso")]
    [InlineData("", null)]
    [InlineData("dev.azure.com", null)]
    [InlineData("two words", null)]
    [InlineData("https://evil.example/contoso", null)]
    [InlineData("https://dev.azure.com:444/contoso", null)]
    [InlineData("-contoso", null)]
    public void AnOrganizationIsFoundInWhatIsTyped(string typed, string? account)
    {
        Assert.Equal(account, HostedRepository.AzureAccount(typed));
        if (account != null) Assert.True(HostedRepository.IsAzureAccount(account));
    }

    [Fact]
    public void LinksAreMadeForTheReviewedOrganization()
    {
        var repository = HostedRepository.Azure("Contoso", "Fruit Trees", "50% 1")!;
        Assert.Equal("https://dev.azure.com/Contoso/Fruit%20Trees/_git/50%25%201/pullrequest/12", repository.PageOf(12)!.AbsoluteUri);
        Assert.Equal(repository.PageOf(12), repository.ChecksOf(12));
        Assert.Equal("https://dev.azure.com/Contoso/Fruit%20Trees/_build/results?buildId=9", repository.BuildPage(9)!.AbsoluteUri);
        Assert.True(repository.IsSame(HostedRepository.Azure("contoso", "fruit trees", "50% 1")));
        Assert.False(repository.IsSame(HostedRepository.Azure("fabrikam", "Fruit Trees", "50% 1")));
        foreach (var bad in new[] { "contoso", "dev.azure.com", "dev.azure.com/", "dev.azure.com/a/b", "dev.azure.com/Contoso", "evil.example/contoso", "dev.azure.com/a?b" })
            Assert.False(HostedRepository.IsAzureAccount(bad));
    }
}
