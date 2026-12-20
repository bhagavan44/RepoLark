using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class CommitGraphTests
{
    [Fact]
    public void OctopusBranchesJoinAndReleaseTheirLanes()
    {
        var graph = new CommitGraph();
        GraphRow Add(string id, params string[] parents) => graph.Append(new(id, parents, "", "", ""));
        var merge = Add("merge", "a", "b", "c");
        Assert.Equal(-1, merge.Incoming);
        Assert.Equal([0, 1, 2], merge.Targets);
        var side = Add("b", "base");
        Assert.Equal(1, side.Incoming);
        Assert.Equal([0, 2], side.Continuing);
        Assert.Equal([1], side.Targets);
        Assert.Equal([1], Add("c", "base").Targets);
        Assert.Equal([1], Add("a", "base").Targets);
        var root = Add("base");
        Assert.Equal(1, root.Incoming);
        Assert.Empty(root.Targets);
        Assert.Empty(root.Continuing);
        Assert.Equal(0, Add("other").Lane);
    }
}
