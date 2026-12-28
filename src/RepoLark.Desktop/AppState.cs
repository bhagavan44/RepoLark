using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// One known repository. The tab strip, sidebar and home table all show this.
internal sealed partial class RepositoryItem(string path) : ObservableObject
{
    public Repository Repository => field ??= new(path)
    {
        Verify = () => RepositoryInspector.Require(path, Target),
        VerifyGitTarget = actual => RepositoryInspector.CheckGitTarget(Target, actual)
    };
    // Listed because it is in a trusted folder, so it is trusted only while that holds.
    public bool FromFolder { get; set; }
    internal long Generation { get; set; }
    // When a background read was last asked for, whether or not it worked.
    internal DateTime TriedAt { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(ActionName), nameof(OpenDescription), nameof(ActionDescription), nameof(Description))]
    public partial string? DisplayName { get; set; }

    public string Name => DisplayName ?? Repository.Name;
    public string Path => Repository.RootPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Folder), nameof(Place), nameof(ActionName), nameof(OpenDescription), nameof(ActionDescription),
        nameof(Description))]
    public partial string? Location { get; set; }

    public string ActionName => Location == null ? Name : $"{Name}, {Location}";

    [ObservableProperty]
    public partial DateTimeOffset LastUsed { get; set; }

    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    // Said above the first repository of its folder in the sidebar.
    [ObservableProperty]
    public partial string? GroupHeader { get; set; }

    // The last fetch RepoLark ran here since it started.
    public DateTimeOffset? FetchedAt { get; set; }

    // Where the folder led when it was trusted. Git runs only while it still leads there.
    public RepositoryTarget? Target { get; set; }

    // The user's own grouping, or null.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Place), nameof(Description))]
    public partial string? Group { get; set; }

    // When the status was last read successfully, also in an earlier run. Null for never.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckedText), nameof(CheckedTime), nameof(ChangesNote))]
    public partial DateTimeOffset? CheckedAt { get; set; }

    // No repository at the path any more.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnavailable), nameof(ActionText), nameof(ActionDescription))]
    public partial bool IsMissing { get; set; }

    // The path now leads to another repository than the one trusted.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnavailable))]
    public partial bool IsReplaced { get; set; }

    // What Locate and the Missing filter cover.
    public bool IsUnavailable => IsMissing || IsReplaced;

    // The sidebar's mark for local changes.
    public string DirtyMark => IsDirty ? $"●{Status!.Files.Count:N0}" : "";

    // True while the repository's tab is the active one.
    [ObservableProperty]
    public partial bool IsActive { get; set; }

    // True while the repository has a tab, active or not.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenText), nameof(OpenDescription), nameof(ActionText), nameof(ActionDescription))]
    public partial bool IsOpen { get; set; }

    // Null until the first successful read. A failed read keeps the last status and sets Problem.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(IsDirty), nameof(ChangesText), nameof(SyncText), nameof(Description),
        nameof(Branch), nameof(IsClean), nameof(FilesText), nameof(DirtyMark), nameof(AheadText), nameof(BehindText), nameof(SyncNote), nameof(SyncState))]
    [NotifyPropertyChangedFor(nameof(RemoteState), nameof(IsRemoteFailed), nameof(IsDiverged), nameof(IsRemoteQuiet),
        nameof(IsRemoteWaiting), nameof(HasProblem))]
    [NotifyPropertyChangedFor(nameof(HasConflicts), nameof(IsUnknown), nameof(IsStale), nameof(ChangesNote))]
    public partial RepositoryStatus? Status { get; set; }

    [ObservableProperty]
    public partial string? Remote { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastCommitAge), nameof(LastCommitTime))]
    public partial DateTimeOffset? LastCommit { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(Description), nameof(ProblemTip))]
    [NotifyPropertyChangedFor(nameof(RemoteState), nameof(IsRemoteFailed), nameof(IsDiverged), nameof(IsRemoteQuiet),
        nameof(IsRemoteWaiting), nameof(HasProblem))]
    [NotifyPropertyChangedFor(nameof(IsStale), nameof(ChangesNote))]
    public partial string? Problem { get; set; }

    // Ticked in the home table.
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    // The last network command could not sign in. Not saved: the next one says again.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoteState), nameof(IsRemoteFailed), nameof(IsDiverged), nameof(IsRemoteQuiet),
        nameof(IsRemoteWaiting), nameof(HasProblem))]
    public partial bool SignInNeeded { get; set; }

    // What Git said about the problem, when a Git command caused it.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemTip))]
    public partial string? ProblemDetail { get; set; }

    // The home row has no room for Git's text, so it sits in the tooltip.
    public string? ProblemTip => string.IsNullOrEmpty(ProblemDetail) ? Problem : ProblemDetail;

    partial void OnProblemChanged(string? value)
    {
        ProblemDetail = null;
        IsMissing = IsReplaced = false; // Set again, after the problem, by whoever finds one of these.
    }

    public string Subtitle => Status?.Branch ?? Problem ?? "";
    public bool IsDirty => Status?.Files.Count > 0;
    public string ChangesText => IsDirty ? $"{Status!.Files.Count:N0} changed" : "";
    public string AheadText => Status?.Ahead > 0 ? $"↑{Status.Ahead}" : "";
    public string BehindText => Status?.Behind > 0 ? $"↓{Status.Behind}" : "";
    public string SyncText => JoinFilled(" ", AheadText, BehindText);

    // The home table has a column for each of these and says so when there is nothing to do.
    public string Branch => Status?.Branch ?? "";
    public bool IsClean => Status?.Files.Count == 0;
    // Not read yet is not the same as nothing to commit.
    public bool IsUnknown => Status == null;
    public string FilesText => Status?.Files.Count switch { null => "Unknown", 0 => "None", 1 => "1 file", var count => $"{count:N0} files" };
    public bool HasConflicts => Status?.Files.Any(file => file.Conflict) == true;
    // Each kind counted on its own. A file staged and then edited counts as both.
    public string ChangeCounts
    {
        get
        {
            if (Status is not { } status) return "";
            string Count(Func<FileChange, bool> kind, string one, string? many = null) => status.Files.Count(kind) switch
            {
                0 => "",
                1 => $"1 {one}",
                var count => $"{count:N0} {many ?? one}"
            };
            return JoinFilled(" · ", Count(f => f.Conflict, "conflict", "conflicts"), Count(f => f.Staged, "staged"),
                Count(f => f.Unstaged, "unstaged"), Count(f => f.Untracked, "untracked"));
        }
    }
    // What is shown may no longer be so: it was not read in this run, or the last read failed.
    public bool IsStale => Status == null || Problem != null;
    public string CheckedText => CheckedAt == null ? "Never checked"
        : RelativeTime.Format(CheckedAt, DateTimeOffset.Now) is { Length: > 0 } age
            ? $"Checked {char.ToLower(age[0])}{age[1..]}"
            : $"Checked {CheckedAt.Value.LocalDateTime:d}";
    public string CheckedTime => CheckedAt == null ? "Never checked" : $"Checked {CheckedAt.Value.LocalDateTime:f}";
    // Under the count: how old it is when it may be out of date, and the kinds otherwise.
    public string ChangesNote => IsStale ? CheckedText : ChangeCounts;
    public string SyncNote => Status switch
    {
        null => "",
        { Upstream: null } => "No upstream",
        { Ahead: null } => "Upstream gone",
        { Ahead: 0, Behind: 0 } => "Up to date",
        _ => ""
    };
    // The home table's Remote column says where the branch stands in words.
    public string RemoteState => SignInNeeded ? "Sign-in needed"
        : Problem != null ? ""
        : Status is { Upstream: not null, Ahead: > 0, Behind: > 0 } diverged ? $"Diverged: {diverged.Behind:N0} to pull, {diverged.Ahead:N0} to push"
        : Status is { Behind: > 0 } behind ? $"{behind.Behind:N0} to pull"
        : Status is { Ahead: > 0 } ahead ? $"{ahead.Ahead:N0} to push"
        : SyncNote;
    public bool IsDiverged => !SignInNeeded && Problem == null && Status is { Ahead: > 0, Behind: > 0 };
    public bool IsRemoteFailed => SignInNeeded;
    public bool IsRemoteWaiting => !SignInNeeded && Problem == null && !IsDiverged && (Status?.Ahead > 0 || Status?.Behind > 0);
    public bool IsRemoteQuiet => !IsRemoteFailed && !IsDiverged && !IsRemoteWaiting;
    // What the Problems filter shows.
    public bool HasProblem => SignInNeeded || Problem != null || Status is { Ahead: > 0, Behind: > 0 };

    // The folder that holds the repository, and the repository's own path, with the home folder shortened.
    public string Folder => Location ?? Shorten(System.IO.Path.GetDirectoryName(Path) ?? Path);
    public string Place => Group == null ? Folder : $"{Group} · {Folder}";
    public string ShortPath => Shorten(Path);

    internal static string Shorten(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var inside = home.Length > 0 && (path + System.IO.Path.DirectorySeparatorChar)
            .StartsWith(home + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return inside ? "~" + path[home.Length..].Replace('\\', '/') : path;
    }

    // For the status bar: the arrows, or why there are none.
    public string SyncState => SyncText.Length > 0 ? SyncText : SyncNote;
    public string LastCommitAge => LastCommit == null ? "" : RelativeTime.Format(LastCommit, DateTimeOffset.Now) ?? LastCommitTime!;
    public string? LastCommitTime => LastCommit?.LocalDateTime.ToString("f");
    public string OpenText => IsOpen ? "Go to tab" : "Open in tab";
    public string OpenDescription => $"{OpenText}, {ActionName}";
    // The row's button finds a missing repository instead of opening it.
    public string ActionText => IsMissing ? "Locate…" : OpenText;
    public string ActionDescription => IsMissing ? $"Locate, {ActionName}" : OpenDescription;

    // The age grows while the time it comes from stays the same.
    public void UpdateAge()
    {
        OnPropertyChanged(nameof(LastCommitAge));
        OnPropertyChanged(nameof(CheckedText));
        OnPropertyChanged(nameof(ChangesNote));
    }

    // Read aloud for a row, where the arrows would mean little.
    public string Description => JoinFilled(", ", ActionName, Subtitle, ChangesText,
        Status?.Ahead > 0 ? $"{Status.Ahead} ahead" : "", Status?.Behind > 0 ? $"{Status.Behind} behind" : "",
        Group == null ? "" : $"group {Group}");

    private static string JoinFilled(string separator, params string[] parts) => string.Join(separator, parts.Where(p => p.Length > 0));

    // The address of the remote's host, or null for none. The label for it follows the user's host types.
    public string? Host { get; private set; }
    private bool _read;

    public void Describe(IReadOnlyList<HostSetting>? hosts)
    {
        if (_read) Remote = RemoteHost.Describe(Host, hosts);
    }

    public void Apply(RepositorySummary summary, IReadOnlyList<HostSetting>? hosts = null)
    {
        Status = summary.Status;
        (Host, _read) = (summary.RemoteHost, true);
        Describe(hosts);
        LastCommit = summary.LastCommit;
        UpdateAge();
        Problem = null;
        CheckedAt = DateTimeOffset.UtcNow;
    }
}

