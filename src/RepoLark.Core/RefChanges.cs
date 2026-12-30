namespace RepoLark.Core;

// A new name for a local branch the user saw at Tip.
public sealed record BranchRename(string Name, string To, string Tip);

// What was renamed. Problem is what Git said went wrong once the branch had its new name, such as settings that it
// could not move. Null when nothing did.
public sealed record RenamedBranch(string From, string Name, string Tip)
{
    public string? Problem { get; init; }
}

// A tag to make at exactly the start commit. With a message it is annotated, and signed when the user's Git settings
// ask for that. Without one it is only a name for the commit.
public sealed record TagRequest(string Name, BranchStart Start)
{
    public string? Message { get; init; }
}

// A tag as the user was shown it. Object is what the tag's ref holds: a tag object when it is annotated, and
// otherwise the target itself. Target is what is left once every tag on the way is followed.
public sealed record TagDetails(string Name, string Object, string Target)
{
    // commit, or in rare cases tree or blob.
    public string TargetType { get; init; } = "commit";
    // Null when the target is not a commit.
    public Commit? Commit { get; init; }
    public bool Annotated => Object != Target;
    public bool Signed { get; init; }
    public string? Tagger { get; init; }
    public DateTimeOffset? When { get; init; }
    // The first line of the message.
    public string? Subject { get; init; }
}

public static class TagNames
{
    // Why a tag cannot have this name, or null when it can. Git has the last word when the tag is made.
    public static string? Check(string name, IEnumerable<string> tags)
    {
        // Git reads a name that starts with "-" as an option. Its other rules are those of branches.
        if (!WorkflowRules.IsBranchName(name) || BranchPattern.IsPattern(name))
            return $"Git does not allow a tag named {name}.";
        foreach (var tag in tags)
        {
            if (tag == name) return $"A tag named {name} already exists.";
            // Git keeps tags like files, so one cannot be a folder for another.
            if (name.StartsWith(tag + "/", StringComparison.Ordinal) || tag.StartsWith(name + "/", StringComparison.Ordinal))
                return $"Git cannot keep {name} beside the tag {tag}. Choose another name.";
        }
        return null;
    }
}

// Git keeps branches and tags in files, and on some computers a file system does not tell Fix from fix.
public static class RefCase
{
    // The name, among others, that such a computer would mix up with this one. Null when there is none.
    public static string? Clash(string name, IEnumerable<string> others)
    {
        const StringComparison any = StringComparison.OrdinalIgnoreCase, exact = StringComparison.Ordinal;
        foreach (var other in others)
        {
            if (other.Equals(name, any) || other.StartsWith(name + "/", any) || name.StartsWith(other + "/", any)) return other;
            // Folders they share have to be written the same.
            for (var at = name.IndexOf('/'); at >= 0; at = name.IndexOf('/', at + 1))
                if (other.StartsWith(name[..(at + 1)], any) && !other.StartsWith(name[..(at + 1)], exact)) return other;
        }
        return null;
    }
}

public interface ITagReader
{
    // Null when there is no such tag any more.
    Task<TagDetails?> TagAsync(Repository trustedRoot, string name, CancellationToken token);
}

// Changes to local branches and tags the user reviewed. None of them touches a remote or uses force. Each throws
// RefusedException, and changes nothing, when the repository is no longer as it was shown.
public interface IRefEditor
{
    // Moves the branch's settings along, so it keeps following what it followed. Every working tree that has it
    // checked out stays on it.
    Task<RenamedBranch> RenameBranchAsync(Repository trustedRoot, BranchRename request, CancellationToken token);
    Task UndoRenameBranchAsync(Repository trustedRoot, RenamedBranch renamed, CancellationToken token);
    // Deletes a branch whose every commit is on the base, a remote branch by its full name. Not the local copy of the
    // base itself, nor a branch that any working tree has checked out or will come back to.
    Task<DeletedBranch> DeleteBranchAsync(Repository trustedRoot, string baseRef, LocalBranch branch, CancellationToken token);
    // Only after explicit review of commits outside the default branch and a missing upstream.
    Task<DeletedBranch> DeleteMissingAsync(Repository trustedRoot, string baseRef, string baseTip, LocalBranch branch,
        CancellationToken token);
    // Returns the object the new tag holds, for taking it away again.
    Task<string> CreateTagAsync(Repository trustedRoot, TagRequest request, CancellationToken token);
    // Deletes the tag only while it still holds that object.
    Task DeleteTagAsync(Repository trustedRoot, string name, string holds, CancellationToken token);
    Task RestoreTagAsync(Repository trustedRoot, string name, string holds, CancellationToken token);
}
