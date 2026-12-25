namespace RepoLark.Core;

// What becomes of a commit in the new order.
public enum EditAction
{
    // A commit of its own.
    Pick,
    // Goes into the commit before it.
    Squash
}

// One line of the plan, the oldest first. Message is what the commit is to say, and only a pick has one. Null keeps
// the message that the commit has now.
public sealed record EditStep(string Commit, EditAction Action, string? Message = null);

// A commit of the range as it is. Identity tells its author and the date of authorship apart from others.
public sealed record EditableCommit(Commit Commit, string Message, string Tree, string Identity)
{
    public string Id => Commit.Id;
    public bool Signed { get; init; }
    // Whether a remote branch had it at the last fetch. Null when Git could not tell.
    public bool? Pushed { get; init; } = false;
}

// Another branch or a tag at a commit of the range. It stays there.
public sealed record EditRef(string Name, bool IsTag, string Commit);

// The commits from the chosen one to the latest, the oldest first. Branch is the full ref name, or null when HEAD is
// detached. Base is the commit they stand on, and null when the first one is the first of the repository.
public sealed record EditRange(string? Branch, Commit? Base, string BaseTree, IReadOnlyList<EditableCommit> Commits)
{
    // The most commits in one go.
    public const int Limit = 100;

    public string Head => Commits[^1].Id;
    public IReadOnlyList<EditRef> Refs { get; init; } = [];
    // Whether Git is set to sign what it commits.
    public bool Signs { get; init; }
}

// A commit that the plan gives, made of these, the oldest first.
public sealed record PlannedCommit(IReadOnlyList<EditableCommit> Sources, string Message)
{
    // The same commit as now, with the same ID.
    public bool Unchanged { get; init; }
    // Its message has to be written, as Git would not come to it by itself.
    public bool NewMessage => Sources.Count > 1 || Message != Sources[0].Message;
}

// What applying the plan would do, worked out without touching a file. Conflict is the first commit that would
// conflict, and nobody knows what comes after it. Known is false when Git cannot tell.
public sealed record EditForecast(bool Known)
{
    public Commit? Conflict { get; init; }
    public IReadOnlyList<string> Files { get; init; } = [];
    // Why Git could not carry this out, or null.
    public string? Blocked { get; init; }
    // The files after the last commit would not be what they are now, although nothing conflicts.
    public bool FilesDiffer { get; init; }
}

// Carry out the plan for the reviewed range. ShareConfirmed is set once the user was told that a remote has commits
// that change, and went on.
public sealed record EditRequest(EditRange Reviewed, IReadOnlyList<EditStep> Steps, bool ShareConfirmed);

// First is the oldest commit that is new.
public sealed record EditUndo(string? Branch, string Before, string After, string First);

// Conflicts and Stopped leave the repository part way.
public enum EditEnd { Done, Conflicts, Stopped }

// Kept holds the commit the branch was at.
public sealed record EditResult(EditEnd End, RecoveryRef Kept)
{
    // How many commits there are now where there were others before.
    public int Count { get; init; }
    // What does not match the plan, as when a hook changed it. Null when everything does.
    public string? Differs { get; init; }
    public EditUndo? Undo { get; init; }
    // What Git said when it failed after everything was done.
    public string? Detail { get; init; }
}

// An edit that Git stopped part way, read from what Git keeps about it, so that it is known after a restart as well.
public sealed record StoppedEdit(string? Branch, string Before, string Onto, RecoveryRef Kept, IReadOnlyList<ExpectedCommit> Expected);

// What a commit has to be in the end.
public sealed record ExpectedCommit(string Source, string Message);

public static class EditRules
{
    public const string Unchanged = "Nothing would change yet. Move a commit, combine two or edit a message.";

    // Why the plan cannot be carried out, or null when it can.
    public static string? Blocked(EditRange range, IReadOnlyList<EditStep> steps)
    {
        var known = range.Commits.Select(commit => commit.Id).ToHashSet(StringComparer.Ordinal);
        if (steps.Any(step => !known.Contains(step.Commit))) return "The plan has a commit that is not one of these.";
        if (steps.Select(step => step.Commit).Distinct(StringComparer.Ordinal).Count() != steps.Count) return "The plan has a commit twice.";
        if (steps.Count != known.Count) return "The plan leaves out a commit.";
        if (steps.Any(step => !Enum.IsDefined(step.Action))) return "The plan has a step that RepoLark does not know.";
        if (steps[0].Action == EditAction.Squash) return "The first commit has nothing before it to be combined with.";
        if (steps.Any(step => step.Action == EditAction.Squash && step.Message != null)) return "Only the commit that others go into has a message.";
        if (steps.Any(step => step.Message != null && string.IsNullOrWhiteSpace(step.Message))) return "Every commit needs a message.";
        if (steps.Any(step => step.Message?.Contains('\0') == true)) return "A message has a character that Git does not take.";
        var plan = Plan(range, steps);
        if (plan.Any(commit => commit.NewMessage && string.IsNullOrWhiteSpace(commit.Message))) return "Every commit needs a message.";
        return plan.All(commit => commit.Unchanged) ? Unchanged : null;
    }

