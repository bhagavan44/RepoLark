using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal sealed partial class HistoryViewModel(string? head) : ObservableObject
{
    private readonly CommitGraph _graph = new();
    private IReadOnlyDictionary<string, string>? _labels;
    public ObservableCollection<GraphRow> Rows { get; } = [];

    [ObservableProperty]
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
        Summary = Rows.Count == 1 ? "1 commit" : $"{Rows.Count:N0} commits";
    }
}
