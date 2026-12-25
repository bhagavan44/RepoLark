using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One row of a list of changed files. In the working list a row stands for the whole file, and its check box shows
// how much of it is in the index. In a commit's list Staged picks which side Git's codes are read from.
internal sealed record ChangeEntry(FileChange File, bool Staged)
{
    public bool Working { get; init; }
    public string Action => !Working ? Staged ? File.StagedAction : File.UnstagedAction
        // What the file is against the last commit: a new or renamed file stays one when it is edited again.
        : File.Staged && File.UnstagedAction != "Deleted" ? File.StagedAction : File.UnstagedAction;
    public bool IsConflict => !Staged && File.Conflict;
    public bool IsAdded => !IsConflict && Action is "Added" or "New" or "Copied";
    public bool IsRemoved => IsConflict || Action == "Deleted";
    public bool IsRenamed => !IsConflict && Action == "Renamed";
    public bool IsModified => !IsAdded && !IsRemoved && !IsRenamed;

    // Ticked when all of the file is staged, a dash when part of it is.
    public bool? Checked => !File.Staged ? false : File.Unstaged ? null : true;
    public bool CanStage => (File.Unstaged || File.Untracked) && StageBlock(File) == null;
    public bool CanCheck => File.Staged || CanStage;
    // Why the file cannot be staged here, or null when it can.
    public string? Blocked => File.Staged ? null : StageBlock(File);
    public string StashName => $"{File.Path}, {Action}, {File.State}";
    public string CheckName => $"{(Checked == true ? "Unstage" : "Stage")} {File.DisplayPath}";

    public static string? StageBlock(FileChange file) =>
        file.Conflict ? "Resolve the conflict, then stage the file with Git"
        : file.Untracked && file.Path.EndsWith('/') ? "This folder is another repository"
        : null;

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
    public string Description => $"{Kind}: {File.DisplayPath}" +
        (Working ? Checked == true ? ", staged" : Checked == null ? ", partly staged" : "" : "");
    // In a tree the folder lines say where a file is, so the row only adds where it was renamed from.
    public bool InTree { get; init; }
    public int Depth { get; init; }
    public Thickness Indent => new(Depth * FolderRow.Step, 0, 0, 0);
    public string Folder => InTree ? File.OriginalPath == null ? "" : $"(from {File.OriginalPath})"
        : File.OriginalPath == null ? File.PathContext.TrimEnd('/') : File.PathContext;
}

internal sealed partial class WorkingChangesViewModel : ObservableObject
{
    private readonly HashSet<string> _closed = [];
    private IReadOnlyList<FileChange> _files = [];
    private bool _detached;
    private int _allStaged;
    private bool _conflicts;

    // Shows the files under their folders instead of as a flat list.
    [ObservableProperty]
    public partial bool AsTree { get; set; }

    [ObservableProperty]
    public partial FileRows Rows { get; private set; } = [];

    [ObservableProperty]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial bool ShowUntracked { get; set; } = true;

    // The files the list shows, also those inside closed folders.
    [ObservableProperty]
    public partial IReadOnlyList<ChangeEntry> Files { get; private set; } = [];

    // "2 of 5 files staged", above the list.
    [ObservableProperty]
    public partial string Header { get; private set; } = "";

    // Ticked when everything listed is staged, a dash when part of it is.
    [ObservableProperty]
    public partial bool? AllChecked { get; private set; } = false;

    // Empty text means the list has rows, so the placeholder stays hidden.
    [ObservableProperty]
    public partial string Empty { get; private set; } = "";

    [ObservableProperty]
    public partial string CommitText { get; private set; } = "";

    // The commit draft. It stays until the commit succeeds.
    [ObservableProperty]
    public partial string? Summary { get; set; }

    [ObservableProperty]
    public partial string? Description { get; set; }

    // Whether titles start with a type, and which one the next commit takes.
    [ObservableProperty]
    public partial CommitTitles Titles { get; set; }

    [ObservableProperty]
    public partial string CommitType { get; set; } = CommitMessage.Types[0];

    public bool ShowType => Titles == CommitTitles.Conventional && !Amending;
    private string? Type => ShowType ? CommitType : null;

    // Characters left before the title gets cut off in logs.
    public int Left => Amending ? CommitMessage.Left(null, AmendSummary) : CommitMessage.Left(Type, Summary);
    public bool TooLong => Left < 0;

    // Whether the branch can be pushed after a commit, and what that would do or why it cannot.
    [ObservableProperty]
    public partial (bool Allowed, string? Tip) Push { get; set; }

    [ObservableProperty]
    public partial bool CanCommitAndPush { get; private set; }

    public string? PushTip => Amending ? "Amend first, then push" : Push.Tip;

    // Set once the repository has something to write with.
    [ObservableProperty]
    public partial bool CanWrite { get; set; }

    // A write or a full read is running, so another cannot start.
    [ObservableProperty]
    public partial bool Busy { get; set; }

