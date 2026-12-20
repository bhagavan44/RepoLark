using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal sealed partial class HistoryViewModel(string? head) : ObservableObject
{
    private readonly CommitGraph _graph = new();
    private IReadOnlyDictionary<string, string>? _labels;
    public ObservableCollection<GraphRow> Rows { get; } = [];
    public IReadOnlyList<string> Kinds { get; } = ["All commits", "Merges", "Non-merges"];

    [ObservableProperty]
    public partial string Kind { get; set; } = "All commits";

    [ObservableProperty]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<GraphRow> VisibleRows { get; private set; } = [];

    [ObservableProperty]
    public partial bool ShowGraph { get; private set; } = true;

    [ObservableProperty]
    public partial bool NoMatches { get; private set; }

    public string NoMatchesText => HasMore
        ? "No loaded commits match. Load more or clear filters."
        : "No commits match. Clear filters to see all commits.";

    [RelayCommand]
    private void Clear()
    {
        Query = null;
        Kind = Kinds[0];
    }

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
        NoMatches = Rows.Count > 0 && VisibleRows.Count == 0;
        Summary = !ShowGraph ? $"{VisibleRows.Count:N0} of {Rows.Count:N0} loaded"
            : Rows.Count == 1 ? "1 commit" : $"{Rows.Count:N0} commits";
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoMatchesText))]
    public partial bool HasMore { get; set; } = head != null;

    [ObservableProperty]
    public partial string Summary { get; set; } = head == null ? "No commits yet" : "Commit history";

    [ObservableProperty]
    public partial double GraphWidth { get; set; } = 48;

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
            GraphWidth = Math.Max(GraphWidth, (row.Targets.Append(row.Lane).Max() + 1) * GraphCell.Spacing + 12);
            Rows.Add(row);
        }
        HasMore = page.HasMore;
        ApplyFilter();
    }
}
