using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class TrustRuleTests
{
    [Theory]
    [InlineData("/code", "/code", true)]
    [InlineData("/code", "/code/a/b", true)]
    [InlineData("/code/", "/code/a", true)]
    [InlineData("/code", "/codex", false)]
    [InlineData("/code/a", "/code", false)]
    [InlineData(@"C:\code", @"C:\code\a", true)]
    [InlineData(@"C:\", @"C:\code", true)]
    [InlineData("/code", "/Code/a", false)]
    public void CoversTheFolderAndWhatIsInside(string folder, string path, bool covered) =>
        Assert.Equal(covered, TrustRule.Covers(folder, path, StringComparison.Ordinal));
}
