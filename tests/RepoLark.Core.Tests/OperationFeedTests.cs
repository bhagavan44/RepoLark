namespace RepoLark.Core.Tests;

public class OperationFeedTests
{
    private sealed class Clock : TimeProvider
    {
        public long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }

    [Fact]
    public void ARunGoesFromItsTurnToOneOutcome()
    {
        var clock = new Clock();
        var feed = new OperationFeed(clock);
        var seen = new List<OperationEvent>();
        feed.Changed += seen.Add;
        var run = feed.Start(OperationKind.Push, "orchard", "/a/orchard", () => { });
        clock.Ticks += TimeSpan.TicksPerSecond * 5; // Waiting is not part of how long it took.
        run.Begin();
        clock.Ticks += TimeSpan.TicksPerSecond * 2;
        run.Report("Writing objects:  58% (7/12), 1 KiB");
        run.Report("Writing objects:  58% (7/12), 2 KiB");
        run.Report("remote: Checking https://user:t0ken@host (1/2)");
        run.Succeed();
        run.Fail(OperationCause.Other);
        run.Dispose();

        Assert.Equal([OperationState.Queued, OperationState.Running, OperationState.Running, OperationState.Succeeded],
            seen.Select(change => change.State));
        Assert.Equal(new(OperationStep.Writing, 7, 12), seen[2].Progress);
        Assert.Null(seen[3].Progress);
        Assert.Equal(TimeSpan.FromSeconds(2), seen[3].Elapsed);
    }

    [Theory]
    [InlineData("Receiving objects:  58% (7/12), 1.2 MiB | 3 MiB/s", OperationStep.Receiving, 7, 12)]
    [InlineData("remote: Counting objects: 100% (5/5), done.", OperationStep.Counting, 5, 5)]
    [InlineData("Resolving deltas: 100% (3/3), done.", OperationStep.Resolving, 3, 3)]
    [InlineData("Updating files:  10% (1/10)", OperationStep.Updating, 1, 10)]
    public void ProgressKeepsOnlyAKnownStepAndItsCounts(string line, OperationStep step, int done, int total) =>
        Assert.Equal(new(step, done, total), OperationProgress.Parse(line));

    [Theory]
    [InlineData("remote: password t0ken (1/2)")]
    [InlineData("remote: t0ken Receiving objects:  58% (7/12)")]
    [InlineData("Receiving objects:  58% (99999999999/99999999999)")]
    [InlineData("")]
    public void OtherLinesAreNotProgress(string line) => Assert.Null(OperationProgress.Parse(line));

    [Theory]
    [InlineData(OperationKind.Push, false, false, OperationState.Canceled)]
    [InlineData(OperationKind.Push, true, false, OperationState.Uncertain)]
    [InlineData(OperationKind.Commit, true, true, OperationState.Canceled)]
    [InlineData(OperationKind.Stage, true, false, OperationState.Uncertain)]
    [InlineData(OperationKind.Fetch, true, false, OperationState.Canceled)]
    public void OnlyAStoppedWriteThatBeganIsUncertain(OperationKind kind, bool began, bool unchanged, OperationState expected)
    {
        var run = new OperationFeed().Start(kind, "orchard", "/a", () => { });
        if (began) run.Begin();
        run.Stop(unchanged);
        Assert.Equal((expected, began), (run.Latest.State, run.Latest.Began));
    }

    [Fact]
    public void AWriteWithoutAnOutcomeIsUncertain()
    {
        var feed = new OperationFeed();
        var write = feed.Start(OperationKind.Commit, "orchard", "/a", () => { });
        write.Begin();
        write.Dispose();
        Assert.Equal(OperationState.Uncertain, write.Latest.State);
        var waiting = feed.Start(OperationKind.Commit, "orchard", "/a", () => { });
        waiting.Dispose();
        Assert.Equal(OperationState.Failed, waiting.Latest.State);
    }

    [Fact]
    public void CancelReachesOneRunOnce()
    {
        var feed = new OperationFeed();
        int first = 0, second = 0;
        var a = feed.Start(OperationKind.Push, "orchard", "/a", () => first++);
        var b = feed.Start(OperationKind.Push, "meadow", "/b", () => second++);
        feed.Cancel(a.Latest.Id);
        feed.Cancel(a.Latest.Id);
        Assert.Equal((1, 0), (first, second));
        Assert.True(a.Latest.Canceling);
        Assert.True(b.Latest.CanCancel);
        b.Succeed();
        feed.Cancel(b.Latest.Id);
        Assert.Equal(0, second);
        Assert.Equal((1, 2, 1), (a.Latest.Repository, b.Latest.Repository,
            feed.Start(OperationKind.Fetch, "orchard", "/a", () => { }).Latest.Repository));
    }

    public static TheoryData<Exception, OperationCause> Failures => new()
    {
        { new SyncException(SyncFailure.SignIn, "x"), OperationCause.SignIn },
        { new SyncException(SyncFailure.Offline, "x"), OperationCause.Offline },
        { new SyncException(SyncFailure.Refused, "x"), OperationCause.Refused },
        { new SyncException(SyncFailure.Other, "x"), OperationCause.Git },
        { new ConflictsException("x"), OperationCause.Conflicts },
        { new InterruptedException("x"), OperationCause.Unfinished },
        { new RepositoryRefusedException("x"), OperationCause.Changed },
        { new UnauthorizedAccessException(), OperationCause.Access },
        { new IOException(), OperationCause.Other }
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void AFailureKeepsWhyAndNotWhatWasSaid(Exception failure, OperationCause expected)
    {
        var run = new OperationFeed().Start(OperationKind.Push, "orchard", "/a", () => { });
        run.Fail(failure);
        Assert.Equal(expected, run.Latest.Cause);
    }
}
