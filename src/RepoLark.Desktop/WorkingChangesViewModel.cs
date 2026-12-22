using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One row in the Staged or Unstaged list. A file edited after staging has a row in each list.
internal sealed record ChangeEntry(FileChange File, bool Staged)
{
    public string Action => Staged ? File.StagedAction : File.UnstagedAction;
    public bool IsConflict => !Staged && File.Conflict;
    public bool IsAdded => !IsConflict && Action is "Added" or "New" or "Copied";
    public bool IsRemoved => IsConflict || Action == "Deleted";
    public bool IsRenamed => !IsConflict && Action == "Renamed";
    public bool IsModified => !IsAdded && !IsRemoved && !IsRenamed;

    // A letter keeps status readable without color.
    public string Badge => IsConflict ? "!" : File.Untracked ? "U" : Action switch
    {
        "Added" or "Copied" => "A",
        "Deleted" => "D",
        "Renamed" => "R",
        "Type changed" => "T",
        _ => "M"
    };

    public string Kind => IsConflict ? "Conflict" : Action;
    public string Description => $"{Kind}: {File.DisplayPath}";
    // In a tree the folder lines say where a file is, so the row only adds where it was renamed from.
    public bool InTree { get; init; }
    public int Depth { get; init; }
    public Thickness Indent => new(Depth * FolderRow.Step, 0, 0, 0);
    public string Folder => InTree ? File.OriginalPath == null ? "" : $"(from {File.OriginalPath})"
        : File.OriginalPath == null ? File.PathContext.TrimEnd('/') : File.PathContext;
}

internal sealed partial class WorkingChangesViewModel : ObservableObject
{
    private readonly HashSet<string> _closedStaged = [];
    private readonly HashSet<string> _closedUnstaged = [];
    private IReadOnlyList<FileChange> _files = [];
    private string? _branch;

    // Shows the files under their folders instead of as a flat list.
    [ObservableProperty]
    public partial bool AsTree { get; set; }

    [ObservableProperty]
    public partial FileRows UnstagedRows { get; private set; } = [];

    [ObservableProperty]
    public partial FileRows StagedRows { get; private set; } = [];

    [ObservableProperty]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial bool ShowUntracked { get; set; } = true;

    [ObservableProperty]
    public partial IReadOnlyList<ChangeEntry> Unstaged { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ChangeEntry> Staged { get; private set; } = [];

    [ObservableProperty]
    public partial string UnstagedCount { get; private set; } = "";

    [ObservableProperty]
    public partial string StagedCount { get; private set; } = "";

    [ObservableProperty]
    public partial string UnstagedEmpty { get; private set; } = "";

    [ObservableProperty]
    public partial string StagedEmpty { get; private set; } = "";

    [ObservableProperty]
    public partial string CommitText { get; private set; } = "";

    public bool Filtered => !string.IsNullOrEmpty(Query);

    // The branch is null while HEAD is detached and before the first commit.
    public void Update(IReadOnlyList<FileChange> files, string? branch, bool reset)
    {
        if (reset)
        {
            _closedStaged.Clear();
            _closedUnstaged.Clear();
            Clear();
        }
        _files = files;
        _branch = branch;
        ApplyFilter();
    }

    [RelayCommand]
    private void Clear() => Query = null;

    partial void OnQueryChanged(string? value)
    {
        OnPropertyChanged(nameof(Filtered));
        ApplyFilter();
    }

    partial void OnShowUntrackedChanged(bool value) => ApplyFilter();
    partial void OnAsTreeChanged(bool value) => ApplyFilter();

    private bool Matches(FileChange file) => string.IsNullOrEmpty(Query) ||
        file.Path.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
        file.OriginalPath?.Contains(Query, StringComparison.OrdinalIgnoreCase) == true;

    private void ApplyFilter()
    {
        // Untracked files and conflicts have nothing in the index, so they belong with unstaged work.
        bool InUnstaged(FileChange f) => f.Unstaged || f.Conflict || f.Untracked;
        var allUnstaged = _files.Where(InUnstaged).ToArray();
        var allStaged = _files.Where(f => f.Staged).ToArray();
        var hidden = ShowUntracked ? 0 : allUnstaged.Count(f => f.Untracked);

        Unstaged = allUnstaged.Where(f => (ShowUntracked || !f.Untracked) && Matches(f))
            .Select(f => new ChangeEntry(f, false)).ToArray();
        Staged = allStaged.Where(Matches).Select(f => new ChangeEntry(f, true)).ToArray();
        // A search shows every match, whatever folders were closed, and leaves them closed for later.
        var searching = !string.IsNullOrEmpty(Query);
        UnstagedRows = FileRows.Create(Unstaged, AsTree, searching ? new HashSet<string>() : _closedUnstaged);
        StagedRows = FileRows.Create(Staged, AsTree, searching ? new HashSet<string>() : _closedStaged);
        UnstagedCount = Count(Unstaged.Count, allUnstaged.Length - hidden);
        StagedCount = Count(Staged.Count, allStaged.Length);
        UnstagedEmpty = Empty(Unstaged.Count, allUnstaged.Length - hidden, "No unstaged changes.");
        StagedEmpty = Empty(Staged.Count, allStaged.Length, "Nothing staged yet.");
        // A commit takes every staged file, including those the filter hides.
        CommitText = allStaged.Length == 0 ? "Stage files to commit" :
            $"Commit {allStaged.Length:N0} {(allStaged.Length == 1 ? "file" : "files")}{(_branch == null ? "" : $" to {_branch}")}";
    }

    private static string Count(int shown, int total) => shown == total ? $"{total}" : $"{shown} of {total}";

    // Empty text means the list has rows, so the placeholder stays hidden.
    private static string Empty(int shown, int total, string none) =>
        shown > 0 ? "" : total == 0 ? none : "No files match the filter.";
}
