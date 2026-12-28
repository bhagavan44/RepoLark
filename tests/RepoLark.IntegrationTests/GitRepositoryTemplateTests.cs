namespace RepoLark.IntegrationTests;

public sealed class GitRepositoryTemplateTests
{
    [Fact]
    public void EachCopyHasItsOwnIndexRefsAndWorkingTree()
    {
        var template = new GitRepositoryTemplate();
        using var first = new RepositoryFixture();
        template.Initialize(first.Root, first.Initialize);
        var head = first.Run("rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(first.Root, "hello world.txt"), "changed\n");
        first.Run("commit", "-am", "Changed");

        using var second = new RepositoryFixture();
        template.Initialize(second.Root, () => Assert.Fail("Rebuilt an existing template"));
        Assert.Equal(head, second.Run("rev-parse", "HEAD"));
        Assert.Equal("", second.Run("status", "--porcelain"));
        Assert.Equal("first\n", File.ReadAllText(Path.Combine(second.Root, "hello world.txt")));
        Assert.True(Directory.Exists(Path.Combine(second.Root, ".git", "refs", "tags")));

        using var other = new RepositoryFixture();
        template.Initialize(other.Root, () => other.Run("init", "--initial-branch=other", "--template="), "other");
        Assert.Equal("other", other.Run("symbolic-ref", "--short", "HEAD"));
    }
}