// What RepoLark remembers between launches. It is the only writer of the saved state.
internal sealed class AppState
{
    public RepositoryOperations Operations { get; } = new();
    public OperationFeed Activity { get; } = new();
    public FetchLog Fetches { get; }
    private readonly Dictionary<RepositoryItem, (long Generation, Task Work)> _pending = [];
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly IWorkspaceStore? _store;
    private readonly ISettingsStore? _settingsStore;
    private readonly IWorkflowStore? _workflowStore;
    private AppSettings _settings;

    public AppState(IWorkspaceStore? store = null, ISettingsStore? settings = null, IWorkflowStore? workflows = null)
    {
        _store = store;
        Fetches = new(store as IFetchTimeStore, Guard);
        _settingsStore = settings;
        _workflowStore = workflows;
        Workflows = workflows?.Load() ?? [];
        // Settings first: reading them moves them out of the workspace file before anything saves it.
        _settings = settings?.Load() ?? new();
        var saved = store?.Load() ?? new();
        Folders = new(saved.Folders);
        _excluded = [.. saved.Excluded];
        Repositories = new(saved.Repositories
            .Where(r => !r.FromFolder || Covers(r.Path))
            .Select(r => new RepositoryItem(r.Path)
            {
                DisplayName = r.DisplayName, IsPinned = r.Pinned, LastUsed = r.LastUsed,
                FromFolder = r.FromFolder, Group = r.Group, CheckedAt = r.CheckedAt
            }));
        foreach (var group in Repositories.GroupBy(item => item.Name))
            Distinguish(group.ToArray());
        Repositories.CollectionChanged += (_, change) =>
        {
            foreach (RepositoryItem changed in change.NewItems ?? change.OldItems ?? Array.Empty<RepositoryItem>())
                Distinguish(Repositories.Where(item => item.Name == changed.Name).ToArray());
        };
        OpenTabs = saved.OpenTabs;
        ActiveTab = saved.ActiveTab;
        foreach (var item in Repositories) item.Target = saved.Repositories.FirstOrDefault(r => r.Path == item.Path)?.Target;
    }