    [ObservableProperty]
    public partial bool CanCheckAll { get; private set; }

    [ObservableProperty]
    public partial bool CanCommit { get; private set; }

    // What the header box does. It only ever moves the files listed, and says so when some are hidden.
    [ObservableProperty]
    public partial string CheckAllText { get; private set; } = "Stage all";

    // Why the commit button is off, or how to press it.
    [ObservableProperty]
    public partial string CommitNote { get; private set; } = "";

    public bool Filtered => !string.IsNullOrEmpty(Query);

    // The shortcut as this system writes it.
    public string CommitShortcut { get; set; } = "Ctrl+Enter";

    // Only the listed files, so a filter never stages what it hides.
    public IReadOnlyList<FileChange> Stageable => Files.Where(e => e.CanStage).Select(e => e.File).ToArray();
    public IReadOnlyList<FileChange> Unstageable => Files.Where(e => e.File.Staged).Select(e => e.File).ToArray();

    // Whether the header box would take everything out of the index rather than put the rest in.
    public bool AllWouldUnstage => AllChecked == true || Stageable.Count == 0;

    public string Message => CommitMessage.Build(Type, Summary!, Description);

    public int StagedCount => _allStaged;

    public void Update(IReadOnlyList<FileChange> files, bool reset, bool detached = false)
    {
        if (reset)
        {
            CommitType = CommitMessage.Types[0];
            _closed.Clear();
            Clear();
            ClearDraft();
            StopAmending();
        }
        _files = files;
        _detached = detached;
        ApplyFilter();
    }

    public void ClearDraft() => Summary = Description = null;

    partial void OnSummaryChanged(string? value)
    {
        CountTitle();
        UpdateActions();
    }

    partial void OnCommitTypeChanged(string value) => CountTitle();

    partial void OnTitlesChanged(CommitTitles value)
    {
        OnPropertyChanged(nameof(ShowType));
        CountTitle();
    }

    private void CountTitle()
    {
        OnPropertyChanged(nameof(Left));
        OnPropertyChanged(nameof(TooLong));
    }

    partial void OnPushChanged((bool Allowed, string? Tip) value)
    {
        OnPropertyChanged(nameof(PushTip));
        UpdateActions();
    }
    partial void OnCanWriteChanged(bool value) => AmendStateChanged();
    partial void OnBusyChanged(bool value) => UpdateActions();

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
        var hidden = ShowUntracked ? 0 : _files.Count(f => f.Untracked);
        Files = _files.Where(f => (ShowUntracked || !f.Untracked) && Matches(f))
            .Select(f => new ChangeEntry(f, false) { Working = true }).ToArray();
        // A search shows every match, whatever folders were closed, and leaves them closed for later.
        Rows = FileRows.Create(Files, AsTree, string.IsNullOrEmpty(Query) ? _closed : new HashSet<string>());

        var shown = Files.Count < _files.Count;
        var staged = Files.Count(e => e.File.Staged);
        Header = _files.Count == 0 ? "No changes" : shown ? $"{staged} of {Files.Count} shown files staged"
            : $"{staged} of {Files.Count} {(Files.Count == 1 ? "file" : "files")} staged";
        AllChecked = Files.Count > 0 && Files.All(e => e.Checked == true) ? true : staged == 0 ? false : null;
        Empty = Files.Count > 0 ? "" : _files.Count == 0 ? "No local changes."
            : hidden == _files.Count ? "Untracked files are hidden." : "No files match the filter.";

        // A commit takes every staged file, including those the filter hides.
        _allStaged = _files.Count(f => f.Staged);
        _conflicts = _files.Any(f => f.Conflict);
        CheckAllText = (AllWouldUnstage ? "Unstage " : "Stage ") + (shown ? "shown files" : "all");
        UpdateActions();
    }

    [ObservableProperty]
    public partial string? CommitTarget { get; set; }

    partial void OnCommitTargetChanged(string? value) => UpdateActions();

    private void UpdateActions()
    {
        var ready = CanWrite && !Busy;
        CommitText = CommitTarget == null ? "Refresh to confirm branch"
            : _allStaged == 0 ? "Stage files to commit"
            : string.IsNullOrWhiteSpace(Summary) ? "Add a summary"
            : $"Commit {_allStaged:N0} {(_allStaged == 1 ? "file" : "files")} to {CommitTarget}";
        CanCheckAll = ready && (Stageable.Count > 0 || Unstageable.Count > 0);
        CanCommit = ready && CommitTarget != null && _allStaged > 0 && !_conflicts && !string.IsNullOrWhiteSpace(Summary);
        CommitNote = !CanWrite || CommitTarget == null ? ""
            : _conflicts ? "Resolve conflicts first"
            : _allStaged == 0 ? ""
            : _detached ? "HEAD is detached"
            : string.IsNullOrWhiteSpace(Summary) ? ""
            : $"{CommitShortcut} to commit";
        CanCommitAndPush = CanCommit && Push.Allowed;
        UpdateAmendActions();
    }
}
