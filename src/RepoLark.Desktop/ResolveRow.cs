using System.Collections;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One line of one pane. An empty one is no line, only room for a longer pane beside it.
internal readonly record struct ResolveCell(string Text, int? Number, string Sign = "", bool Empty = false)
{
    public bool Added => Sign == "+";
    public bool Removed => Sign == "−";
}

// A row of the conflict editor. All panes have the same rows, so they stay side by side when they scroll.
internal sealed record ResolveRow(int Index, int Part)
{
    // The line within the part. -1 is the heading above a conflict.
    public int Line { get; init; }
    public string? Heading { get; init; }
    public bool IsHeading => Heading != null;
    public bool InConflict { get; init; }
    public bool Open { get; init; }
    public ResolveCell Mine { get; init; }
    public ResolveCell Theirs { get; init; }
    public ResolveCell Base { get; init; }
    public ResolveCell Result { get; init; }

    private static string Say(string pane, ResolveCell cell) => cell.Empty ? $"{pane}: no line"
        : $"{pane}, line {cell.Number}{(cell.Added ? ", taken" : cell.Removed ? ", replaced" : "")}: {cell.Text}";
    public string SidesName => Heading ?? $"{Say("Yours", Mine)}. {Say("Theirs", Theirs)}";
    public string ResultName => Heading ?? Say("Result", Result);
    public override string ToString() => ResultName;
}

// The rows of a draft, made when they are looked at: a long file has far more than ever show.
internal sealed class ResolveRows : IReadOnlyList<ResolveRow>, IList
{
    private readonly DraftPart[] _parts;
    private readonly ConflictText _file;
    private readonly Func<string, string> _draw;
    // For each part, its first row and the lines above it in each pane. One more at the end holds the totals.
    private readonly int[] _rows, _mine, _theirs, _result;
    private readonly int[] _conflict;
    private readonly int _conflicts;

    public ResolveRows(ResolutionDraft draft, Func<string, string> draw)
    {
        _parts = draft.Parts.ToArray();
        (_file, _draw) = (draft.File, draw);
        var size = _parts.Length + 1;
        (_rows, _mine, _theirs, _result, _conflict) = (new int[size], new int[size], new int[size], new int[size], new int[size]);
        for (var i = 0; i < _parts.Length; i++)
        {
            var part = _parts[i].Part;
            var (mine, theirs, result) = (_file.Mine(part).Count, _file.Other(part).Count, _parts[i].Result?.Count ?? 0);
            var height = Math.Max(Math.Max(mine, theirs), result);
            if (part.Conflict)
            {
                height = 1 + Math.Max(height, part.Base.Count);
                _conflict[i] = ++_conflicts;
            }
            _rows[i + 1] = _rows[i] + height;
            _mine[i + 1] = _mine[i] + mine;
            _theirs[i + 1] = _theirs[i] + theirs;
            _result[i + 1] = _result[i] + result;
        }
    }

    public int Count => _rows[^1];
    public int FirstRow(int part) => _rows[part];
    public int Conflicts => _conflicts;
    // Counted from 1, or 0 for a part that has none.
    public int Conflict(int part) => _conflict[part];

    public ResolveRow this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            // The last part that starts at or before the row. Parts without rows start where the next one does.
            int low = 0, high = _parts.Length - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (_rows[middle] <= index) low = middle;
                else high = middle - 1;
            }
            var (draft, part) = (_parts[low], _parts[low].Part);
            var line = index - _rows[low] - (part.Conflict ? 1 : 0);
            var row = new ResolveRow(index, low) { Line = line, InConflict = part.Conflict, Open = draft.Open };
            if (line < 0)
                return row with
                {
                    Heading = $"Conflict {_conflict[low]} of {_conflicts}: " + draft.Choice switch
                    {
                        LineChoice.Mine => "yours",
                        LineChoice.Theirs => "theirs",
                        LineChoice.MineFirst => "yours, then theirs",
                        LineChoice.TheirsFirst => "theirs, then yours",
                        LineChoice.Edited => "edited",
                        _ => "not resolved"
                    }
                };
            var (mine, theirs) = (_file.Mine(part), _file.Other(part));
            string Sign(IReadOnlyList<string> side, IReadOnlyList<string> other)
            {
                // Where Git took the change of one side on its own.
                if (part.Merged is not { } merged || ReferenceEquals(side, merged) && ReferenceEquals(other, merged)) return "";
                return !side.SequenceEqual(merged) ? "−" : other.SequenceEqual(merged) ? "" : "+";
            }
            return row with
            {
                Mine = Cell(mine, line, _mine[low], Sign(mine, theirs)),
                Theirs = Cell(theirs, line, _theirs[low], Sign(theirs, mine)),
                // Only the lines from before a conflict are known, and not their numbers. Around it, the merged ones show where it is.
                Base = Cell(part.Merged ?? part.Base, line, 0, "") with { Number = null },
                Result = Cell(draft.Result ?? [], line, _result[low], draft.Choice == LineChoice.Edited && !part.Conflict ? "~" : "")
            };
        }
    }

    private ResolveCell Cell(IReadOnlyList<string> lines, int line, int above, string sign) =>
        line >= lines.Count ? new("", null, Empty: true) : new(_draw(MergeText.Body(lines[line]).TrimStart('\uFEFF')), above + line + 1, sign);

    public IEnumerator<ResolveRow> GetEnumerator()
    {
        for (var i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // What a list box needs to use the rows without copying them.
    object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
    bool IList.IsFixedSize => true;
    bool IList.IsReadOnly => true;
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    int IList.IndexOf(object? value) => value is ResolveRow row && row.Index < Count ? row.Index : -1;
    bool IList.Contains(object? value) => ((IList)this).IndexOf(value) >= 0;
    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
    void ICollection.CopyTo(Array array, int index)
    {
        foreach (var row in this) array.SetValue(row, index++);
    }
}