    // Compare the full collection so filtering cannot change a repository's label.
    // Walk up only while the trailing folders still match, including drive roots if needed.
    private static void Distinguish(RepositoryItem[] items)
    {
        if (items.Length < 2)
        {
            if (items.Length == 1) items[0].Location = null;
            return;
        }
        var includeFolder = items.Any(item => item.DisplayName != null);
        var remaining = items.Select(item => (Item: item,
            Parent: includeFolder ? item.Path : Path.GetDirectoryName(item.Path), Suffix: "")).ToArray();
        while (remaining.Length > 0)
        {
            var next = new List<(RepositoryItem Item, string? Parent, string Suffix)>();
            foreach (var group in remaining.GroupBy(row =>
            {
                var part = Path.GetFileName(row.Parent) is { Length: > 0 } name ? name : row.Parent;
                return row.Suffix.Length == 0 ? part : Path.Combine(part ?? "", row.Suffix);
            }))
            {
                foreach (var row in group)
                {
                    if (group.Count() == 1 || row.Parent == null)
                        row.Item.Location = group.Key ?? row.Item.Path;
                    else
                        next.Add((row.Item, Path.GetDirectoryName(row.Parent), group.Key ?? ""));
                }
            }
            remaining = next.ToArray();
        }
    }

    // Every repository here was trusted by the user, by itself or through its folder.
    public ObservableCollection<RepositoryItem> Repositories { get; }

