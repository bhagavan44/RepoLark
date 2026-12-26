namespace RepoLark.Core.Tests;

public sealed class SubmoduleRuleTests
{
    [Theory]
    [InlineData("libs/seeds", true)]
    [InlineData("a/-b", true)]
    [InlineData("a/.github", true)]
    [InlineData("", false)]
    [InlineData("-lib", false)]
    [InlineData("--upload-pack=x", false)]
    [InlineData("/etc", false)]
    [InlineData("../out", false)]
    [InlineData("a/../../out", false)]
    [InlineData("a//b", false)]
    [InlineData("a\\..\\b", false)]
    [InlineData("C:/out", false)]
    [InlineData(".git/hooks", false)]
    [InlineData("a/.GIT/b", false)]
    [InlineData("a/.git. /b", false)]
    [InlineData("a/.git::$INDEX_ALLOCATION/b", false)]
    [InlineData("a/.g\u200cit", false)]
    [InlineData("GIT~1", false)]
    [InlineData("a\nb", false)]
    public void APathStaysInsideTheWorkingTree(string path, bool fine) => Assert.Equal(fine, SubmoduleRules.PathProblem(path) == null);

    [Theory]
    [InlineData("libs/seeds", true)]
    [InlineData("vendor.one", true)]
    [InlineData("", false)]
    [InlineData("..", false)]
    [InlineData("a/../../hooks", false)]
    [InlineData("a/.. /b", false)]
    [InlineData("a\\..\\..\\hooks", false)]
    [InlineData("/a", false)]
    [InlineData("C:x", false)]
    public void ANameStaysWhereGitKeepsSubmodules(string name, bool fine) => Assert.Equal(fine, SubmoduleRules.NameProblem(name) == null);

    // As "git submodule init" resolves them.
    [Theory]
    [InlineData("../seeds.git", "https://example.invalid/farm/orchard.git", "https://example.invalid/farm/seeds.git")]
    [InlineData("./seeds", "https://example.invalid/farm/orchard/", "https://example.invalid/farm/orchard/seeds")]
    [InlineData("../../other/seeds/", "https://example.invalid/farm/orchard.git", "https://example.invalid/other/seeds")]
    [InlineData("../seeds", "git@example.invalid:farm/orchard.git", "git@example.invalid:farm/seeds")]
    [InlineData("../../seeds", "git@example.invalid:farm/orchard.git", "git@example.invalid:seeds")]
    [InlineData("../seeds", "/srv/orchard", "/srv/seeds")]
    [InlineData("ssh://example.invalid/seeds", "/srv/orchard", "ssh://example.invalid/seeds")]
    [InlineData("../../../elsewhere.invalid/x", "https://example.invalid/farm/orchard.git", null)]
    [InlineData("../../../../:elsewhere.invalid/x", "https://example.invalid/farm/orchard.git", null)]
    [InlineData("../../../x", "git@example.invalid:farm/orchard.git", null)]
    public void ARelativeAddressCountsFromTheRepositoryAroundIt(string address, string from, string? resolved) =>
        Assert.Equal(resolved, SubmoduleRules.Resolve(address, from));

    [Theory]
    [InlineData("https://example.invalid/seeds.git", null)]
    [InlineData("git@example.invalid:farm/seeds.git", null)]
    [InlineData("ssh://git@example.invalid/seeds.git", null)]
    [InlineData("ext::sh -c touch% /tmp/x", "helper program")]
    [InlineData("--upload-pack=touch x", "hyphen")]
    [InlineData("ssh://-oProxyCommand=x/y", "cannot be used")]
    [InlineData("git@-oProxyCommand=x:y", "cannot be used")]
    [InlineData("https://example.invalid/%0ahost=elsewhere", "cannot be used")]
    [InlineData("https://user:secret@example.invalid/seeds.git", "password")]
    [InlineData("https://example.invalid/seeds?token=secret", "password")]
    [InlineData("gopher://example.invalid/x", "does not support")]
    [InlineData("/srv/seeds", "protocol.file.allow")]
    [InlineData("file:///srv/seeds", "protocol.file.allow")]
    public void OnlyWhatTheCloneFormTakesIsContacted(string address, string? reason)
    {
        var problem = SubmoduleRules.AddressProblem(address, allowLocal: false);
        if (reason == null) Assert.Null(problem);
        else Assert.Contains(reason, problem);
        Assert.DoesNotContain("secret", problem ?? "");
        Assert.Null(SubmoduleRules.AddressProblem("/srv/seeds", allowLocal: true));
    }
}
