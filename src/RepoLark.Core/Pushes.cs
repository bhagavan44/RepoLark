namespace RepoLark.Core;

// One push, exactly as the user reviewed it. Commit is sent by its ID, so a commit made since stays here.
public sealed record PushRequest(string Branch, string Commit, string Remote, string Target)
{
    // The addresses the user was shown. A push never goes anywhere else.
    public IReadOnlyList<RemoteAddress> Addresses { get; init; } = [];
    // The commit the destination was last seen at. Null when it was not seen.
    public string? Known { get; init; }
    // Makes the branch follow the destination once the push worked.
    public bool Follow { get; init; }
    public string Destination => $"{Remote}/{Target}";
}

// What a push of the current branch would send and where, as of the last fetch.
public sealed record PushPlan(string Branch, string Commit, IReadOnlyList<GitRemote> Remotes, GitRemote Remote, string Target,
    BranchComparison Comparison)
{
    // The commit the destination was last seen at, and the full name of the ref that remembers it. A remote can be
    // set up without one, and then nothing is known about it here.
    public string? Known { get; init; }
    public string? Tracking { get; init; }
    // Whether the branch follows anything, and whether that is this destination.
    public bool Follows { get; init; }
    public bool FollowsTarget { get; init; }
    public string Destination => $"{Remote.Name}/{Target}";

    // Git updates the addresses one after the other, so one can have the commits when another has not.
    public bool SeveralAddresses => Remote.PushUrls.Count > 1;

    // Why this cannot be pushed, or null when it can.
    public string? Blocked => Remote.PushBlocked is { } reason ? $"RepoLark does not push to this remote. {reason}"
        : Known == null ? null
        : Comparison.Relation switch
        {
            // Another of the addresses can still be without them.
            BranchRelation.Equal => SeveralAddresses ? null : $"{Destination} already has every commit of {Branch}.",
            BranchRelation.Ahead => null,
            BranchRelation.Behind => $"{Destination} has commits that {Branch} does not have, and there is nothing to push.",
            _ => $"{Destination} has commits that {Branch} does not have. A push would have to replace them, so there is none."
        };

    public PushRequest Request(bool follow) => new(Branch, Commit, Remote.Name, Target)
    {
        Addresses = Remote.PushUrls, Known = Known, Follow = follow && !FollowsTarget
    };
}

// Follows says whether the branch follows the destination now, when that was asked for. If not, Problem says why.
// Either way the commits were pushed.
public sealed record PushResult(bool Follows, string? Problem = null);

// One address of a remote after a push nobody saw the end of. Tip is where its branch is now, or null when it has none.
// Arrived is null when that is a commit this copy does not have, so nobody can say.
public sealed record PushedPlace(string Address, string? Tip, bool? Arrived);

// The push was stopped, or the connection lost, after it began. It may have taken effect. Detail is empty when the
// user stopped it.
public sealed class PushLostException(string detail) : GitException("It is not known whether the push arrived.", detail);

// Some of the addresses of the remote took the push and others did not.
public sealed class PushPartlyException(IReadOnlyList<string> updated, IReadOnlyList<string> others, string detail)
    : GitException($"{string.Join(", ", updated)} was updated, but {string.Join(", ", others)} was not.", detail);

public interface IPushPlanner
{
    // Without a remote or a target, those the branch follows, or else the usual remote and the same name. Contacts
    // nothing. Refused without a branch, a commit or a remote.
    Task<PushPlan> PlanPushAsync(Repository trustedRoot, string? remote, string? target, CancellationToken token);
}
