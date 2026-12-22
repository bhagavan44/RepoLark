using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One known repository. The tab strip, sidebar and home table all show this.
internal sealed partial class RepositoryItem(string path) : ObservableObject
{
    public Repository Repository { get; } = new(path);
    public string Name => Repository.Name;
    public string Path => Repository.RootPath;

    [ObservableProperty]
    public partial DateTimeOffset LastUsed { get; set; }

    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    // True while the repository's tab is the active one.
    [ObservableProperty]
    public partial bool IsActive { get; set; }

    // True while the repository has a tab, active or not.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenText), nameof(OpenDescription))]
    public partial bool IsOpen { get; set; }

    // Null until the first successful read. A failed read keeps the last status and sets Problem.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(IsDirty), nameof(ChangesText), nameof(SyncText), nameof(Description),
        nameof(Branch), nameof(IsClean), nameof(FilesText), nameof(AheadText), nameof(BehindText), nameof(SyncNote), nameof(SyncState))]
    [NotifyPropertyChangedFor(nameof(RemoteState), nameof(IsRemoteFailed), nameof(IsDiverged), nameof(IsRemoteQuiet),
        nameof(IsRemoteWaiting), nameof(HasProblem))]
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

    partial void OnProblemChanged(string? value) => ProblemDetail = null;

    public string Subtitle => Status?.Branch ?? Problem ?? "";
    public bool IsDirty => Status?.Files.Count > 0;
    public string ChangesText => IsDirty ? $"{Status!.Files.Count:N0} changed" : "";
    public string AheadText => Status?.Ahead > 0 ? $"↑{Status.Ahead}" : "";
    public string BehindText => Status?.Behind > 0 ? $"↓{Status.Behind}" : "";
    public string SyncText => JoinFilled(" ", AheadText, BehindText);

    // The home table has a column for each of these and says so when there is nothing to do.
    public string Branch => Status?.Branch ?? "";
    public bool IsClean => Status?.Files.Count == 0;
    public string FilesText => Status?.Files.Count switch { null => "", 0 => "None", 1 => "1 file", var count => $"{count:N0} files" };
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

    // The folder that holds the repository, with the home folder shortened.
    public string Folder
    {
        get
        {
            var parent = System.IO.Path.GetDirectoryName(Path) ?? Path;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var inside = home.Length > 0 && (parent + System.IO.Path.DirectorySeparatorChar)
                .StartsWith(home + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            return inside ? "~" + parent[home.Length..].Replace('\\', '/') : parent;
        }
    }

    // For the status bar: the arrows, or why there are none.
    public string SyncState => SyncText.Length > 0 ? SyncText : SyncNote;
    public string LastCommitAge => LastCommit == null ? "" : RelativeTime.Format(LastCommit, DateTimeOffset.Now) ?? LastCommitTime!;
    public string? LastCommitTime => LastCommit?.LocalDateTime.ToString("f");
    public string OpenText => IsOpen ? "Go to tab" : "Open in tab";
    public string OpenDescription => $"{OpenText}, {Name}";

    // The age grows while the time it comes from stays the same.
    public void UpdateAge() => OnPropertyChanged(nameof(LastCommitAge));

    // Read aloud for a row, where the arrows would mean little.
    public string Description => JoinFilled(", ", Name, Subtitle, ChangesText,
        Status?.Ahead > 0 ? $"{Status.Ahead} ahead" : "", Status?.Behind > 0 ? $"{Status.Behind} behind" : "");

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
    }
}

// What RepoLark remembers between launches. It is the only writer of the saved state.
internal sealed class AppState
{
    private const int ParallelReads = 4;
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private readonly IWorkspaceStore? _store;
    private readonly ISettingsStore? _settingsStore;
    private AppSettings _settings;

    public AppState(IWorkspaceStore? store = null, ISettingsStore? settings = null)
    {
        _store = store;
        _settingsStore = settings;
        // Settings first: reading them moves them out of the workspace file before anything saves it.
        _settings = settings?.Load() ?? new();
        var saved = store?.Load() ?? new();
        Repositories = new(saved.Repositories.Select(r => new RepositoryItem(r.Path) { IsPinned = r.Pinned, LastUsed = r.LastUsed }));
        OpenTabs = saved.OpenTabs;
        ActiveTab = saved.ActiveTab;
    }

    // Every repository here was trusted by the user, so Git may run in it.
    public ObservableCollection<RepositoryItem> Repositories { get; }

    public IReadOnlyList<string> OpenTabs { get; private set; }
    public string? ActiveTab { get; private set; }

    public event Action? SaveFailed;

    public AppSettings Settings
    {
        get => _settings;
        set => Change(value);
    }

    public event Action? SettingsChanged;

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

    public bool IsTrusted(RepositoryItem item) => Repositories.Contains(item);

    public static bool SamePath(string a, string b) => string.Equals(a, b, PathComparison);

    // Returns the known repository for a folder, or a new one that is not saved or trusted yet.
    public RepositoryItem Get(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Repositories.FirstOrDefault(r => SamePath(r.Path, path)) ?? new(path) { Problem = "Not trusted" };
    }

    // Call only after the user has trusted the folder and Git could read it.
    public void Remember(RepositoryItem item, RepositoryStatus status)
    {
        if (!IsTrusted(item)) Repositories.Add(item);
        item.Status = status;
        item.Problem = null;
        item.LastUsed = DateTimeOffset.UtcNow;
        Save();
    }

    public void TogglePin(RepositoryItem item)
    {
        item.IsPinned = !item.IsPinned;
        Save();
    }

    // Puts back a repository that was forgotten a moment ago.
    public void Restore(RepositoryItem item)
    {
        if (IsTrusted(item)) return;
        Repositories.Add(item);
        Save();
    }

    // The folder stays on disk. Opening it again asks for trust.
    public void Forget(RepositoryItem item)
    {
        if (Repositories.Remove(item)) Save();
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
        using var slots = new SemaphoreSlim(ParallelReads);
        await Task.WhenAll(items.ToArray().Select(async item =>
        {
            await slots.WaitAsync(token);
            try
            {
                item.Apply(await reader.SummaryAsync(item.Repository, token), _settings.Hosts);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
            {
                item.Problem = ex is DirectoryNotFoundException ? "Folder not found" : "Cannot read status";
                item.ProblemDetail = (ex as GitException)?.Detail;
            }
            finally
            {
                slots.Release();
            }
        }));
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
                Repositories = Repositories.Select(r => new SavedRepository(r.Path, r.IsPinned, r.LastUsed)).ToArray(),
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
