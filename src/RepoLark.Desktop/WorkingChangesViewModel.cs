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

    public string Description => $"{(IsConflict ? "Conflict" : Action)}: {File.DisplayPath}";
}

internal sealed partial class WorkingChangesViewModel : ObservableObject
{
    private IReadOnlyList<FileChange> _files = [];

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

    public bool Filtered => !string.IsNullOrEmpty(Query);

    public void Update(IReadOnlyList<FileChange> files, bool reset)
    {
        if (reset) Clear();
        _files = files;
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
        UnstagedCount = Count(Unstaged.Count, allUnstaged.Length - hidden);
        StagedCount = Count(Staged.Count, allStaged.Length);
        UnstagedEmpty = Empty(Unstaged.Count, allUnstaged.Length - hidden, "unstaged");
        StagedEmpty = Empty(Staged.Count, allStaged.Length, "staged");
    }

    private static string Count(int shown, int total) => shown == total ? $"{total}" : $"{shown} of {total}";

    // Empty text means the list has rows, so the placeholder stays hidden.
    private static string Empty(int shown, int total, string kind) =>
        shown > 0 ? "" : total == 0 ? $"No {kind} changes" : "No files match the filter";
}
