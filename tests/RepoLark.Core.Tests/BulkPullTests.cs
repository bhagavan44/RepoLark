using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class BulkPullTests
{
    private static readonly PullState Ready = new("refs/heads/main", "a", "origin")
        { HasUpstream = true, UpstreamHead = "b", Behind = 2 };

    [Fact]
    public void SaysWhyARepositoryIsLeftAlone()
    {
        Assert.Null(BulkPull.Check(Ready));
        Assert.Null(BulkPull.Check(Ready with { Behind = 0, Ahead = 3 }));
        Assert.Equal(PullSkip.Detached, BulkPull.Check(Ready with { Branch = null }));
        Assert.Equal(PullSkip.InProgress, BulkPull.Check(Ready with { InProgress = true, Dirty = true }));
        Assert.Equal(PullSkip.NoUpstream, BulkPull.Check(Ready with { HasUpstream = false }));
        Assert.Equal(PullSkip.LocalUpstream, BulkPull.Check(Ready with { LocalUpstream = true }));
        Assert.Equal(PullSkip.NoRemote, BulkPull.Check(Ready with { Remote = null }));
        Assert.Equal(PullSkip.Uncommitted, BulkPull.Check(Ready with { Dirty = true }));
        Assert.Equal(PullSkip.UpstreamGone, BulkPull.Check(Ready with { UpstreamHead = null }));
        Assert.Equal(PullSkip.Diverged, BulkPull.Check(Ready with { Ahead = 1 }));
    }

    [Fact]
    public async Task StoppingLeavesTheRestUntouched()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var sync = new Sync { AfterPull = stop.Cancel };
        var repositories = new[] { "one", "two", "three" }.Select(name => new Repository(name)).ToArray();
        var outcomes = await BulkPull.RunAsync(sync, repositories, false, null, null, stop.Token);
        Assert.Equal([2, null, null], outcomes.Select(o => o.Pulled));
        Assert.All(outcomes.Skip(1), o => Assert.True(o.Skipped == null && o.Failed == null));
        Assert.Equal(1, sync.Fetches);
    }

    [Fact]
    public async Task OneFailureDoesNotStopTheOthers()
    {
        var sync = new Sync { Broken = "one" };
        var outcomes = await BulkPull.RunAsync(sync, [new("one"), new("two")], false, null, null, TestContext.Current.CancellationToken);
        Assert.Equal(SyncFailure.Offline, outcomes[0].Failed!.Kind);
        Assert.Equal(2, outcomes[1].Pulled);
    }

    private sealed class Sync : IRemoteSync
    {
        public int Fetches { get; private set; }
        public Action? AfterPull { get; init; }
        public string? Broken { get; init; }

        public Task<FetchResult> FetchAsync(Repository r, bool prune, bool interactive, IProgress<string>? p, CancellationToken t)
        {
            if (r.Name == Broken) throw new SyncException(SyncFailure.Offline, "offline");
            Fetches++;
            return Task.FromResult(new FetchResult("origin", false));
        }

        public Task<PullState> ReadPullStateAsync(Repository r, CancellationToken t) => Task.FromResult(Ready);
        public Task FetchRemoteAsync(Repository r, string remote, bool prune, bool i, IProgress<string>? p, CancellationToken t) =>
            throw new NotSupportedException();
        public Task<bool> MergeStageAsync(Repository r, StageMerge merge, bool i, IProgress<string>? p, CancellationToken t) =>
            throw new NotSupportedException();

        public Task<int?> FastForwardAsync(Repository r, PullState state, bool allow, CancellationToken t)
        {
            AfterPull?.Invoke();
            return Task.FromResult<int?>(state.Behind);
        }

        public Task<bool?> IntegrateAsync(Repository trustedRoot, PullState state, bool rebase, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<bool> ReplaceAsync(Repository r, PullState s, bool i, IProgress<string>? p, CancellationToken t) =>
            throw new NotSupportedException();
        public Task<PushResult> PushAsync(Repository r, PushRequest q, bool i, IProgress<string>? p, CancellationToken t) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<PushedPlace>> CheckPushAsync(Repository r, PushRequest q, bool i, IProgress<string>? p, CancellationToken t) =>
            throw new NotSupportedException();
        public Task<PushResult> FollowAsync(Repository r, PushRequest q, CancellationToken t) => throw new NotSupportedException();
        public Task CheckSignInAsync(Repository r, CancellationToken t) => throw new NotSupportedException();
        public Task CloneAsync(string u, string f, bool i, IProgress<string>? p, CancellationToken t) => throw new NotSupportedException();
    }
}
