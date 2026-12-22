using System.Text.RegularExpressions;

namespace RepoLark.Core;

// Whether commit titles start with a type, such as "fix: ".
public enum CommitTitles { Any, Conventional }

public static partial class CommitMessage
{
    // A longer title gets cut off in logs.
    public const int TitleLength = 72;

    public static IReadOnlyList<string> Types { get; } = ["feat", "fix", "refactor", "chore", "docs", "test"];

    // A summary that already names a type, perhaps with a scope or "!", is left as it was typed.
    public static string Title(string? type, string? summary)
    {
        var text = summary?.Trim() ?? "";
        // Git's own title for a revert stays as Git writes it.
        return type == null || text.Length == 0 || Typed().IsMatch(text) || text.StartsWith("Revert \"", StringComparison.Ordinal)
            ? text : $"{type}: {text}";
    }

    // Characters left for the summary, counting the type that will be put before it.
    public static int Left(string? type, string? summary)
    {
        var title = Title(type, summary);
        return TitleLength - (title.Length == 0 && type != null ? type.Length + 2 : title.Length);
    }

    public static string Build(string? type, string summary, string? description) =>
        string.IsNullOrWhiteSpace(description) ? Title(type, summary)
            : $"{Title(type, summary)}\n\n{description.ReplaceLineEndings("\n").Trim('\n').TrimEnd()}";

    [GeneratedRegex(@"^(feat|fix|refactor|chore|docs|test|perf|build|ci|style|revert)(\([^)]*\))?!?: ")]
    private static partial Regex Typed();
}

// A commit that can still be taken back. Branch is the full ref name, or null when HEAD was detached, and
// Parent is null for the first commit.
public sealed record CommitUndo(string? Branch, string? Parent, string Commit);

// A cherry-pick that can be taken back: the commit it made, and the branch to return to.
public sealed record CherryPick(CommitUndo Made, string From);

// A change RepoLark would not make. The message says why, for the user.
public class RefusedException(string reason) : IOException(reason);

// Why a commit was left in place.
public sealed class UndoRefusedException(string reason) : RefusedException(reason);