    // Trusted folders, with every repository in them now and later.
    public ObservableCollection<string> Folders { get; }

    // Repositories in those folders that are not trusted all the same.
    private readonly List<string> _excluded;

    public IReadOnlyList<string> OpenTabs { get; private set; }
    public string? ActiveTab { get; private set; }

    public event Action? SaveFailed;

    public AppSettings Settings
    {
        get => _settings;
        set => Change(value);
    }

    public event Action? SettingsChanged;

    public IReadOnlyList<Workflow> Workflows { get; private set; }

    public event Action? WorkflowsChanged;

    // The workflow a repository follows, or null.
    public Workflow? WorkflowOf(RepositoryItem item) => Workflows.FirstOrDefault(workflow =>
        workflow.Id == _settings.Workflows.FirstOrDefault(a => SamePath(a.Repository, item.Path))?.Workflow);

    // A repository follows one workflow or none.
    public void Assign(RepositoryItem item, string? workflow)
    {
        var others = _settings.Workflows.Where(a => !SamePath(a.Repository, item.Path));
        Settings = _settings with
        {
            Workflows = new(workflow == null ? others : others.Append(new(item.Path, workflow)))
        };
    }

    public bool IsNotNeeded(RepositoryItem item, string commit) =>
        _settings.NotNeeded.Any(entry => entry.Commit == commit && SamePath(entry.Repository, item.Path));

    // Hides a commit from one repository's missing commits, or shows it again.
    public void SetNotNeeded(RepositoryItem item, string commit, bool notNeeded)
    {
        var others = _settings.NotNeeded.Where(entry => entry.Commit != commit || !SamePath(entry.Repository, item.Path));
        Settings = _settings with { NotNeeded = new(notNeeded ? others.Append(new(item.Path, commit)) : others) };
    }

    // The caller keeps out what cannot be used: the store refuses to write it.
    public async void SetWorkflows(IReadOnlyList<Workflow> workflows)
    {
        if (Workflows.SequenceEqual(workflows)) return;
        Workflows = workflows.ToArray();
        WorkflowsChanged?.Invoke();
        if (_workflowStore == null) return;
        try
        {
            await _workflowStore.SaveAsync(Workflows);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            SaveFailed?.Invoke();
        }
    }

    public ThemePreference Theme
    {
        get => _settings.Theme;
        set => Change(_settings with { Theme = value });
    }

    // Whether lists of changed files group them by folder.
    public bool FilesAsTree
    {
        get => _settings.FilesAsTree;
        set => Change(_settings with { FilesAsTree = value });
    }

