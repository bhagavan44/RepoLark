namespace RepoLark.Core;

// A local branch and how far it is from the branch it follows and from the base.
public sealed record LocalBranch(string Name, string Tip)
{
    // Null when it follows nothing. Ahead and behind are null when that branch is gone.
    public string? Upstream { get; init; }
    public int? Ahead { get; init; }
    public int? Behind { get; init; }
    // Commits on this branch and not the base, and the other way round. Null without a base.
    public int? BaseAhead { get; init; }
    public int? BaseBehind { get; init; }
    // The working tree that has it checked out, if any.
    public string? Worktree { get; init; }
}

// Base is the full name of the remote's default branch, such as refs/remotes/origin/main, and BaseName is
// its name alone. Both are null when the remote does not say which branch that is.
public sealed record BranchReport(string? Base, string? BaseName, IReadOnlyList<LocalBranch> Branches)
{
    public static BranchReport Empty { get; } = new(null, null, []);

    // The branches whose every commit is already on the base, which can be deleted without losing any. A branch
    // that is checked out somewhere and the local copy of the base are left alone.
    public IReadOnlyList<LocalBranch> Merged(string? current) => Base == null ? [] : Branches
        .Where(b => b.BaseAhead == 0 && b.Name != BaseName && b.Name != current && b.Worktree == null).ToArray();
}

// What a deleted branch needs to come back: its commit and its settings.
public sealed record DeletedBranch(string Name, string Tip, IReadOnlyList<KeyValuePair<string, string>> Config);

// Where HEAD was before a switch: a branch, or a commit when it was detached.
public sealed record BranchSwitch(string To, string From, bool Detached)
{
    // False when the branch left behind had no commit yet, so there is nothing to go back to.
    public bool CanUndo { get; init; } = true;
    // What a hook said when it failed after the switch was made. Null when none did.
    public string? Problem { get; init; }
}

// A branch made to move changes onto. Tip is the commit it started at, or null when there was none yet.
public sealed record NewBranch(BranchSwitch Switched, string? Tip);
