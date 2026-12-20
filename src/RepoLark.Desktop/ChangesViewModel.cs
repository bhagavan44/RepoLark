using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal sealed partial class ChangesViewModel : ObservableObject
{
    private IReadOnlyList<FileChange> _files = [];

    public IReadOnlyList<string> States { get; private init; } = ["All changes", "Staged", "Unstaged", "Untracked", "Conflicts"];

    public bool HasFiles => _files.Count > 0;

    public string FileCount => VisibleFiles.Count == _files.Count
        ? _files.Count == 1 ? "1 file" : $"{_files.Count} files"
        : $"{VisibleFiles.Count} of {_files.Count} files";

    public static ChangesViewModel ForCommit(IReadOnlyList<FileChange> files)
    {
        var model = new ChangesViewModel
        {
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
    public partial IReadOnlyList<FileChange> VisibleFiles { get; private set; } = [];

    [ObservableProperty]
    public partial bool NoMatches { get; private set; }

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

    partial void OnQueryChanged(string? value) => ApplyFilter();
    partial void OnStateChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var query = Query;
        VisibleFiles = State == States[0] && string.IsNullOrEmpty(query)
            ? _files
            : _files.Where(file => MatchesState(file) && (string.IsNullOrEmpty(query) ||
                file.Path.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                file.OriginalPath?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)).ToArray();
        NoMatches = _files.Count > 0 && VisibleFiles.Count == 0;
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
