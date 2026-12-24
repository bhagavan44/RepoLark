namespace RepoLark.Core.Tests;

public class OperationRuleTests
{
    [Theory]
    [InlineData(GitOperation.None, false)]
    [InlineData(GitOperation.Merge, false)]
    public void ACommitCanFinishAResolvedMerge(GitOperation operation, bool unmerged) =>
        Assert.Null(OperationRules.BlocksCommit(operation, unmerged));

    [Theory]
    [InlineData(GitOperation.None, true)]
    [InlineData(GitOperation.Merge, true)]
    [InlineData(GitOperation.Rebase, false)]
    [InlineData(GitOperation.CherryPick, false)]
    [InlineData(GitOperation.Revert, false)]
    [InlineData(GitOperation.Other, false)]
    [InlineData(GitOperation.Unknown, false)]
    public void OtherStoppedWorkRefusesACommit(GitOperation operation, bool unmerged) =>
        Assert.NotNull(OperationRules.BlocksCommit(operation, unmerged));

    [Fact]
    public void NoCheckoutHappensWhileAnythingIsStopped()
    {
        Assert.Null(OperationRules.Blocked(GitOperation.None, unmerged: false));
        Assert.All(Enum.GetValues<GitOperation>().Where(operation => operation != GitOperation.None),
            operation => Assert.NotNull(OperationRules.Blocked(operation, unmerged: false)));
    }
}
