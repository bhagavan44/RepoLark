using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal sealed partial class HistoryViewModel(string? head, string? branch = null) : ObservableObject
{
    // Leaves room for the message when many branches run side by side.
    private const int MaxLanesWidth = 8 * GraphCell.Spacing;
    private readonly CommitGraph _graph = new();
    private int _lanes = 1;
    private IReadOnlyDictionary<string, string>? _labels;
    public ObservableCollection<HistoryRow> Rows { get; } = [];
    public IReadOnlyList<string> Kinds { get; } = ["All commits", "Merges", "Non-merges"];

    [ObservableProperty]
    public partial string Kind { get; set; } = "All commits";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSearchAll))]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<HistoryRow> VisibleRows { get; private set; } = [];

    [ObservableProperty]
    public partial bool ShowGraph { get; private set; } = true;

    [ObservableProperty]
    public partial bool NoMatches { get; private set; }

    // False until the first page arrives, and in a repository without commits.
    [ObservableProperty]
    public partial bool HasRows { get; private set; }

    public string? Head => head;

    // Another list of commits lies over this one, which keeps its rows, filters and place.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTools))]
    public partial bool Covered { get; set; }

    public bool ShowTools => !IsEmpty && !Covered;

    // Whether there is text to search every commit for.
    public bool CanSearchAll => !string.IsNullOrWhiteSpace(Query);

    // The row of a commit from another list, with the labels known here. Leaving commits out would give a graph
    // lines between commits that are not related, so it has none.
    public HistoryRow Unlinked(Commit commit) => HistoryRow.Create(new(_labels?.TryGetValue(commit.Id, out var labels) == true
        ? commit with { Labels = labels } : commit, 0, -1, [], []), head, branch);

    // The repository has no commits yet, so there is nothing to search.
    public bool IsEmpty => head == null;

    public string NoMatchesText => HasMore
        ? "No loaded commits match. Load more or clear filters."
        : "No commits match. Clear filters to see all commits.";

    [RelayCommand]
    private void Clear()
    {
        Query = null;
        Kind = Kinds[0];
    }

    [RelayCommand]
    private void ClearQuery() => Query = null;

    partial void OnQueryChanged(string? value) => ApplyFilter();
    partial void OnKindChanged(string value) => ApplyFilter();

    private bool MatchesKind(Commit commit) => Kind switch
    {
        "Merges" => commit.Parents.Length > 1,
        "Non-merges" => commit.Parents.Length <= 1,
        _ => true
    };

    private void ApplyFilter()
    {
        var query = Query?.Trim();
        ShowGraph = Kind == Kinds[0] && string.IsNullOrEmpty(query);
        VisibleRows = ShowGraph ? Rows : Rows.Where(row => MatchesKind(row.Commit) &&
            (string.IsNullOrEmpty(query) ||
            row.Commit.Subject.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Commit.Author.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Commit.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Commit.Labels.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        HasRows = Rows.Count > 0;
        NoMatches = Rows.Count > 0 && VisibleRows.Count == 0;
        Summary = !ShowGraph ? $"{VisibleRows.Count:N0} of {Rows.Count:N0} loaded"
            : Rows.Count == 1 ? "1 commit" : $"{Rows.Count:N0} commits";
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoMatchesText))]
    public partial bool HasMore { get; set; } = head != null;

    [ObservableProperty]
    public partial string Summary { get; set; } = head == null ? "No commits yet." : "";

    [ObservableProperty]
    public partial double GraphWidth { get; set; } = GraphCell.Spacing + 12;

    // Lanes move closer together once the graph reaches its widest.
    [ObservableProperty]
    public partial double LaneSpacing { get; private set; } = GraphCell.Spacing;

    public async Task LoadAsync(IRepositoryReader reader, Repository repository, CancellationToken token)
    {
        if (!HasMore || head == null) return;
        var page = await reader.HistoryAsync(repository, head, Rows.Count, token);
        token.ThrowIfCancellationRequested();
        _labels ??= page.LabelsById;
        foreach (var commit in page.Commits)
        {
            var row = _graph.Append(_labels?.TryGetValue(commit.Id, out var labels) == true
                ? commit with { Labels = labels } : commit);
            _lanes = Math.Max(_lanes, row.Targets.Append(row.Lane).Max() + 1);
            Rows.Add(HistoryRow.Create(row, head, branch));
        }
        GraphWidth = Math.Min(_lanes * GraphCell.Spacing, MaxLanesWidth) + 12;
        LaneSpacing = Math.Min(GraphCell.Spacing, (double)MaxLanesWidth / _lanes);
        HasMore = page.HasMore;
        ApplyFilter();
    }
}