    // The commits that a valid plan gives, the oldest first.
    public static IReadOnlyList<PlannedCommit> Plan(EditRange range, IReadOnlyList<EditStep> steps)
    {
        var known = range.Commits.ToDictionary(commit => commit.Id, StringComparer.Ordinal);
        var plan = new List<(List<EditableCommit> Sources, string Message)>();
        foreach (var step in steps)
        {
            var commit = known[step.Commit];
            if (step.Action == EditAction.Squash) plan[^1].Sources.Add(commit);
            else plan.Add(([commit], step.Message == null || Clean(step.Message) == Clean(commit.Message) ? commit.Message : Clean(step.Message)));
        }
        // Everything up to the first difference stays the same commit.
        var same = true;
        return plan.Select((commit, i) =>
        {
            same = same && commit.Sources.Count == 1 && commit.Sources[0].Id == range.Commits[i].Id && commit.Message == commit.Sources[0].Message;
            return new PlannedCommit(commit.Sources, commit.Message) { Unchanged = same };
        }).ToArray();
    }

    // The commits that are made again or go into another.
    public static IReadOnlyList<EditableCommit> Changed(IReadOnlyList<PlannedCommit> plan) =>
        plan.Where(commit => !commit.Unchanged).SelectMany(commit => commit.Sources).ToArray();

    // What two messages become when their commits are combined.
    public static string Join(IEnumerable<string> messages) => string.Join("\n\n", messages.Select(Clean).Where(message => message.Length > 0));

    // As Git keeps it: no blank lines around it, and one kind of line ending.
    public static string Clean(string message)
    {
        var lines = message.ReplaceLineEndings("\n").Split('\n').Select(line => line.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return string.Join('\n', lines);
    }
}

// The user's commit-msg hook did not take a message. Detail is what it said.
public sealed class MessageRefusedException(string detail) : GitException("The commit-msg hook refused a message. Nothing was changed.", detail);

// Nobody can say whether the commits were replaced as planned. Kept still holds the commit the branch was at.
public sealed class EditUnknownException(RecoveryRef kept, string detail)
    : GitException("Whether the commits were edited is not known.", detail)
{
    public RecoveryRef Kept { get; } = kept;
}

// Putting the latest commits of the current branch in another order, combining them and editing their messages. No
// commit is ever left out. Nothing here touches a remote or another branch.
public interface ICommitEditor
{
    // Takes the full ID of the oldest commit to edit. Throws RefusedException with the reason when it and those after
    // it cannot be edited now.
    Task<EditRange> ReadRangeAsync(Repository trustedRoot, string first, CancellationToken token);
    // Tries a valid plan on the side. Changes neither the index nor any file.
    Task<EditForecast> ForecastAsync(Repository trustedRoot, EditRange range, IReadOnlyList<EditStep> steps, CancellationToken token);
    // Keeps the commit the branch is at under a recovery ref, then carries out the plan, with hooks and signing as Git
    // is set up. Once Git has started it is not stopped. Conflicts are left in place. Throws RefusedException, and
    // changes nothing, when the repository is not as reviewed, and RecoveryException when the commit cannot be kept.
    // Throws EditUnknownException when nobody can say what happened. After any other failure everything is as it was.
    Task<EditResult> EditAsync(Repository trustedRoot, EditRequest request, CancellationToken token);
    // The edit that is stopped part way now, or null when there is none that was started here.
    Task<StoppedEdit?> StoppedAsync(Repository trustedRoot, CancellationToken token);
    // Compares what there is with what a stopped edit was to give, after it was finished.
    Task<EditResult> CheckAsync(Repository trustedRoot, StoppedEdit edit, CancellationToken token);
    // Moves the branch back. Throws RefusedException, and changes nothing, when that would not restore what was there.
    Task UndoEditAsync(Repository trustedRoot, EditUndo undo, CancellationToken token);
}
