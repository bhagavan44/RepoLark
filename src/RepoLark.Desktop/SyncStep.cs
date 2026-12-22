using RepoLark.Core;

namespace RepoLark.Desktop;

internal enum SyncKind { None, Pull, Push, Publish }

// What the one sync button says and does. Why is set when it cannot be pressed.
internal sealed record SyncStep(string Label, SyncKind Kind, string? Why = null)
{
    public bool Enabled => Kind != SyncKind.None;

    private static string Commits(int count) => count == 1 ? "1 commit" : $"{count:N0} commits";

    // Whether a commit made now can be pushed straight after, and what that does or why it cannot.
    public static (bool Allowed, string Tip) AfterCommit(RepositoryStatus status, bool detached) => status switch
    {
        _ when detached => (false, "No branch is checked out."),
        { Upstream: null } => (true, "Commit, then publish the branch"),
        { Ahead: null } or { Behind: null } => (false, "The branch this one follows no longer exists."),
        { Behind: > 0 } => (false, "The remote has commits you do not have. Pull them first."),
        { Ahead: > 0 } => (true, $"Commit, then push it with {Commits(status.Ahead.Value)} not pushed yet"),
        _ => (true, "Commit, then push")
    };

    public static SyncStep For(RepositoryStatus status, bool detached) => status switch
    {
        _ when detached => new("No branch", SyncKind.None, "No branch is checked out."),
        { Head: null } => new("Publish branch", SyncKind.None, "Make a commit first."),
        { Upstream: null } => new("Publish branch", SyncKind.Publish),
        { Ahead: null } or { Behind: null } => new("Upstream gone", SyncKind.None, "The branch this one follows no longer exists."),
        { Ahead: > 0, Behind: > 0 } => new($"Pull {status.Behind:N0}, then push {status.Ahead:N0}", SyncKind.None,
            "Both sides have new commits. Merging or rebasing is not available yet."),
        { Behind: > 0 } => new($"Pull {Commits(status.Behind.Value)}", SyncKind.Pull),
        { Ahead: > 0 } => new($"Push {Commits(status.Ahead.Value)}", SyncKind.Push),
        _ => new("Up to date", SyncKind.None, "Nothing to pull or push.")
    };
}
