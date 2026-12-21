namespace RepoLark.Core;

public sealed record Commit(string Id, string[] Parents, string Author, string Date, string Subject)
{
    // Null when Git recorded a date it cannot format.
    public DateTimeOffset? When { get; init; }
    public string Attribution => $"{Author} · {Date}";
    public string ParentIds => string.Join(Environment.NewLine, Parents);
    public string ShortId => Id[..8];
    public string Labels { get; init; } = "";
    public bool HasLabels => Labels.Length > 0;
}

public sealed record HistoryPage(IReadOnlyList<Commit> Commits, bool HasMore)
{
    public const int Size = 200;
    // The first page supplies a snapshot for the entire history traversal.
    public IReadOnlyDictionary<string, string>? LabelsById { get; init; }
}

public sealed record GraphRow(Commit Commit, int Lane, int Incoming, int[] Continuing, int[] Targets);

public sealed class CommitGraph
{
    // Keep vacant slots so unrelated lines never shift at a join or page break.
    private readonly List<string?> _pending = [];

    public GraphRow Append(Commit commit)
    {
        var incoming = _pending.IndexOf(commit.Id);
        var lane = incoming < 0 ? Allocate(commit.Id) : incoming;
        _pending[lane] = null;
        var continuing = Enumerable.Range(0, _pending.Count).Where(i => _pending[i] != null).ToArray();
        var targets = new List<int>();
        foreach (var parent in commit.Parents.Distinct())
        {
            var target = _pending.IndexOf(parent);
            if (target < 0)
            {
                if (targets.Count == 0)
                {
                    target = lane;
                    _pending[lane] = parent;
                }
                else target = Allocate(parent);
            }
            targets.Add(target);
        }
        return new(commit, lane, incoming, continuing, targets.ToArray());
    }

    private int Allocate(string id)
    {
        var slot = _pending.IndexOf(null);
        if (slot < 0)
        {
            _pending.Add(id);
            return _pending.Count - 1;
        }
        _pending[slot] = id;
        return slot;
    }
}
