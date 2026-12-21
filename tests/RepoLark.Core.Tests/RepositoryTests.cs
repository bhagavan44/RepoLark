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

    [Theory]
    [InlineData("MM", "Modified", "Modified")]
    [InlineData("AM", "Added", "Modified")]
    [InlineData("RD", "Renamed", "Deleted")]
    [InlineData("M.", "Modified", "Modified")]
    [InlineData(".D", "Deleted", "Deleted")]
    public void EachSideOfAnEditedFileKeepsItsOwnAction(string code, string staged, string unstaged)
    {
        var change = new FileChange("a.txt", code);
        if (change.Staged) Assert.Equal(staged, change.StagedAction);
        if (change.Unstaged) Assert.Equal(unstaged, change.UnstagedAction);
    }

    [Fact]
    public void UntrackedAndConflictsHaveNoSideSpecificAction()
    {
        Assert.True(new FileChange("new.txt", "??").Untracked);
        Assert.Equal("New", new FileChange("new.txt", "??").UnstagedAction);
        Assert.Equal("Unmerged", new FileChange("a.txt", "UU").UnstagedAction);
        Assert.False(new FileChange("a.txt", "M.").Untracked);
    }
}
