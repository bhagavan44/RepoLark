using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class BranchComparisonTests
{
    [Theory]
    [InlineData(0, 0, true, BranchRelation.Equal)]
    [InlineData(2, 0, true, BranchRelation.Ahead)]
    [InlineData(0, 3, true, BranchRelation.Behind)]
    [InlineData(2, 3, true, BranchRelation.Diverged)]
    [InlineData(2, 3, false, BranchRelation.Unrelated)]
    public void NamesHowTwoBranchesStand(int ahead, int behind, bool related, BranchRelation expected)
    {
        Assert.Equal(expected, new BranchComparison("a", "b")
            { Ahead = ahead, Behind = behind, Base = related ? new("c", [], "", "", "") : null }.Relation);
        var state = new PullState("refs/heads/main", "a", "origin")
            { HasUpstream = true, UpstreamHead = "b", Ahead = ahead, Behind = behind, Unrelated = !related };
        Assert.Equal(expected, state.Relation);
        Assert.Null((state with { UpstreamHead = null }).Relation);
        // Neither is ever fast-forwarded, one at a time or in bulk.
        Assert.Equal(expected is BranchRelation.Diverged or BranchRelation.Unrelated ? PullSkip.Diverged : null, BulkPull.Check(state));
    }

    [Fact]
    public void FindsTheLocalChangesInTheWay()
    {
        FileChange[] incoming = [new("src/a.cs", "M."), new("new/b.cs", "A."), new("notes", "A."), new("old.cs", "D.")];
        FileChange[] local =
        [
            new("src/a.cs", ".M"), new("src/a.css", ".M"), new("moved.cs", "R.", "old.cs"), new("new", "??"),
            new("notes/today.txt", "??"), new("a.cs", "A."), new("SRC/a.cs", "??")
        ];
        Assert.Equal(["src/a.cs", "moved.cs", "new", "notes/today.txt"],
            BranchComparison.Overlap(incoming, local).Select(file => file.Path));
        Assert.Empty(BranchComparison.Overlap(incoming, []));
        Assert.Empty(BranchComparison.Overlap([], local));
    }
}
