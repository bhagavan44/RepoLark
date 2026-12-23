namespace RepoLark.Core.Tests;

public class GitVersionTests
{
    [Theory]
    [InlineData("2.40.0", true)]
    [InlineData("2.56.1.windows.2", true)]
    [InlineData("3.0", true)]
    [InlineData("2.39.5 (Apple Git-154)", false)]
    [InlineData("1.9.1", false)]
    [InlineData("", false)]
    [InlineData("unknown", false)]
    public void MissingCommitsNeedGit240(string version, bool checks) =>
        Assert.Equal(checks, GitVersions.ChecksMissingCommits(version));

    [Theory]
    [InlineData("2.25.0", true)]
    [InlineData("2.56.1.windows.2", true)]
    [InlineData("2.24.9", false)]
    [InlineData("unknown", false)]
    public void RepoLarkNeedsGit225(string version, bool supported) =>
        Assert.Equal(supported, GitVersions.IsSupported(version));
}
