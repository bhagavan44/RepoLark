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

    [Theory]
    [InlineData("README.md", null, "README.md", "")]
    [InlineData("src/東京/a\\b.cs", null, "a\\b.cs", "src/東京/")]
    [InlineData("build/cache/", null, "cache/", "build/")]
    [InlineData("docs/guide.md", "intro.md", "guide.md", "docs/ (from intro.md)")]
    public void WorkingFileKeepsNameAndLocation(string path, string? original, string name, string context)
    {
        var change = new FileChange(path, original is null ? "??" : "R.", original);
        Assert.Equal(name, change.FileName);
        Assert.Equal(context, change.PathContext);
    }
}
