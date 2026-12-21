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
    public DateTimeOffset LastUsed { get; set; }

    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    // Null until the first successful read. A failed read keeps the last status and sets Problem.
    [ObservableProperty]
    public partial RepositoryStatus? Status { get; set; }

    [ObservableProperty]
    public partial string? Remote { get; private set; }

    [ObservableProperty]
    public partial DateTimeOffset? LastCommit { get; private set; }

    [ObservableProperty]
    public partial string? Problem { get; set; }

    public void Apply(RepositorySummary summary)
    {
        Status = summary.Status;
        Remote = RemoteHost.Describe(summary.RemoteHost);
        LastCommit = summary.LastCommit;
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
    private ThemePreference _theme;

    public AppState(IWorkspaceStore? store = null)
    {
        _store = store;
        var saved = store?.Load() ?? new();
        _theme = saved.Theme;
        Repositories = new(saved.Repositories.Select(r => new RepositoryItem(r.Path) { IsPinned = r.Pinned, LastUsed = r.LastUsed }));
    }

    // Every repository here was trusted by the user, so Git may run in it.
    public ObservableCollection<RepositoryItem> Repositories { get; }

    public event Action? SaveFailed;

    public ThemePreference Theme
    {
        get => _theme;
        set
        {
            if (_theme == value) return;
            _theme = value;
            Save();
        }
    }

    // Call only after the user has trusted the folder and Git could read it.
    public void Remember(Repository repository, RepositoryStatus status)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repository.RootPath));
        var item = Repositories.FirstOrDefault(r => string.Equals(r.Path, path, PathComparison));
        if (item == null) Repositories.Add(item = new(path));
        item.Status = status;
        item.Problem = null;
        item.LastUsed = DateTimeOffset.UtcNow;
        Save();
    }

    // Reads local state only. It never contacts a remote.
    public async Task RefreshAsync(IRepositoryReader reader, CancellationToken token)
    {
        using var slots = new SemaphoreSlim(ParallelReads);
        await Task.WhenAll(Repositories.ToArray().Select(async item =>
        {
            await slots.WaitAsync(token);
            try
            {
                item.Apply(await reader.SummaryAsync(item.Repository, token));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
            {
                item.Problem = ex is DirectoryNotFoundException ? "Folder not found" : "Cannot read status";
            }
            finally
            {
                slots.Release();
            }
        }));
    }

    private async void Save()
    {
        if (_store == null) return;
        try
        {
            await _store.SaveAsync(new()
            {
                Theme = _theme,
                Repositories = Repositories.Select(r => new SavedRepository(r.Path, r.IsPinned, r.LastUsed)).ToArray()
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveFailed?.Invoke();
        }
    }
}