    // Asked again before Git runs: a link can have replaced a folder's repository since it was listed.
    public bool IsTrusted(RepositoryItem item) =>
        Repositories.Contains(item) && !item.FromFolder ? !HasMoved(item) : Covers(item.Path);

    private static bool HasMoved(RepositoryItem item) => item.Target != null
        && RepositoryScanner.IsRepository(item.Path) && RepositoryInspector.Locate(item.Path) != item.Target;

    // Notes where a trusted repository leads, before Git runs in it. A trusted folder covers what replaces a
    // repository inside it. One trusted by itself keeps what the user approved. Returns whether this changed.
    public bool Note(RepositoryItem item)
    {
        if (!item.FromFolder && item.Target != null) return false;
        var before = item.Target;
        item.Target = RepositoryInspector.Locate(item.Path);
        return item.Target != before;
    }

    // Whether a trusted folder holds this path, after links are followed.
    private bool Covers(string path) => InAFolder(path) && !_excluded.Any(excluded => SamePath(excluded, path));

    private bool InAFolder(string path)
    {
        if (Folders.Count == 0) return false;
        var resolved = RepositoryScanner.Resolve(path);
        return Folders.Any(folder => TrustRule.Covers(RepositoryScanner.Resolve(folder), resolved, PathComparison));
    }

    public static bool SamePath(string a, string b) => string.Equals(a, b, PathComparison);

    // Returns the known repository for a folder, or a new one that is not saved or trusted yet.
    public RepositoryItem Get(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Repositories.FirstOrDefault(r => SamePath(r.Path, path))
            ?? ByAnotherName(path)
            ?? new(path) { Problem = Covers(path) ? null : "Not trusted" };
    }

    // A known worktree reached by another path, such as through a link, so it does not get a second entry.
    private RepositoryItem? ByAnotherName(string path)
    {
        if (!RepositoryScanner.IsRepository(path)) return null;
        var resolved = RepositoryScanner.Resolve(path);
        return Repositories.FirstOrDefault(r => r.Target != null && SamePath(r.Target.WorkTree, resolved) && !HasMoved(r));
    }

    // Call only after the user has trusted the folder and Git could read it.
    public void Remember(RepositoryItem item, RepositoryStatus status)
    {
        if (!Repositories.Contains(item))
        {
            // Trusting a repository again brings it back into its folder.
            _excluded.RemoveAll(path => SamePath(path, item.Path));
            item.FromFolder = Covers(item.Path);
            Repositories.Add(item);
        }
        item.Generation++;
        item.Status = status;
        item.Problem = null;
        item.LastUsed = DateTimeOffset.UtcNow;
        item.CheckedAt = item.LastUsed;
        Save();
    }

