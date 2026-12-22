using System.Globalization;
using System.Text.RegularExpressions;

namespace RepoLark.Core;

// How changes get from one stage to the next.
public enum MoveBy { ReviewRequest, DirectMerge }

// A branch that changes pass through. Branch is a full name, or a pattern with one "*".
public sealed record Stage(string Id, string Branch, int FlagAfterDays);

// Whether releases are tagged on the last stage, and what the tags look like.
public sealed record ReleaseSettings(bool Enabled, string TagFormat)
{
    public const string DefaultTagFormat = "v{major}.{minor}.{patch}";
}

// How changes reach a release: the stages, in the order changes move through them.
public sealed record Workflow(string Id, string Name, IReadOnlyList<Stage> Stages)
{
    public MoveBy MoveBy { get; init; }
    public CommitTitles CommitTitles { get; init; } = CommitTitles.Conventional;
    public ReleaseSettings Release { get; init; } = new(false, ReleaseSettings.DefaultTagFormat);

    public bool Equals(Workflow? other) => other != null && Id == other.Id && Name == other.Name
        && Stages.SequenceEqual(other.Stages) && MoveBy == other.MoveBy && CommitTitles == other.CommitTitles
        && Release == other.Release;

    public override int GetHashCode() => HashCode.Combine(Id, Name);

    // Whether a branch is one of the stages. Stage branches are never cleared out as merged.
    public bool HasStage(string branch) => Stages.Any(stage => BranchPattern.Matches(stage.Branch, branch));

    // Changes reach such a branch by review request only, so the remote will refuse a push to it.
    public bool Protects(string branch) => MoveBy == MoveBy.ReviewRequest && HasStage(branch);
}

// The user's workflows, kept in a file of their own.
public interface IWorkflowStore
{
    // Never throws for a missing or damaged file.
    IReadOnlyList<Workflow> Load();
    // Throws InvalidDataException, and writes nothing, when a new or changed workflow cannot be used.
    Task SaveAsync(IReadOnlyList<Workflow> workflows);
}

// A branch on the remote, named without the remote, and when its newest commit was made.
public sealed record BranchActivity(string Name, DateTimeOffset LastCommit)
{
    // The id of that commit.
    public string? Tip { get; init; }
}

// A stage in one repository. Branch is null when the repository has none that fits.
public sealed record ResolvedStage(Stage Stage, string? Branch);

public static class BranchPattern
{
    public static bool IsPattern(string branch) => branch.Contains('*');

    // "*" stands for any text, as in "release/*".
    public static bool Matches(string pattern, string branch)
    {
        var star = pattern.IndexOf('*');
        if (star < 0) return pattern == branch;
        return branch.Length >= pattern.Length - 1
            && branch.StartsWith(pattern[..star], StringComparison.Ordinal)
            && branch.EndsWith(pattern[(star + 1)..], StringComparison.Ordinal);
    }

    // The branch each stage means in a repository with these branches. A pattern takes the one with the newest
    // commit, leaving out any that another stage names.
    public static IReadOnlyList<ResolvedStage> Resolve(Workflow workflow, IReadOnlyList<BranchActivity> branches)
    {
        var named = workflow.Stages.Select(stage => stage.Branch).Where(branch => !IsPattern(branch))
            .ToHashSet(StringComparer.Ordinal);
        return workflow.Stages.Select(stage => new ResolvedStage(stage, IsPattern(stage.Branch)
            ? branches.Where(branch => !named.Contains(branch.Name) && Matches(stage.Branch, branch.Name))
                .OrderByDescending(branch => branch.LastCommit).ThenBy(branch => branch.Name, StringComparer.Ordinal)
                .FirstOrDefault()?.Name
            : branches.Any(branch => branch.Name == stage.Branch) ? stage.Branch : null)).ToArray();
    }

    // Where changes on a stage go next: the first later stage that the repository has.
    public static ResolvedStage? Next(IReadOnlyList<ResolvedStage> stages, int index) =>
        stages.Skip(index + 1).FirstOrDefault(stage => stage.Branch != null);
}

// StageId is set when the problem is with one stage, so it can be shown beside it.
public sealed record WorkflowProblem(string Message, string? StageId = null);

public static partial class WorkflowRules
{
    public const int NameLength = 100;
    public const int MaxDays = 3650;

