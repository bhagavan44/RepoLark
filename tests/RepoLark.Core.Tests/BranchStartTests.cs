using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class BranchStartTests
{
    [Fact]
    public void AStartIsNamedAfterWhatItWasReadFrom()
    {
        var id = new string('a', 40);
        var remote = new BranchStart(id, "refs/remotes/origin/feature/login");
        Assert.Equal(("origin/feature/login", "feature/login", true), (remote.Name, remote.LocalName, remote.CanFollow));
        var tag = new BranchStart(id, "refs/tags/v1.0");
        Assert.Equal(("v1.0", null, false), (tag.Name, tag.LocalName, tag.CanFollow));
        var local = new BranchStart(id, "refs/heads/feature/login");
        Assert.Equal(("feature/login", null, false), (local.Name, local.LocalName, local.CanFollow));
        var commit = new BranchStart(id);
        Assert.Equal(("aaaaaaaa", null, false), (commit.Name, commit.LocalName, commit.CanFollow));
    }

    [Theory]
    [InlineData("feature/new", null)]
    [InlineData("open-2", null)]
    [InlineData("open", "A branch named open already exists.")]
    [InlineData("open/more", "Git cannot keep open/more beside the branch open. Choose another name.")]
    [InlineData("feature", "Git cannot keep feature beside the branch feature/old. Choose another name.")]
    [InlineData("-f", "Git does not allow a branch named -f.")]
    [InlineData("two words", "Git does not allow a branch named two words.")]
    [InlineData("release/*", "Git does not allow a branch named release/*.")]
    [InlineData("a..b", "Git does not allow a branch named a..b.")]
    [InlineData("HEAD", "Git does not allow a branch named HEAD.")]
    public void SaysWhyANameCannotBeUsed(string name, string? reason) =>
        Assert.Equal(reason, BranchNames.Check(name, ["main", "open", "feature/old"]));
}
