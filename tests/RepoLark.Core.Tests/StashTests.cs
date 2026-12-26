using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class StashTests
{
    private const string Head = "1234567890123456789012345678901234567890";

    private static StashScope Scope(params FileChange[] files) => new(new("main", "", files, Head));

    [Theory]
    [InlineData("On main: Try the wide sidebar", "main", "Try the wide sidebar")]
    [InlineData("On feat/a: b: c", "feat/a", "b: c")]
    [InlineData("WIP on main: 1234567 Base", "main", "WIP on main: 1234567 Base")]
    [InlineData("On (no branch): Detached", null, "Detached")]
    [InlineData("WIP on (no branch): 1234567 Base", null, "WIP on (no branch): 1234567 Base")]
    [InlineData("Stored by hand", null, "Stored by hand")]
    [InlineData("On call this week", null, "On call this week")]
    public void TheMessageSaysWhereAStashWasMade(string message, string? branch, string title)
    {
        var stash = new StashEntry(Head, 2, message);
        Assert.Equal(("stash@{2}", branch, title), (stash.Name, stash.Branch, stash.Title));
    }

    [Fact]
    public void AStashTakesTrackedChangesAndUntrackedOnesOnlyWhenAsked()
    {
        var scope = Scope(new("a", "MM"), new("sub", ".M") { IndexEntry = "160000 abc" }, new("new", "??"), new("nested/", "??"));
        Assert.Equal(["a"], scope.Tracked.Select(file => file.Path));
        Assert.Equal(["new"], scope.Untracked.Select(file => file.Path));
        Assert.Equal(["sub", "nested/"], scope.Left);
        Assert.Null(scope.Blocked(untracked: false));

        Assert.Contains("Include them", Scope(new FileChange("new", "??")).Blocked(false));
        Assert.Null(Scope(new FileChange("new", "??")).Blocked(true));
        Assert.Contains("submodules", Scope(new FileChange("nested/", "??")).Blocked(true));
        Assert.Equal("There is nothing to stash.", Scope().Blocked(true));
        Assert.Equal("Not now.", (scope with { Problem = "Not now." }).Blocked(true));
    }

    [Fact]
    public void UntrackedFilesThatStayDoNotMakeAReviewOutOfDate()
    {
        var scope = Scope(new("a", ".M"), new("new", "??"));
        var other = Scope(new("a", ".M"), new("newer", "??"));
        Assert.True(scope.Same(other, untracked: false));
        Assert.False(scope.Same(other, untracked: true));
        Assert.False(scope.Same(Scope(new FileChange("a", "M.")), untracked: false));
    }

    [Fact]
    public void WhatIsInTheWayOfAStashIsNamed()
    {
        var preview = new StashPreview(new(Head, 0, "On main: Mine"), new("main", "", [], Head));
        Assert.Null(preview.Blocked);
        Assert.StartsWith("You have uncommitted changes in a, b, which the stash", (preview with { Edited = ["a", "b"] }).Blocked);
        Assert.Contains("over c, which is already here. Move it first.", (preview with { InTheWay = ["c"] }).Blocked);
        Assert.False((preview with { Staged = 1, StagedProblem = "of this" }).RestoresStaged);
        Assert.False(preview.Same(preview with { Conflicts = null }));
        Assert.True(preview.Same(preview with { Files = [], Conflicts = [] }));
    }
}
