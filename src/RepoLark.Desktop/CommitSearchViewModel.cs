using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// A commit that matched. The note says what happened to the file, or why the row needs care.
internal sealed record SearchRow(HistoryRow Row, string? Note)
{
    public string Automation => Note == null ? Row.Automation : $"{Row.Automation}, {Note}";

    public static SearchRow Create(HistoryMatch match, HistoryRow row, bool byPath) => new(row, match switch
    {
        // Git cannot tell what is new in the first commit of a shallow clone.
        { AtBoundary: true, File: { } file } => $"Oldest commit here · {file.Path} may be older",
        { AtBoundary: true } when byPath => "Oldest commit here · it lists every file as new",
        { File: null } => null,
        { File: { } file, Commit.Parents.Length: > 1 } => $"Merge, differs from every parent · {file.Path}",
        { File: { } file } => file.Code[0] switch
        {
            'A' => $"Added {file.Path}",
            // Following starts from this name, so a rename to another one also ends here.
            'D' => $"Deleted or renamed {file.Path}",
            'R' => $"Renamed from {file.OriginalPath} to {file.Path}",
            'C' => $"Copied from {file.OriginalPath} to {file.Path}",
            _ => file.Path
        }
    });
}

internal delegate Task<HistorySearchPage> ReadSearch(HistoryQuery query, int start, CancellationToken token);

// Results from the whole history, or the history of one file. Only the newest search may change what is shown.
internal sealed partial class CommitSearchViewModel(ReadSearch read, Func<Commit, HistoryRow> describe, string head,
    CancellationToken lifetime) : ObservableObject
{
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private CancellationTokenSource? _reading;
    private HistoryQuery? _query;
    private int? _next;
    // Where HEAD was last seen, for the next search.
    private string _head = head;

    public HistorySearchForm Form { get; init; } = new();

    // The file to follow through its renames. Null searches for what the form says.
    public string? File { get; init; }
    public bool IsFile => File != null;

    public ObservableCollection<SearchRow> Rows { get; } = [];

    // The rows are about to go, along with the commit that was opened from one.
    public event Action? Restarted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoMatches), nameof(CanLoadMore))]
    public partial bool Searching { get; private set; }

    // The first page has arrived.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoMatches), nameof(CanLoadMore))]
    public partial bool Done { get; private set; }

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    [ObservableProperty]
    public partial string Criteria { get; private set; } = "";

    [ObservableProperty]
    public partial bool Shallow { get; private set; }

    // HEAD moved since the search, so another page would not belong to the rows above it.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore), nameof(Notice))]
    public partial bool Moved { get; private set; }

    // The first page never came, because of an error or because the user stopped it.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice))]
    public partial bool Stopped { get; private set; }

    // Why it takes another search to go on.
    public string? Notice => Moved ? "The branch has moved since this search." : Stopped ? "The search did not finish." : null;

    [ObservableProperty]
    public partial Exception? Failure { get; private set; }

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    public bool NoMatches => Done && !Searching && Rows.Count == 0;
    public string NoMatchesText => IsFile ? "No commits changed this file under this name."
        : "No commits match. Try other words or fewer filters.";
    public bool CanLoadMore => _next != null && !Searching && !Moved;

    // Starts again from where HEAD is now. What the last search still reads is dropped.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SearchAsync()
    {
        var query = IsFile ? new HistoryQuery([_head]) { Path = File, Follow = true } : Form.Build([_head]);
        if (query == null)
        {
            Problem = Form.Problem;
            return;
        }
        Restarted?.Invoke();
        Rows.Clear();
        _ids.Clear();
        _next = null;
        _query = query;
        Done = Moved = Stopped = Shallow = false;
        Summary = "";
        Criteria = IsFile ? "Follows this file through its renames. A merge is listed only when its result differs from every parent."
            : Form.Describe();
        await ReadAsync(query, 0);
    }

    [RelayCommand]
    private async Task MoreAsync()
    {
        if (CanLoadMore) await ReadAsync(_query!, _next!.Value);
    }

    [RelayCommand]
    public void Cancel() => _reading?.Cancel();

    // Rows that are shown stay. They are right for the tips they were read from.
    public void NoteHead(string? now)
    {
        if (now == null || now == _head) return;
        _head = now;
        if (_query == null) return;
        Moved = true;
        // A page of the old search would arrive after the notice.
        Cancel();
    }

    private async Task ReadAsync(HistoryQuery query, int start)
    {
        _reading?.Cancel();
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _reading = reading;
        // Git can finish just as it is canceled, so a page counts only while its search is still the newest.
        bool Current() => _reading == reading && !reading.IsCancellationRequested;
        Searching = true;
        Problem = null;
        Failure = null;
        try
        {
            var page = await read(query, start, reading.Token);
            if (!Current()) return;
            if (page.MovedTo is { } moved && start == 0)
            {
                // Nothing is shown yet, so the search can simply begin at the new HEAD.
                _head = moved;
                _query = query = query with { Tips = [moved] };
                page = await read(query, 0, reading.Token);
                if (!Current()) return;
            }
            if (page.MovedTo is { } now)
            {
                _head = now;
                Moved = true;
                return;
            }
            foreach (var match in page.Matches)
                // A commit found by its ID can match by its message as well.
                if (_ids.Add(match.Commit.Id)) Rows.Add(SearchRow.Create(match, describe(match.Commit), query.Path != null));
            _next = page.Next;
            Shallow = page.Shallow;
            Done = true;
            Summary = (_next != null ? "First " : "") + (Rows.Count == 1 ? "1 commit" : $"{Rows.Count:N0} commits");
        }
        catch (OperationCanceledException)
        {
            if (_reading == reading) Stopped = !Done;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            if (!Current()) return;
            Stopped = !Done;
            Failure = ex;
            Problem = ex is RepositoryRefusedException ? ex.Message : "Cannot read the history.";
        }
        finally
        {
            if (_reading == reading)
            {
                _reading = null;
                Searching = false;
            }
        }
    }
}
