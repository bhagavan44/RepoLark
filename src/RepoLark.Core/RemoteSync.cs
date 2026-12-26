namespace RepoLark.Core;

public enum SyncFailure { SignIn, Refused, Offline, Other }

// A network command that failed, sorted by what the user can do about it.
public sealed class SyncException(SyncFailure kind, string detail) : GitException(Describe(kind), detail)
{
    public SyncFailure Kind { get; } = kind;

    private static string Describe(SyncFailure kind) => kind switch
    {
        SyncFailure.SignIn => "Sign-in is needed.",
        SyncFailure.Refused => "The remote refused the push.",
        SyncFailure.Offline => "The remote cannot be reached.",
        _ => "Git command failed."
    };
}

// PruneSkipped says the remote's settings would have let pruning delete something other than
// remote-tracking branches, so nothing was pruned.
public sealed record FetchResult(string Remote, bool PruneSkipped);

// What decides whether a repository can be fast-forwarded. Counts use the tracking branch, as last fetched.
public sealed record PullState(string? Branch, string? Head, string? Remote)
{
    public bool HasUpstream { get; init; }
    // The upstream is another local branch, so there is nothing to fetch.
    public bool LocalUpstream { get; init; }
    // The commit the upstream points to. Null when that branch is gone.
    public string? UpstreamHead { get; init; }
    // Uncommitted changes to tracked files. Untracked files do not count: Git refuses to overwrite them.
    public bool Dirty { get; init; }
    // A merge, rebase, cherry-pick or revert is waiting to be finished.
    public bool InProgress { get; init; }
    public int Ahead { get; init; }
    public int Behind { get; init; }
    // Both sides have commits, and none in common.
    public bool Unrelated { get; init; }
    // Null when there are not two commits to compare.
    public BranchRelation? Relation => Head == null || UpstreamHead == null ? null
        : BranchComparison.Classify(Ahead, Behind, !Unrelated);
}

// A merge of one branch of a remote into another, at the commits the user was shown.
public sealed record StageMerge(string Remote, string Source, string SourceTip, string Target, string TargetTip);

public interface IRemoteSync
{
    // Interactive lets a credential window appear. Background and bulk work leaves it off.
    Task<FetchResult> FetchAsync(Repository trustedRoot, bool prune, bool interactive, IProgress<string>? progress,
        CancellationToken token);
    // Fetches one remote by name. FetchAsync follows the current branch, which may follow another.
    Task FetchRemoteAsync(Repository trustedRoot, string remote, bool prune, bool interactive, IProgress<string>? progress,
        CancellationToken token);
    // Merges in a working tree of its own, so hooks run and the user's files stay as they are, then pushes without
    // force. Returns false, having changed nothing, when either branch moved since it was shown. When there are
    // conflicts, or a hook or the remote refuses, nothing is pushed.
    Task<bool> MergeStageAsync(Repository trustedRoot, StageMerge merge, bool interactive, IProgress<string>? progress,
        CancellationToken token);
    Task<PullState> ReadPullStateAsync(Repository trustedRoot, CancellationToken token);
    // Moves the branch forward to what the state saw, and returns how many commits arrived. Returns null,
    // having changed nothing, when the repository no longer matches the state. With uncommitted changes
    // allowed, Git still refuses a pull that would touch them. Once started it is not stopped.
    Task<int?> FastForwardAsync(Repository trustedRoot, PullState state, bool allowUncommitted, CancellationToken token);
    // Brings in the upstream commits of a branch that has diverged, by merging or by rebasing onto them.
    // Returns false when that stopped on conflicts, and null, having changed nothing, when the repository no
    // longer matches the state. Refused with uncommitted changes, and when the two share no commit.
    Task<bool?> IntegrateAsync(Repository trustedRoot, PullState state, bool rebase, CancellationToken token);
    // Pushes the reviewed commit of the current branch, and nothing when the branch or the destination is no longer as
    // reviewed. Never forces and never tries twice. When it was stopped after it began it throws PushLostException.
    Task<PushResult> PushAsync(Repository trustedRoot, PushRequest request, bool interactive, IProgress<string>? progress,
        CancellationToken token);
    // Asks every address the push went to where the branch is now, then fetches. Pushes nothing.
    Task<IReadOnlyList<PushedPlace>> CheckPushAsync(Repository trustedRoot, PushRequest request, bool interactive,
        IProgress<string>? progress, CancellationToken token);
    // Makes the branch follow where it was pushed.
    Task<PushResult> FollowAsync(Repository trustedRoot, PushRequest request, CancellationToken token);
    // Replaces the upstream branch with the current one, and only while the remote still has the commit the state
    // saw: a lease, never a plain force. The replaced commits are kept here under refs/repolark/replaced. Refused
    // on the remote's default branch, which the remote is asked about each time. Returns false, having changed
    // nothing, when the repository no longer matches the state or has nothing to replace.
    Task<bool> ReplaceAsync(Repository trustedRoot, PullState state, bool interactive, IProgress<string>? progress,
        CancellationToken token);
    // Asks the remote for its branches and changes nothing, so the user can see whether sign-in works.
    Task CheckSignInAsync(Repository trustedRoot, CancellationToken token);
    // The folder must not exist yet. A clone that fails or is stopped leaves nothing behind.
    Task CloneAsync(string url, string folder, bool interactive, IProgress<string>? progress, CancellationToken token);
}
