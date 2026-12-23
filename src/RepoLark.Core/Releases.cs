using System.Globalization;
using System.Text.RegularExpressions;

namespace RepoLark.Core;

// A release's three numbers.
public sealed record ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>
{
    public int CompareTo(ReleaseVersion? other) => other == null ? 1
        : (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
}

// Release tags, written as a workflow's tag format says, such as "v{major}.{minor}.{patch}".
public static partial class TagFormat
{
    // Null when the tag is not a release in this format, such as "v2.0.0-rc1".
    public static ReleaseVersion? Read(string format, string tag)
    {
        // Split keeps the captured names at the odd places.
        var pattern = string.Concat(Placeholder().Split(format)
            .Select((part, i) => i % 2 == 1 ? $"(?<{part}>[0-9]{{1,9}})" : Regex.Escape(part)));
        var match = Regex.Match(tag, $@"\A{pattern}\z", RegexOptions.CultureInvariant);
        if (!match.Success || !match.Groups["major"].Success || !match.Groups["minor"].Success
            || !match.Groups["patch"].Success) return null;
        int Number(string name) => int.Parse(match.Groups[name].Value, CultureInfo.InvariantCulture);
        return new(Number("major"), Number("minor"), Number("patch"));
    }

    public static string Write(string format, ReleaseVersion version) => Placeholder().Replace(format, match =>
        (match.Groups[1].Value switch { "major" => version.Major, "minor" => version.Minor, _ => version.Patch })
        .ToString(CultureInfo.InvariantCulture));

    [GeneratedRegex(@"\{(major|minor|patch)\}")]
    private static partial Regex Placeholder();
}

public enum VersionBump { Patch, Minor, Major }

public static partial class NextVersion
{
    // From the titles of the commits being released. footer is set when a message has a BREAKING CHANGE line.
    public static VersionBump Bump(IEnumerable<string> subjects, bool footer)
    {
        if (footer) return VersionBump.Major;
        var bump = VersionBump.Patch;
        foreach (var subject in subjects)
        {
            var title = Title().Match(subject);
            if (!title.Success) continue;
            if (title.Groups["breaking"].Success) return VersionBump.Major;
            if (title.Groups["type"].Value.Equals("feat", StringComparison.OrdinalIgnoreCase)) bump = VersionBump.Minor;
        }
        return bump;
    }

    // The first release counts from 0.0.0.
    public static ReleaseVersion After(ReleaseVersion? last, VersionBump bump)
    {
        last ??= new(0, 0, 0);
        return bump switch
        {
            VersionBump.Major => new(last.Major + 1, 0, 0),
            VersionBump.Minor => new(last.Major, last.Minor + 1, 0),
            _ => last with { Patch = last.Patch + 1 }
        };
    }

    // "type(scope)!: text".
    [GeneratedRegex(@"^(?<type>[A-Za-z]+)(\([^)]*\))?(?<breaking>!)?: ")]
    private static partial Regex Title();
}

// Commits that have not moved on. Oldest is when the first of them was committed, and Commits lists the newest.
public sealed record PendingChanges(int Count, DateTimeOffset? Oldest, IReadOnlyList<Commit> Commits)
{
    public const int Listed = 500;

    public static PendingChanges None { get; } = new(0, null, []);

    // Whole days. Null when nothing waits.
    public int? Days(DateTimeOffset now) => Oldest is { } oldest ? Math.Max(0, (int)(now - oldest).TotalDays) : null;

    public bool PastLimit(int limit, DateTimeOffset now) => Days(now) > limit;
}

// One stage in one repository. Branch is null when the repository has none that fits. Next is the branch its
// changes go to, and Changes what has not got there: both are null on the last stage the repository has.
public sealed record StageWaiting(Stage Stage, string? Branch, string? Next, PendingChanges? Changes)
{
    // The commits that the two branches were at when they were compared.
    public string? Tip { get; init; }
    public string? NextTip { get; init; }
}

public sealed record ReleaseTag(string Name, ReleaseVersion Version, DateTimeOffset? Date);

// What the last stage has that no release holds. Last is null before the first release.
public sealed record Unreleased(ReleaseTag? Last, PendingChanges Changes, VersionBump Bump)
{
    // Offered only with conventional titles, and only when there is something to release.
    public ReleaseVersion? Suggested(CommitTitles titles) =>
        titles == CommitTitles.Conventional && Changes.Count > 0 ? NextVersion.After(Last?.Version, Bump) : null;
}

// Remote is null when there is none to compare with. Unreleased is null when the workflow does not tag releases,
// or the repository lacks the last stage's branch.
public sealed record ReleaseState(string? Remote, IReadOnlyList<StageWaiting> Stages, Unreleased? Unreleased)
{
    // Where the remote is on the web, or null when it is not.
    public WebRemote? Web { get; init; }
}

// A change made on a later stage that the first one lacks. Stage is the earliest later stage that has it, as an
// index into the workflow's stages.
public sealed record MissingCommit(Commit Commit, int Stage);

// Newest first within a stage. Complete is false when a stage had more candidates than are checked.
public sealed record MissingCheck(IReadOnlyList<MissingCommit> Commits, bool Complete)
{
    // The newest candidates on each later stage that are tried.
    public const int Checked = 500;

    public static MissingCheck None { get; } = new([], true);
}

// The Git that can try a commit on a branch without touching any files.
public static partial class GitVersions
{
    public static Version TriesCommits { get; } = new(2, 40);

    // The oldest Git that RepoLark works with. Staging and unstaging need it.
    public static Version Minimum { get; } = new(2, 25);

    // Such as "2.56.1.windows.2". A version that cannot be read counts as too old.
    public static bool ChecksMissingCommits(string version, Version? since = null) =>
        AtLeast(version, since ?? TriesCommits);

    public static bool IsSupported(string version) => AtLeast(version, Minimum);

    private static bool AtLeast(string version, Version oldest)
    {
        var match = Numbers().Match(version);
        return match.Success && new Version(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture)) >= oldest;
    }

    [GeneratedRegex(@"\A([0-9]{1,6})\.([0-9]{1,6})")]
    private static partial Regex Numbers();
}

public interface IReleaseReader
{
    // Compares what the last fetch brought. Nothing is changed.
    Task<ReleaseState> ReleaseStateAsync(Repository trustedRoot, Workflow workflow, CancellationToken token);
    // What later stages have that the first lacks, between the commits that the state compared. Null when this Git
    // cannot tell. No branch or file is changed.
    Task<MissingCheck?> MissingCommitsAsync(Repository trustedRoot, ReleaseState state, CancellationToken token);
}