    // Puts repositories in a group, or takes them out of theirs. A group exists while it has a member.
    public void SetGroup(IReadOnlyList<RepositoryItem> items, string? name)
    {
        name = name?.Trim() is { Length: > 0 } trimmed ? trimmed : null;
        // One spelling for one group.
        name = Repositories.Select(r => r.Group).FirstOrDefault(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase)) ?? name;
        foreach (var item in items.Where(Repositories.Contains)) item.Group = name;
        Save();
    }

    // Moves what was known about a repository to where the user found it, which they have just trusted.
    public void Relocate(RepositoryItem old, RepositoryItem found, RepositoryTarget? oldTarget, RepositoryStatus status)
    {
        Remember(found, status);
        if (found == old) return;
        found.IsPinned |= old.IsPinned;
        found.Group ??= old.Group;
        if (found.DisplayName == null && old.DisplayName != null) SetDisplayName(found, old.DisplayName);
        var assigned = _settings.Workflows.FirstOrDefault(a => SamePath(a.Repository, old.Path))?.Workflow;
        if (assigned != null && WorkflowOf(found) == null) Assign(found, assigned);
        Assign(old, null);
        foreach (var entry in _settings.NotNeeded.Where(entry => SamePath(entry.Repository, old.Path)).ToArray())
        {
            SetNotNeeded(old, entry.Commit, false);
            SetNotNeeded(found, entry.Commit, true);
        }
        Repositories.Remove(old);
        old.Generation++;
        if (_store is ICommitDraftStore drafts && oldTarget != null && found.Target != null
            && Directory.Exists(found.Target.GitDirectory))
            Guard(drafts.MoveDraftAsync(oldTarget, new(found.Target, DirectoryAge.Of(found.Target.GitDirectory))));
        if (oldTarget != null && found.Target != null) Fetches.Move(oldTarget, found.Target);
        Save();
    }

    public void Rename(RepositoryItem item, string? name)
    {
        if (!Repositories.Contains(item)) return;
        SetDisplayName(item, name?.Trim() is { Length: > 0 } trimmed && trimmed != item.Repository.Name ? trimmed : null);
        Save();
    }

    private void SetDisplayName(RepositoryItem item, string? name)
    {
        var previous = item.Name;
        item.DisplayName = name;
        Distinguish(Repositories.Where(r => r.Name == previous).ToArray());
        Distinguish(Repositories.Where(r => r.Name == item.Name).ToArray());
    }

    public void TogglePin(RepositoryItem item)
    {
        item.IsPinned = !item.IsPinned;
        Save();
    }

    // Puts back a repository that was forgotten a moment ago.
    public void Restore(RepositoryItem item)
    {
        if (Repositories.Contains(item)) return;
        _excluded.RemoveAll(path => SamePath(path, item.Path));
        Repositories.Add(item);
        Save();
    }

    // The folder stays on disk. Opening it again asks for trust.
    public void Forget(RepositoryItem item)
    {
        if (!Repositories.Remove(item)) return;
        item.Generation++;
        if (_store is ICommitDraftStore drafts && item.Target != null) Guard(drafts.ForgetDraftAsync(item.Target));
        // Another worktree of it still shows these.
        if (item.Target is { } target && !Repositories.Any(r => r.Target != null && SamePath(r.Target.CommonDirectory, target.CommonDirectory)))
            Fetches.Forget(target);
        // Or the next scan of its folder would bring it straight back.
        if (InAFolder(item.Path)) _excluded.Add(item.Path);
        Save();
    }

    private async void Guard(Task write)
    {
        try { await write; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SaveFailed?.Invoke(); }
    }

    // Call only after the user has confirmed that the folder, and what is added to it later, is trusted.
    public void AddFolder(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (Folders.Any(known => SamePath(known, folder))) return;
        // Trusting the folder again includes what was removed from it before.
        _excluded.RemoveAll(path => TrustRule.Covers(folder, path, PathComparison));
        Folders.Add(folder);
        Save();
    }

    // Stops trusting a folder. Returns the repositories that are no longer trusted, which leave the list.
    public IReadOnlyList<RepositoryItem> RemoveFolder(string folder)
    {
        if (!Folders.Remove(folder)) return [];
        var gone = Repositories.Where(item => item.FromFolder && !Covers(item.Path)).ToArray();
        foreach (var item in gone) Repositories.Remove(item);
        Save();
        return gone;
    }

    public void RestoreFolder(string folder, IReadOnlyList<RepositoryItem> items)
    {
        if (!Folders.Any(known => SamePath(known, folder))) Folders.Add(folder);
        foreach (var item in items.Where(item => !Repositories.Contains(item))) Repositories.Add(item);
        Save();
    }

    // Brings the list in line with what a scan of the folders found. Returns the repositories added.
    public IReadOnlyList<RepositoryItem> Found(IReadOnlyList<string> paths)
    {
        var added = paths.Where(path => Covers(path) && !Repositories.Any(r => SamePath(r.Path, path)))
            .Select(path => new RepositoryItem(path) { FromFolder = true }).ToArray();
        // Repositories that moved or were deleted leave too, unless pinned, named, grouped or open. A folder that cannot be
        // reached, such as on an unplugged drive, keeps its list.
        var gone = Repositories.Where(item => item.FromFolder && !item.IsPinned && !item.IsOpen && item.Group == null && item.DisplayName == null
            && !paths.Any(path => SamePath(path, item.Path))
            && Folders.Any(folder => TrustRule.Covers(folder, item.Path, PathComparison) && Directory.Exists(folder))).ToArray();
        foreach (var item in gone) Repositories.Remove(item);
        foreach (var item in added) Repositories.Add(item);
        if (added.Length > 0 || gone.Length > 0) Save();
        return added;
    }

    public void SaveTabs(IReadOnlyList<string> open, string? active)
    {
        if (ActiveTab == active && OpenTabs.SequenceEqual(open)) return;
        OpenTabs = open;
        ActiveTab = active;
        Save();
    }

    // Reads local state only. It never contacts a remote.
    public async Task RefreshAsync(IEnumerable<RepositoryItem> items, IRepositoryReader reader, CancellationToken token)
    {
        var all = items.ToArray();
        foreach (var item in all) item.TriedAt = DateTime.UtcNow;
        // Git does not run where the repository is gone: it could find one further up.
        var gone = all.Where(IsGone).ToHashSet();
        foreach (var item in gone) MarkMissing(item);
        foreach (var item in all.Where(item => !item.FromFolder && HasMoved(item)))
        {
            item.Problem = "Folder changed";
            item.IsReplaced = true;
        }
        var trusted = all.Where(item => !gone.Contains(item) && IsTrusted(item)).ToArray();
        // Entries saved without a target get one here.
        if (trusted.Count(item => Note(item) && Repositories.Contains(item)) > 0) Save();
        await Task.WhenAll(trusted.Distinct().OrderByDescending(i => i.IsActive)
            .ThenByDescending(i => Operations.Visible?.Invoke(i) == true).Select(Queue));

        Task Queue(RepositoryItem item)
        {
            // Collapse requests waiting for a slot. A request after Git starts needs a fresh snapshot.
            lock (_pending)
            {
                if (_pending.TryGetValue(item, out var pending) && pending.Generation == item.Generation
                    && !pending.Work.IsCompleted)
                    return pending.Work.WaitAsync(token);
                var generation = ++item.Generation;
                var slot = Operations.ReadAsync(item, token, background: true);
                var work = Read(item, generation, slot);
                if (!slot.IsCompleted) _pending[item] = (generation, work);
                return work;
            }
        }

        async Task Read(RepositoryItem item, long generation, Task<IDisposable> acquired)
        {
            void Dequeue()
            {
                lock (_pending)
                    if (_pending.TryGetValue(item, out var current) && current.Generation == generation)
                        _pending.Remove(item);
            }
            try
            {
                using var slot = await acquired;
                Dequeue();
                if (generation != item.Generation || !IsTrusted(item)) return;
                var summary = await reader.SummaryAsync(item.Repository, token);
                token.ThrowIfCancellationRequested();
                if (generation == item.Generation && IsTrusted(item)) item.Apply(summary, _settings.Hosts);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
            {
                if (generation != item.Generation || token.IsCancellationRequested || !IsTrusted(item)) return;
                if (ex is DirectoryNotFoundException || ex is Win32Exception && !Directory.Exists(item.Path)) MarkMissing(item);
                else item.Problem = "Cannot read status";
                item.ProblemDetail = ex is RepositoryRefusedException ? ex.Message : (ex as GitException)?.Detail;
            }
            finally
            {
                Dequeue();
            }
        }
    }

    // Had a repository when it was trusted, and has none now.
    private static bool IsGone(RepositoryItem item) => item.Target != null
        && !RepositoryScanner.IsRepository(item.Path) && !RepositoryInspector.IsBare(item.Path);

    // Why Git must not run in a repository now, or null when it may. Looks at files only.
    public string? RefusalOf(RepositoryItem item) =>
        IsGone(item) ? Directory.Exists(item.Path) ? "Not a repository any more." : "Folder not found."
        : !item.FromFolder && HasMoved(item) ? "This folder now leads to a different repository. Open it to review it again."
        : !IsTrusted(item) ? "Not trusted. Open it to review it first." : null;

    private static void MarkMissing(RepositoryItem item)
    {
        item.Problem = Directory.Exists(item.Path) ? "Not a repository" : "Folder not found";
        item.IsMissing = true;
    }

    private async void Change(AppSettings settings)
    {
        if (settings == _settings) return;
        _settings = settings;
        foreach (var item in Repositories) item.Describe(settings.Hosts);
        SettingsChanged?.Invoke();
        if (_settingsStore == null) return;
        try
        {
            await _settingsStore.SaveAsync(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveFailed?.Invoke();
        }
    }

    private async void Save()
    {
        if (_store == null) return;
        try
        {
            await _store.SaveAsync(new()
            {
                Repositories = Repositories.Select(r => new SavedRepository(r.Path, r.IsPinned, r.LastUsed, r.FromFolder, r.Target,
                    r.Group, r.CheckedAt, r.DisplayName)).ToArray(),
                Folders = Folders.ToArray(),
                Excluded = _excluded.ToArray(),
                OpenTabs = OpenTabs,
                ActiveTab = ActiveTab
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveFailed?.Invoke();
        }
    }
}
