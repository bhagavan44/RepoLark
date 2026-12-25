namespace RepoLark.Core;

// Where a new branch starts: the commit the user was shown, and the full name of the ref it was read from,
// such as refs/remotes/origin/main. Without a ref it was picked by itself, as from the history.
public sealed record BranchStart(string Commit, string? Ref = null)
{
    private const string Remotes = "refs/remotes/";

    // Only a remote branch can be followed.
    public bool CanFollow => Ref?.StartsWith(Remotes, StringComparison.Ordinal) == true;

    // How it is named on screen: origin/main, a tag, a local branch, or the short ID.
    public string Name => Ref?.Split('/', 3) is ["refs", _, var name] ? name : Commit[..Math.Min(8, Commit.Length)];

    // The name a local copy of a remote branch usually has. Null for anything else.
    public string? LocalName => CanFollow && Name.Split('/', 2) is [_, var branch] ? branch : null;
}

// A branch to make at exactly the start commit.
public sealed record BranchRequest(string Name, BranchStart Start)
{
    // Checks it out. Uncommitted changes come along, or Git refuses.
    public bool Switch { get; init; }
    // Sets the start, a remote branch, as what it pulls from and pushes to.
    public bool Follow { get; init; }
}

// Switched is null when the branch was only made. Commit is where it started.
public sealed record CreatedBranch(string Name, string Commit, BranchSwitch? Switched)
{
    // Whether it follows the start. When that was asked for and is false, Problem says why.
    public bool Follows { get; init; }
    // What Git or a hook said went wrong once the branch was there. Null when nothing did.
    public string? Problem { get; init; }
}

public static class BranchNames
{
    // Why a branch cannot have this name, or null when it can. Git has the last word when the branch is made.
    public static string? Check(string name, IEnumerable<string> branches)
    {
        // Git reads a name that starts with "-" as an option.
        if (!WorkflowRules.IsBranchName(name) || BranchPattern.IsPattern(name))
            return $"Git does not allow a branch named {name}.";
        foreach (var branch in branches)
        {
            if (branch == name) return $"A branch named {name} already exists.";
            // Git keeps branches like files, so one cannot be a folder for another.
            if (name.StartsWith(branch + "/", StringComparison.Ordinal) || branch.StartsWith(name + "/", StringComparison.Ordinal))
                return $"Git cannot keep {name} beside the branch {branch}. Choose another name.";
        }
        return null;
    }
}
