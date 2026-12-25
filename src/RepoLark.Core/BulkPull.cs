namespace RepoLark.Core;

public enum PullSkip
{
    Detached, InProgress, NoUpstream, LocalUpstream, NoRemote, UpstreamGone, Uncommitted, Diverged, SignIn,
    // Something else changed the repository between the check and the pull.
    Changed
}

// What happened to one repository. Exactly one of the three is set; a repository never reached has none.
public sealed record PullOutcome(Repository Repository)
{
    public int? Pulled { get; init; }
    public PullSkip? Skipped { get; init; }
    public SyncException? Failed { get; init; }
    // The remote that was fetched on the way, whatever happened after that.
    public string? Fetched { get; init; }
}

// Fast-forwards several repositories, one at a time. It never merges, rebases or stashes.
public static class BulkPull
{
    // Why this repository is left alone, or null when it can be pulled. Zero behind is not a reason.
    public static PullSkip? Check(PullState state) =>
        state.Branch == null ? PullSkip.Detached
        : state.InProgress ? PullSkip.InProgress
        : !state.HasUpstream ? PullSkip.NoUpstream
        : state.LocalUpstream ? PullSkip.LocalUpstream
        : state.Remote == null ? PullSkip.NoRemote
        : state.Dirty ? PullSkip.Uncommitted
        : state.UpstreamHead == null ? PullSkip.UpstreamGone
        : state.Relation is BranchRelation.Diverged or BranchRelation.Unrelated ? PullSkip.Diverged
        : null;

    // Stopping ends the current fetch and starts nothing more. A fast-forward already under way finishes.
    public static async Task<IReadOnlyList<PullOutcome>> RunAsync(IRemoteSync sync, IReadOnlyList<Repository> repositories,
        bool prune, IProgress<PullOutcome>? done, IProgress<string>? fetching, CancellationToken token)
    {
        var outcomes = repositories.Select(repository => new PullOutcome(repository)).ToArray();
        for (var i = 0; i < outcomes.Length && !token.IsCancellationRequested; i++)
        {
            try
            {
                var pulled = await PullAsync(sync, outcomes[i], prune, fetching,
                    remote => outcomes[i] = outcomes[i] with { Fetched = remote }, token);
                outcomes[i] = pulled with { Fetched = outcomes[i].Fetched };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (SyncException ex)
            {
                outcomes[i] = ex.Kind == SyncFailure.SignIn
                    ? outcomes[i] with { Skipped = PullSkip.SignIn }
                    : outcomes[i] with { Failed = ex };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                outcomes[i] = outcomes[i] with { Failed = new(SyncFailure.Other, (ex as GitException)?.Detail ?? ex.Message) };
            }
            done?.Report(outcomes[i]);
        }
        return outcomes;
    }

    private static async Task<PullOutcome> PullAsync(IRemoteSync sync, PullOutcome outcome, bool prune,
        IProgress<string>? fetching, Action<string> fetched, CancellationToken token)
    {
        var state = await sync.ReadPullStateAsync(outcome.Repository, token);
        // Without a branch that follows a remote there is nothing to fetch for. Other repositories are fetched
        // even when they will be skipped, so their counts are current.
        if (Check(state) is { } before and not (PullSkip.Uncommitted or PullSkip.UpstreamGone or PullSkip.Diverged))
            return outcome with { Skipped = before };
        fetched((await sync.FetchAsync(outcome.Repository, prune, interactive: false, fetching, token)).Remote);
        state = await sync.ReadPullStateAsync(outcome.Repository, token);
        if (Check(state) is { } reason) return outcome with { Skipped = reason };
        if (state.Behind == 0) return outcome with { Pulled = 0 };
        token.ThrowIfCancellationRequested();
        return await sync.FastForwardAsync(outcome.Repository, state, allowUncommitted: false, token) is { } count
            ? outcome with { Pulled = count }
            : outcome with { Skipped = PullSkip.Changed };
    }
}
