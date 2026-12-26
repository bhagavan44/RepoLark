namespace RepoLark.Core.Tests;

public class RefNameTests
{
    [Theory]
    [InlineData("v2", null)]
    [InlineData("v1", "A tag named v1 already exists.")]
    [InlineData("v1/a", "Git cannot keep v1/a beside the tag v1. Choose another name.")]
    [InlineData("release", "Git cannot keep release beside the tag release/1. Choose another name.")]
    [InlineData("-v", "Git does not allow a tag named -v.")]
    [InlineData("v*", "Git does not allow a tag named v*.")]
    public void ATagNeedsAFreeNameThatGitAllows(string name, string? problem) =>
        Assert.Equal(problem, TagNames.Check(name, ["v1", "release/1"]));

    [Theory]
    [InlineData("other", null)]
    [InlineData("FIX/two", "fix/one")]
    [InlineData("fix/two", null)]
    [InlineData("Fix", "fix/one")]
    [InlineData("MAIN", "main")]
    [InlineData("Main/x", "main")]
    [InlineData("fix/A/x", "fix/a/y")]
    [InlineData("fixes/x", null)]
    public void FindsANameThatDiffersOnlyInLetterCase(string name, string? clash) =>
        Assert.Equal(clash, RefCase.Clash(name, ["main", "fix/one", "fix/a/y"]));
}
