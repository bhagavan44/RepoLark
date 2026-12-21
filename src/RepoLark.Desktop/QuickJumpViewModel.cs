using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One thing to jump to. Repository, Branch or Row says which.
internal sealed record JumpResult(string Title, string Detail, string Kind, Geometry Icon)
{
    public RepositoryItem? Repository { get; init; }
    public string? Branch { get; init; }
    public HistoryRow? Row { get; init; }
    public string Automation => $"{Kind}, {Title}, {Detail}";
}

// Searches what is already in memory: the known repositories, and the branches and loaded commits of the open tab.
internal sealed partial class QuickJumpViewModel : ObservableObject
{
    // A long list is no quicker than scrolling the view it comes from.
    private const int PerKind = 20;
    private readonly IReadOnlyList<RepositoryItem> _repositories;
    private readonly IReadOnlyList<JumpResult> _branches;
    private readonly IReadOnlyList<HistoryRow> _commits;

    public QuickJumpViewModel(IEnumerable<RepositoryItem> repositories, string? current = null, RepositoryRefs? refs = null,
        IEnumerable<HistoryRow>? commits = null)
    {
        _repositories = repositories.OrderByDescending(r => r.LastUsed).ToArray();
        _branches = refs == null ? [] :
        [
            .. refs.Branches.Select(b => new JumpResult(b, $"Branch in {current}", "Branch", Icons.Branch) { Branch = b }),
            .. refs.RemoteBranches.Select(r => $"{r.Remote}/{r.Name}")
                .Select(b => new JumpResult(b, $"Remote branch in {current}", "Remote", Icons.Remote) { Branch = b })
        ];
        _commits = commits?.ToArray() ?? [];
        Rebuild();
    }

    [ObservableProperty]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<JumpResult> Results { get; private set; } = [];

    [ObservableProperty]
    public partial JumpResult? Selected { get; set; }

    // Empty text means there is something to list.
    [ObservableProperty]
    public partial string EmptyText { get; private set; } = "";

    public void Step(int offset)
    {
        if (Results.Count == 0) return;
        var index = Selected == null ? 0 : Results.ToList().IndexOf(Selected) + offset;
        Selected = Results[Math.Clamp(index, 0, Results.Count - 1)];
    }

    partial void OnQueryChanged(string? value) => Rebuild();

    private void Rebuild()
    {
        var query = Query?.Trim() ?? "";
        bool Has(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        var repositories = _repositories.Where(r => Has(r.Name) || Has(r.Path) || Has(r.Status?.Branch))
            .Select(r => new JumpResult(r.Name, r.Branch.Length > 0 ? $"{r.Branch} · {r.Path}" : r.Path, "Repository", Icons.Folder)
            { Repository = r });
        // Before the user types, only the repositories show.
        Results = query.Length == 0 ? repositories.Take(PerKind).ToArray() :
        [
            .. repositories.Take(PerKind),
            .. _branches.Where(b => Has(b.Title)).Take(PerKind),
            .. _commits.Where(c => Has(c.Commit.Subject) || Has(c.Commit.Author)
                    || c.Commit.Id.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .Take(PerKind)
                .Select(c => new JumpResult(c.Commit.Subject, $"{c.Commit.ShortId} · {c.Commit.Author} · {c.Age}", "Commit", Icons.Commit)
                { Row = c })
        ];
        Selected = Results.FirstOrDefault();
        EmptyText = Results.Count > 0 ? "" : query.Length > 0 ? $"Nothing matches \"{query}\"." : "No repositories yet.";
    }
}
