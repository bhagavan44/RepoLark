using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class RemoteChangeTests
{
    [Theory]
    [InlineData("backup", null)]
    [InlineData("my_fork", null)]
    [InlineData("origin", "already exists")]
    [InlineData("Origin", "Some systems")]
    [InlineData("team", "beside the remote team/a")]
    [InlineData("team/b", "without a slash")]
    [InlineData("-x", "does not allow")]
    [InlineData("a b", "does not allow")]
    [InlineData("a\nb", "does not allow")]
    [InlineData("..", "does not allow")]
    [InlineData("a*", "does not allow")]
    [InlineData("", "does not allow")]
    public void NamesAreCheckedAgainstGitAndTheOtherRemotes(string name, string? reason)
    {
        var said = RemoteNames.Check(name, ["origin", "team/a"]);
        if (reason == null) Assert.Null(said);
        else Assert.Contains(reason, said);
    }

    [Theory]
    [InlineData("https://example.com/acme/orchard.git")]
    [InlineData("git@example.com:acme/orchard.git")]
    [InlineData("ssh://git@example.com:2222/acme/orchard.git")]
    [InlineData("git://example.com/orchard.git")]
    [InlineData("file:///srv/orchard.git")]
    [InlineData("/srv/orchard.git")]
    [InlineData("../orchard")]
    public void PlainAddressesAreTaken(string address) => Assert.Null(RemoteAddresses.Check(address));

    [Theory]
    [InlineData("https://me:s3cret@example.com/orchard.git")]
    [InlineData("https://s3cret@example.com/orchard.git")]
    [InlineData("http://s3cret:x-oauth-basic@example.com/orchard.git")]
    [InlineData("https://example.com/orchard.git?token=s3cret")]
    [InlineData("ssh://git:s3cret@example.com/orchard.git")]
    [InlineData("me:s3cret@example.com:orchard.git")]
    [InlineData("ext::sh -c s3cret")]
    [InlineData("s3cret://example.com/orchard.git")]
    [InlineData("--upload-pack=s3cret")]
    [InlineData("https://example.com/s3cret\norchard")]
    [InlineData("")]
    public void AnyOtherAddressIsRefusedWithoutRepeatingIt(string address)
    {
        var said = RemoteAddresses.Check(address);
        Assert.NotNull(said);
        if (!address.StartsWith("s3cret:", StringComparison.Ordinal)) Assert.DoesNotContain("s3cret", said);
    }

    private static readonly RemoteAddress One = RemoteAddress.Parse("https://example.com/one.git");
    private static readonly RemoteAddress Two = RemoteAddress.Parse("https://example.com/two.git");
    private static RemoteSetup Setup() => new("origin", "f", new("origin", [One], [One])) { Stored = [One] };

    [Fact]
    public void SetupsThatWouldLoseSomethingAreBlockedWithTheReason()
    {
        Assert.Null(Setup().Blocked);
        Assert.Null(Setup().AddressBlocked(push: false));
        Assert.Contains("mirror", (Setup() with { Mirror = true }).Blocked);
        Assert.Contains("fetch rules", (Setup() with { OwnRules = true }).Blocked);
        Assert.Contains("partial clone", (Setup() with { Supplies = true }).Blocked);
        Assert.Contains("fork keeps", (Setup() with { Shares = "fork" }).Blocked);
        Assert.Contains("own Git config", (Setup() with { IsOwn = false }).Blocked);
        Assert.Contains("remote.origin.prune", (Setup() with { Outside = ["remote.origin.prune"] }).AddressBlocked(push: false));
        Assert.Contains("2 fetch addresses", (Setup() with { Stored = [One, Two] }).AddressBlocked(push: false));
        // A push address of its own can be changed apart from the other, unless there are several.
        var apart = Setup() with { StoredPush = [Two] };
        Assert.Null(apart.AddressBlocked(push: false));
        Assert.Null(apart.AddressBlocked(push: true));
        Assert.Contains("2 push addresses", (apart with { StoredPush = [One, Two] }).AddressBlocked(push: true));
        Assert.Contains("helper", (Setup() with { Remote = new("origin", [One], [One]) { UsesHelper = true } }).AddressBlocked(push: false));
    }

    [Theory]
    [InlineData("0a\t\tbranch 'main' of https://example.com/one", true)]
    [InlineData("0a\tnot-for-merge\tbranch 'main' of https://example.com/two", false)]
    [InlineData("0a\t\thttps://example.com/one", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    public void FetchHeadSaysWhereAFetchCameFrom(string? line, bool here) => Assert.Equal(here, FetchHead.IsFrom(line, One));
}
