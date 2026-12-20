namespace RepoLark.IntegrationTests;

public class FixtureTests
{
    [Fact]
    public void IndependentRepositoriesStartCleanWithIdenticalHistory()
    {
        using var first = new RepositoryFixture();
        using var second = new RepositoryFixture();
        first.Initialize();
        second.Initialize();

        Assert.Equal("main", first.Run("branch", "--show-current"));
        Assert.Empty(first.Run("status", "--porcelain"));
        Assert.Equal(first.Run("rev-parse", "HEAD"), second.Run("rev-parse", "HEAD"));
    }
}
