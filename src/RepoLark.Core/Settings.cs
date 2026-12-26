namespace RepoLark.Core;

public enum ThemePreference { System, Light, Dark }

public enum StartupView { RestoreTabs, AllRepositories }

// What a pull does when both sides have new commits.
public enum PullChoice { Ask, Merge, Rebase }

public enum HostType { GitHub, GitLab, AzureDevOps, Bitbucket, Other }

// A host the user added or typed. A null type is still to be chosen.
public sealed record HostSetting(string Address, HostType? Type);

// Equal when the entries are, so two readings of the same settings are equal.
public sealed class HostList(IEnumerable<HostSetting>? hosts = null) : IReadOnlyList<HostSetting>, IEquatable<HostList>
{
    private readonly HostSetting[] _hosts = hosts?.ToArray() ?? [];

    public int Count => _hosts.Length;
    public HostSetting this[int index] => _hosts[index];
    public IEnumerator<HostSetting> GetEnumerator() => ((IEnumerable<HostSetting>)_hosts).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _hosts.GetEnumerator();
    public bool Equals(HostList? other) => other != null && _hosts.SequenceEqual(other._hosts);
    public override bool Equals(object? obj) => Equals(obj as HostList);
    public override int GetHashCode() => _hosts.Length;
}

// Which workflow a repository follows. Repository is its folder on this computer.
public sealed record AssignedWorkflow(string Repository, string Workflow);

// Compared by what it holds, so settings with the same assignments are equal.
public sealed class WorkflowAssignments(IEnumerable<AssignedWorkflow> assigned)
    : IReadOnlyList<AssignedWorkflow>, IEquatable<WorkflowAssignments>
{
    private readonly AssignedWorkflow[] _assigned = assigned.ToArray();

    public WorkflowAssignments() : this([]) { }

    public int Count => _assigned.Length;
    public AssignedWorkflow this[int index] => _assigned[index];
    public IEnumerator<AssignedWorkflow> GetEnumerator() => ((IEnumerable<AssignedWorkflow>)_assigned).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _assigned.GetEnumerator();
    public bool Equals(WorkflowAssignments? other) => other != null && _assigned.SequenceEqual(other._assigned);
    public override bool Equals(object? obj) => Equals(obj as WorkflowAssignments);
    public override int GetHashCode() => _assigned.Length;
}

// A commit the user says the first stage does not need. Repository is its folder on this computer.
public sealed record NotNeededCommit(string Repository, string Commit);

// Compared by what it holds, as the assignments are.
public sealed class NotNeededCommits(IEnumerable<NotNeededCommit> commits)
    : IReadOnlyList<NotNeededCommit>, IEquatable<NotNeededCommits>
{
    private readonly NotNeededCommit[] _commits = commits.ToArray();

    public NotNeededCommits() : this([]) { }

    public int Count => _commits.Length;
    public NotNeededCommit this[int index] => _commits[index];
    public IEnumerator<NotNeededCommit> GetEnumerator() => ((IEnumerable<NotNeededCommit>)_commits).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _commits.GetEnumerator();
    public bool Equals(NotNeededCommits? other) => other != null && _commits.SequenceEqual(other._commits);
    public override bool Equals(object? obj) => Equals(obj as NotNeededCommits);
    public override int GetHashCode() => _commits.Length;
}

// The user's preferences. Trust, tabs and the repository list are in WorkspaceState.
public sealed record AppSettings
{
    public static IReadOnlyList<int> InterfaceSizes { get; } = [90, 100, 110, 125];
    public static IReadOnlyList<int> CodeTextSizes { get; } = [11, 12, 13, 14, 16];
    public static IReadOnlyList<int> TabWidths { get; } = [2, 4, 8];
    public static IReadOnlyList<int> DiscardDays { get; } = [1, 7, 30];

    public ThemePreference Theme { get; init; }
    // Whether lists of changed files group them by folder.
    public bool FilesAsTree { get; init; }
    // Whether the repository list beside a workspace is folded to a narrow strip.
    public bool SidebarCollapsed { get; init; }
    public StartupView Startup { get; init; }
    // In percent.
    public int InterfaceSize { get; init; } = 100;
    public int CodeTextSize { get; init; } = 12;
    public int TabWidth { get; init; } = 4;
    // How diffs are drawn.
    public bool WrapLines { get; init; } = true;
    public bool ShowSpaces { get; init; }
    public bool HideSpacingChanges { get; init; }
    // Whether diffs show the old and new lines side by side, where there is room.
    public bool SplitDiffs { get; init; }
    // How long copies of discarded work are kept.
    public int KeepDiscardedDays { get; init; } = 7;
    public bool AskBeforeDiscarding { get; init; }
    // For repositories without a workflow.
    public CommitTitles CommitTitles { get; init; }
    public HostList Hosts { get; init; } = new();
    // Who is signed in where, without any secret. Never exported or imported.
    public HostAccountList Accounts { get; init; } = new();
    public PullChoice WhenDiverged { get; init; }
    // Whether a refused push offers to replace the commits on the remote, asking each time. It lets work on the
    // remote be overwritten, so it is never exported or imported.
    public bool AskToReplaceCommits { get; init; }
    // Repositories by folder, so never exported or imported.
    public WorkflowAssignments Workflows { get; init; } = new();
    // Hidden from the missing commits. Repositories by folder, so never exported or imported.
    public NotNeededCommits NotNeeded { get; init; } = new();
    // Whether a fetch removes remote-tracking branches that were deleted on the remote.
    public bool PruneOnFetch { get; init; } = true;
    // The Git program the user chose. Null means the one found on this computer.
    // It is a program to run, so it is never exported or imported.
    public string? GitPath { get; init; }
    // Where Clone puts new repositories. Null means the first trusted folder. A path on this computer,
    // so it is never exported or imported.
    public string? CloneFolder { get; init; }
}

public interface ISettingsStore
{
    // Never throws for a missing or damaged file. A value that cannot be used is its default.
    AppSettings Load();
    Task SaveAsync(AppSettings settings);
}
