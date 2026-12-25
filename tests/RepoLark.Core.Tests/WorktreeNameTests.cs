using RepoLark.Core;

namespace RepoLark.Core.Tests;

public sealed class WorktreeNameTests
{
    [Theory]
    [InlineData("orchard", "feature/login", "orchard-feature-login")]
    [InlineData("orchard.git", "main", "orchard-main")]
    [InlineData("my orchard", "it's \"big\" $(x)", "my-orchard-it-s-big-(x)")]
    [InlineData("-orchard", "#12//ä.", "orchard-12-ä")]
    [InlineData("orchard", "", "orchard")]
    [InlineData("orchard", null, "orchard")]
    [InlineData("...", "...", "worktree")]
    public void AProposedFolderHasANameThatEverySystemTakes(string repository, string? branch, string expected) =>
        Assert.Equal(expected, WorktreeNames.Propose(repository, branch));

    [Fact]
    public void ALongBranchIsCut() => Assert.Equal(100, WorktreeNames.Propose("orchard", new string('a', 300)).Length);
}
