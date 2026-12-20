using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class RepositoryTests
{
    [Theory]
    [InlineData("work/Repo Lark", "Repo Lark")]
    [InlineData("work/東京/", "東京")]
    public void NamePreservesFolderSpelling(string path, string expected)
    {
        Assert.Equal(expected, new Repository(path).Name);
    }
}
