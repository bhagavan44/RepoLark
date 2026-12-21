using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal sealed partial class ChangesViewModel : ObservableObject
{
    private readonly HashSet<string> _closed = [];
    private IReadOnlyList<FileChange> _files = [];

    public IReadOnlyList<string> States { get; private init; } = ["All changes", "Staged", "Unstaged", "Untracked", "Conflicts"];

    public bool HasFiles => _files.Count > 0;

    public string FileCount => VisibleFiles.Count == _files.Count
        ? _files.Count == 1 ? "1 file" : $"{_files.Count} files"
        : $"{VisibleFiles.Count} of {_files.Count} files";

    public static ChangesViewModel ForCommit(IReadOnlyList<FileChange> files, bool asTree = false)
    {
        var model = new ChangesViewModel
        {
            AsTree = asTree,
            States = ["All changes", .. files.Select(file => file.Action).Distinct().Order(StringComparer.Ordinal)]
        };
        model.Update(files, reset: false);
        return model;
    }

    [ObservableProperty]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial string State { get; set; } = "All changes";

    [ObservableProperty]
    public partial IReadOnlyList<ChangeEntry> VisibleFiles { get; private set; } = [];

    [ObservableProperty]
    public partial bool NoMatches { get; private set; }

    // Shows the files under their folders instead of as a flat list.
    [ObservableProperty]
    public partial bool AsTree { get; set; }

    [ObservableProperty]
    public partial FileRows Rows { get; private set; } = [];

    [ObservableProperty]
    public partial bool Filtered { get; private set; }

    public void Update(IReadOnlyList<FileChange> files, bool reset)
    {
        if (reset) Clear();
        _files = files;
        ApplyFilter();
    }

    [RelayCommand]
    private void Clear()
    {
        Query = null;
        State = States[0];
    }

    [RelayCommand]
    private void ClearQuery() => Query = null;

    partial void OnQueryChanged(string? value) => ApplyFilter();
    partial void OnStateChanged(string value) => ApplyFilter();
    partial void OnAsTreeChanged(bool value) => ApplyFilter();

    private void ApplyFilter()
    {
        var query = Query;
        // Git reports the changes of a commit the way it reports staged ones.
        VisibleFiles = _files.Where(file => MatchesState(file) && (string.IsNullOrEmpty(query) ||
                file.Path.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                file.OriginalPath?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
            .Select(file => new ChangeEntry(file, Staged: true)).ToArray();
        Filtered = State != States[0] || !string.IsNullOrEmpty(query);
        NoMatches = _files.Count > 0 && VisibleFiles.Count == 0;
        // A search shows every match, whatever folders were closed.
        Rows = FileRows.Create(VisibleFiles, AsTree, string.IsNullOrEmpty(query) ? _closed : new HashSet<string>());
        OnPropertyChanged(nameof(FileCount));
        OnPropertyChanged(nameof(HasFiles));
    }

    private bool MatchesState(FileChange file) => State switch
    {
        "Staged" => file.Staged,
        "Unstaged" => file.Unstaged,
        "Untracked" => file.Code == "??",
        "Conflicts" => file.Conflict,
        "All changes" => true,
        _ => file.Action == State
    };
}
