using RepoLark.Core;

namespace RepoLark.Desktop;

// One side of a split row. Without a line, the other side has more lines than this one.
internal sealed record SplitSide(DiffRow? Row, bool IsOld)
{
    public int? Number => IsOld ? Row?.Line.OldNumber : Row?.Line.NewNumber;
    public string NumberName => IsOld ? "Old line" : "New line";
    public string Sign => Row?.Sign ?? "";
    public string Code => Row?.Code ?? "";
    public bool Added => Row?.Line.Added == true;
    public bool Removed => Row?.Line.Removed == true;
    public bool IsNote => Row?.IsCode == false;
    public bool IsEmpty => Row == null;
}

// The old and the new line side by side. Only how the rows are shown: hunks are staged from the HunkRow, as in the
// unified diff.
internal sealed record SplitRow(SplitSide Old, SplitSide New, bool InCard, bool EndsCard, bool Staged)
{
    // Headers keep the full width. The rows come out in the order of the pairs.
    public static IReadOnlyList<object> From(IReadOnlyList<DiffRow> rows, IReadOnlyList<DiffPair> pairs)
    {
        var split = new object[pairs.Count];
        for (var i = 0; i < split.Length; i++)
        {
            var (old, next) = pairs[i];
            var row = rows[pairs[i].First];
            if (old == next && !row.IsCode && !row.Line.Text.StartsWith('\\'))
            {
                split[i] = row;
                continue;
            }
            var ends = row.InCard && (i + 1 == split.Length || rows[pairs[i + 1].First] is HunkRow);
            split[i] = new SplitRow(new(old is { } o ? rows[o] : null, true), new(next is { } n ? rows[n] : null, false),
                row.InCard, ends, row.Staged);
        }
        return split;
    }

    // Read aloud for the row.
    public override string ToString() => ReferenceEquals(Old.Row, New.Row) ? $"{New.Row}"
        : string.Join(". ", new[] { Say(Old), Say(New) }.OfType<string>());

    private static string? Say(SplitSide side) => side.Row == null ? null
        : side.IsNote ? $"{(side.IsOld ? "Old" : "New")} file: {side.Code}" : side.Row.ToString();
}
