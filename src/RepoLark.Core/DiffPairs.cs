namespace RepoLark.Core;

// One row of a split diff: which parsed line each side shows, or null where that side has nothing. Both are the same
// line for context, and for headers, which belong to neither side. The lines themselves are never changed or copied.
public readonly record struct DiffPair(int? Old, int? New)
{
    // The first of its lines in the unified diff.
    public int First => Old is { } old && New is { } next ? Math.Min(old, next) : Old ?? New ?? 0;

    // Puts each run of removed lines beside the added lines that follow it, first with first. The longer run goes on
    // beside empty rows.
    public static IReadOnlyList<DiffPair> From(IReadOnlyList<DiffLine> lines, CancellationToken token = default)
    {
        var pairs = new List<DiffPair>(lines.Count);
        var removed = new List<int>();
        var added = new List<int>();
        List<int>? last = null;
        for (var i = 0; i < lines.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var line = lines[i];
            // Git's missing-newline marker is about the line above it, so it stays on that line's side.
            if (last != null && line.Text.StartsWith('\\')) last.Add(i);
            else if (line.Removed)
            {
                if (added.Count > 0) Flush();
                removed.Add(i);
                last = removed;
            }
            else if (line.Added)
            {
                added.Add(i);
                last = added;
            }
            else
            {
                Flush();
                pairs.Add(new(i, i));
                last = null;
            }
        }
        Flush();
        return pairs;

        void Flush()
        {
            for (var i = 0; i < Math.Max(removed.Count, added.Count); i++)
                pairs.Add(new(i < removed.Count ? removed[i] : null, i < added.Count ? added[i] : null));
            removed.Clear();
            added.Clear();
        }
    }
}