    // Every reason a workflow cannot be used. Its name is checked against the others by CheckAll.
    public static IReadOnlyList<WorkflowProblem> Check(Workflow workflow)
    {
        var problems = new List<WorkflowProblem>();
        if (string.IsNullOrWhiteSpace(workflow.Id)) problems.Add(new("A workflow needs an id."));
        if (string.IsNullOrWhiteSpace(workflow.Name)) problems.Add(new("Give the workflow a name."));
        else if (workflow.Name.Length > NameLength) problems.Add(new($"Use a name of up to {NameLength} characters."));
        if (workflow.Stages.Count == 0) problems.Add(new("A workflow needs at least one stage."));

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var branches = new HashSet<string>(StringComparer.Ordinal);
        foreach (var stage in workflow.Stages)
        {
            if (string.IsNullOrWhiteSpace(stage.Id) || !ids.Add(stage.Id))
                problems.Add(new("Each stage needs an id of its own.", stage.Id));
            if (string.IsNullOrWhiteSpace(stage.Branch)) problems.Add(new("Enter a branch name.", stage.Id));
            else if (stage.Branch.Count(c => c == '*') > 1) problems.Add(new("Use only one * in a branch name.", stage.Id));
            else if (!IsBranchName(stage.Branch)) problems.Add(new($"Git does not allow a branch named {stage.Branch}.", stage.Id));
            else if (!branches.Add(stage.Branch)) problems.Add(new($"{stage.Branch} is already a stage.", stage.Id));
            if (stage.FlagAfterDays is < 0 or > MaxDays)
                problems.Add(new($"Enter a number of days from 0 to {MaxDays}.", stage.Id));
        }

        if (workflow.Release.Enabled && !IsTagFormat(workflow.Release.TagFormat))
            problems.Add(new("A tag format needs {major}, {minor} and {patch} once each, with something between them."));
        return problems;
    }

    // The first problem anywhere in a set of workflows, saying which one has it. Null when all can be used.
    // Those in asBefore are not checked again, so one that was already wrong does not stop changes to the others.
    public static string? CheckAll(IReadOnlyList<Workflow> workflows, IReadOnlyList<Workflow>? asBefore = null)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        // The ones left as they were come first, so a clash is blamed on the one that changed.
        foreach (var workflow in workflows.OrderBy(workflow => asBefore?.Contains(workflow) == true ? 0 : 1))
        {
            if (asBefore?.Contains(workflow) == true)
            {
                names.Add(workflow.Name);
                ids.Add(workflow.Id);
                continue;
            }
            if (Check(workflow) is [var problem, ..]) return $"{workflow.Name}: {problem.Message}";
            if (!names.Add(workflow.Name)) return $"Two workflows are called {workflow.Name}.";
            if (!ids.Add(workflow.Id)) return $"{workflow.Name}: another workflow has the same id.";
        }
        return null;
    }

    // Git's rules for a branch name, with one "*" allowed. These names are handed to Git later, and can come
    // from someone else's file.
    public static bool IsBranchName(string name) =>
        name.Length is > 0 and <= 255 && name is not ("@" or "HEAD") && !name.StartsWith('-') && !name.EndsWith('.')
        && name.Count(c => c == '*') <= 1
        && !name.Any(c => c <= ' ' || c == 127 || c is '~' or '^' or ':' or '?' or '[' or '\\')
        && !name.Contains("..", StringComparison.Ordinal) && !name.Contains("@{", StringComparison.Ordinal)
        && name.Split('/').All(part => part.Length > 0 && part[0] != '.' && !part.EndsWith(".lock", StringComparison.Ordinal));

    [GeneratedRegex(@"\{(major|minor|patch)\}")]
    private static partial Regex Placeholder();

    private static bool IsTagFormat(string format)
    {
        // Split keeps the captured names, so the text around and between them is at the even places.
        var parts = Placeholder().Split(format);
        if (parts.Length != 7 || parts.Where((_, i) => i % 2 == 1).Distinct().Count() != 3) return false;
        // Numbers that run together could not be told apart again.
        if (!parts[2].Any(c => !char.IsAsciiDigit(c)) || !parts[4].Any(c => !char.IsAsciiDigit(c))) return false;
        var example = string.Concat(parts.Select((part, i) => i % 2 == 1 ? i.ToString(CultureInfo.InvariantCulture) : part));
        return !example.Contains('{') && !example.Contains('}') && !example.Contains('*') && IsBranchName(example);
    }
}

// Adding workflows from a file to the user's own.
public static class WorkflowImport
{
    // The names in the file that the user already has, so they can be asked about.
    public static IReadOnlyList<string> Clashes(IReadOnlyList<Workflow> mine, IReadOnlyList<Workflow> incoming) =>
        incoming.Select(workflow => workflow.Name)
            .Where(name => mine.Any(own => Same(own.Name, name))).ToArray();

    // A replaced workflow keeps its id, so the repositories that follow it still do. One that is kept beside
    // the user's own gets a new name, and every addition gets an id nothing else has.
    public static IReadOnlyList<Workflow> Combine(IReadOnlyList<Workflow> mine, IReadOnlyList<Workflow> incoming,
        IReadOnlyCollection<string> replacing)
    {
        var result = mine.ToList();
        foreach (var workflow in incoming)
        {
            var at = result.FindIndex(own => Same(own.Name, workflow.Name));
            if (at >= 0 && replacing.Any(name => Same(name, workflow.Name)))
            {
                result[at] = workflow with { Id = result[at].Id };
                continue;
            }
            var name = workflow.Name;
            for (var number = 2; result.Any(own => Same(own.Name, name)); number++)
            {
                var suffix = $" ({number})";
                name = workflow.Name[..Math.Min(workflow.Name.Length, WorkflowRules.NameLength - suffix.Length)] + suffix;
            }
            var id = result.Any(own => own.Id == workflow.Id) ? Guid.NewGuid().ToString() : workflow.Id;
            result.Add(workflow with { Id = id, Name = name });
        }
        return result;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
