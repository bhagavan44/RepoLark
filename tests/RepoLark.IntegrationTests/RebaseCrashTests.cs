using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// The same for commits being put in another order, which Git does in many steps.
public sealed class RebaseCrashTests : CrashRecoveryTests
{
    private string Kept => Git("for-each-ref", "--format=%(objectname)", RecoveryRefs.Folder.TrimEnd('/'));
    private string[] Subjects => Git("log", "--reverse", "--format=%s").Split('\n');

    // One, Two and Three on top of what there is. Each has a file of its own, or all write the same one.
    private (string[] Commits, string Before) Prepare(bool same = false)
    {
        var commits = new[] { "One", "Two", "Three" }.Select(name =>
        {
            Commit($"{name} {Secret}", same ? "same.txt" : name + ".txt");
            return Id("HEAD");
        }).ToArray();
        return (commits, State());
    }

    private Task CrashEditAsync(string[] commits, params int[] order) =>
        CrashAsync(OperationKind.EditCommits, [commits[0], .. order.Select(i => commits[i])]);

    // All is as it was at the start. The branch has the kept commit again, so its recovery ref goes too.
    private async Task AbortsAsync(string before)
    {
        await Writer.AbortAsync(Root, Token);
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
        Assert.Equal(before, State());
    }

    [Fact]
    public async Task BeforeGitChangedAnythingAllIsAsItWas()
    {
        var (commits, before) = Prepare();
        Hold("pre-rebase");
        await CrashEditAsync(commits, 1, 0, 2);
        Assert.Null(await Reader.ConflictsAsync(Root, Token));
        Assert.Null(await Writer.StoppedAsync(Root, Token));
        Assert.Equal(commits[2], Kept);
        await Writer.RemoveKeptAsync(Root, Assert.Single(await Reader.KeptAsync(Root, Token)).Ref, Token);
        Assert.Equal(before, State());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BetweenTwoCommitsItIsShownAsUnfinishedAndCanBeFinishedOrAborted(bool finish)
    {
        var (commits, before) = Prepare();
        Hold("post-commit");
        await CrashEditAsync(commits, 1, 0, 2);
        var state = (await Reader.ConflictsAsync(Root, Token))!;
        Assert.Equal((GitOperation.Rebase, 0), (state.Operation, state.Unresolved));
        var stopped = (await Writer.StoppedAsync(Root, Token))!;
        Assert.Equal((commits[2], commits[2]), (stopped.Before, Kept));
        Assert.Equal(commits[2], Id("refs/heads/main"));
        if (!finish)
        {
            await AbortsAsync(before);
            return;
        }
        Assert.True(await Writer.FinishAsync(Root, Token));
        Assert.Equal([$"Two {Secret}", $"One {Secret}", $"Three {Secret}"], Subjects[^3..]);
        Assert.Equal((5, commits[2]), (Subjects.Length, Kept));
        Assert.Null((await Writer.CheckAsync(Root, stopped, Token)).Differs);
    }

    [Fact]
    public async Task AtAConflictItIsShownAndCanBeAborted()
    {
        var (commits, before) = Prepare(same: true);
        HoldAfter("rebase");
        await CrashEditAsync(commits, 0, 2, 1);
        var state = (await Reader.ConflictsAsync(Root, Token))!;
        Assert.Equal((GitOperation.Rebase, 1, "same.txt"), (state.Operation, state.Unresolved, Assert.Single(state.Files).Path));
        Assert.Equal((commits[2], commits[2]), ((await Writer.StoppedAsync(Root, Token))!.Before, Kept));
        await AbortsAsync(before);
    }
}
