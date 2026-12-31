namespace RepoLark.IntegrationTests;

public class TestConfigTests
{
    [Fact]
    public void GitReadsWhatIsWritten()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        (string Name, string Value)[] settings =
            [("user.name", "A \"quoted\" # name; \\ 日本"), ("credential.helper", ""), ("log.showRoot", "false"),
                ("branch.Feature/v1.0.mergeOptions", "--no-ff")];
        TestConfig.Add(repo.Root, settings);

        foreach (var (name, value) in settings) Assert.Equal(value, repo.Run("config", "--local", name));
        // Git refuses to change a name that has two values.
        repo.Run("config", "core.ignoreCase", "true");
        TestConfig.Add(repo.Root, ("core.ignoreCase", "false"));
        repo.Run("config", "core.ignoreCase", "true");
        Assert.Equal("true", repo.Run("config", "--get-all", "core.ignoreCase"));
        Assert.Empty(repo.Run("status", "--porcelain"));
    }
}
