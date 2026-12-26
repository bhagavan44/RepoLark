using System.Text;

namespace RepoLark.Core;

public enum LineChoice { None, Mine, Theirs, MineFirst, TheirsFirst, Edited }

// One part of the file being resolved, and what the result has there so far. Null is not decided yet.
public sealed record DraftPart(MergePart Part, LineChoice Choice, IReadOnlyList<string>? Result)
{
    public bool Open => Result == null;
}

// The choices made for one conflicted file. Nothing is written until the text is saved.
public sealed class ResolutionDraft
{
    // More than this is not taken into a text box, which lays out all of its text at every key: 0.2 s for 50 KB
    // and 5 s for 300 KB when measured.
    public const int EditLimit = 30_000;

    private readonly List<DraftPart> _parts;

    public ResolutionDraft(ConflictText file)
    {
        File = file;
        _parts = file.Parts.Select(part => new DraftPart(part, LineChoice.None, part.Merged)).ToList();
    }

    public ConflictText File { get; }
    public IReadOnlyList<DraftPart> Parts => _parts;
    public int Conflicts => _parts.Count(part => part.Part.Conflict);
    public int Left => _parts.Count(part => part.Open);
    public bool Changed => _parts.Any(part => part.Choice != LineChoice.None);

    // None takes the choice or the edit back.
    public void Choose(int index, LineChoice choice)
    {
        var part = _parts[index].Part;
        var (mine, theirs) = (File.Mine(part), File.Other(part));
        _parts[index] = new(part, choice, choice switch
        {
            LineChoice.None => part.Merged,
            LineChoice.Mine => mine,
            LineChoice.Theirs => theirs,
            LineChoice.MineFirst => Both(mine, theirs, NewLine(part)),
            LineChoice.TheirsFirst => Both(theirs, mine, NewLine(part)),
            _ => throw new ArgumentOutOfRangeException(nameof(choice))
        });
    }

    // Why the part cannot be edited as text, or null when it can. Undecided conflicts start with both versions.
    public string? CannotEdit(int index) =>
        Start(index).Sum(line => line.Length) > EditLimit ? "This part is too long to edit here."
        : Start(index).Any(line => MergeText.Body(line).Contains('\r')) ? "This part has line breaks that a text box would change."
        : null;

    public string EditText(int index) => string.Concat(Start(index).Select(line =>
        MergeText.Ending(line).Length > 0 ? MergeText.Body(line) + "\n" : line)).TrimStart('\uFEFF');

    private IReadOnlyList<string> Start(int index)
    {
        if (_parts[index].Result is { } result) return result;
        var part = _parts[index].Part;
        return Both(File.Mine(part), File.Other(part), NewLine(part));
    }

    // Takes the text as typed. Lines that were there before keep their own endings.
    public void Edit(int index, string text)
    {
        var part = _parts[index].Part;
        var before = Start(index);
        var end = NewLine(part);
        if (before.Count > 0 && before[0].StartsWith('\uFEFF') && !text.StartsWith('\uFEFF')) text = '\uFEFF' + text;
        var lines = MergeText.Lines(text.Replace("\r\n", "\n").Replace('\r', '\n'));
        var kept = Kept(before.Select(MergeText.Body).ToArray(), lines.Select(MergeText.Body).ToArray());
        for (var i = 0; i < lines.Length; i++)
            if (lines[i].EndsWith('\n'))
                lines[i] = MergeText.Body(lines[i]) + (kept[i] is { } old && MergeText.Ending(before[old]) is { Length: > 0 } own ? own : end);
        _parts[index] = new(part, LineChoice.Edited, lines);
    }

    // Cuts lines out of a part that Git merged, so that only those are edited. Returns the part that has them.
    public int Isolate(int index, int start, int count)
    {
        var part = _parts[index];
        // Only where both sides have the same lines can each piece keep its own.
        if (part.Part.Merged is not { } merged || part.Choice != LineChoice.None
            || !ReferenceEquals(part.Part.Ours, merged) || !ReferenceEquals(part.Part.Theirs, merged)) return index;
        start = Math.Clamp(start, 0, merged.Count);
        var end = Math.Clamp(start + count, start, merged.Count);
        var pieces = new[] { (0, start), (start, end), (end, merged.Count) }.Where(piece => piece.Item1 < piece.Item2).Select(piece =>
        {
            var lines = merged.Skip(piece.Item1).Take(piece.Item2 - piece.Item1).ToArray();
            return new DraftPart(new(lines, lines) { Merged = lines }, LineChoice.None, lines);
        }).ToArray();
        _parts.RemoveAt(index);
        _parts.InsertRange(index, pieces);
        return start > 0 ? index + 1 : index;
    }

    // The next conflict still to decide in this direction, going round at the ends. Null when none is left.
    public int? NextOpen(int from, int step)
    {
        for (var i = 1; i <= _parts.Count; i++)
        {
            var index = ((from + step * i) % _parts.Count + _parts.Count) % _parts.Count;
            if (_parts[index].Open) return index;
        }
        return null;
    }

    // The whole file. Conflicts that are not decided are written with their markers, as Git does.
    public string Text()
    {
        var (size, withBase, ours, common, theirs) = File.Markers;
        var lines = new List<string>();
        foreach (var part in _parts)
        {
            if (part.Result is { } result)
            {
                lines.AddRange(result);
                continue;
            }
            var end = part.Part.MarkerEnd is { Length: > 0 } own ? own : NewLine(part.Part);
            void Marker(char mark, string label) => lines.Add(new string(mark, size) + (label.Length > 0 ? " " + label : "") + end);
            void Side(IReadOnlyList<string> side)
            {
                lines.AddRange(side);
                if (!lines[^1].EndsWith('\n')) lines[^1] += end;
            }
            Marker('<', ours);
            Side(part.Part.Ours);
            if (withBase)
            {
                Marker('|', common);
                Side(part.Part.Base);
            }
            Marker('=', "");
            Side(part.Part.Theirs);
            Marker('>', theirs);
        }
        var text = new StringBuilder();
        foreach (var line in Ended(lines, File.NewLine)) text.Append(line);
        return text.ToString();
    }

    // One after the other. The mark that starts a file does not belong in the middle of one.
    private static List<string> Both(IReadOnlyList<string> first, IReadOnlyList<string> second, string end) =>
        Ended([.. first, .. first.Count > 0 && second.Count > 0 ? second.Skip(1).Prepend(second[0].TrimStart('\uFEFF')) : second], end);

    // Only the last line of a file can go without an ending.
    private static List<string> Ended(List<string> lines, string end)
    {
        for (var i = 0; i < lines.Count - 1; i++)
            if (!lines[i].EndsWith('\n')) lines[i] += end;
        return lines;
    }

    // The ending used around here, for lines that bring none.
    private string NewLine(MergePart part) =>
        (part.Merged ?? part.Ours).Concat(part.Theirs).Select(MergeText.Ending).FirstOrDefault(end => end.Length > 0) ?? File.NewLine;

    // For each new line, the old line it is, or null for one that was typed.
    private static int?[] Kept(string[] before, string[] after)
    {
        var kept = new int?[after.Length];
        var start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) kept[start] = start++;
        int o = before.Length, n = after.Length;
        while (o > start && n > start && before[o - 1] == after[n - 1]) kept[--n] = --o;
        var (rows, columns) = (o - start, n - start);
        if ((long)rows * columns > 4_000_000)
        {
            // Too much to compare in full. The next line with the same text is taken for the same line.
            for (int i = start, from = start; i < n; i++)
                if (Array.IndexOf(before, after[i], from, o - from) is >= 0 and var found) (kept[i], from) = (found, found + 1);
            return kept;
        }
        var common = new int[rows + 1, columns + 1];
        for (var i = rows - 1; i >= 0; i--)
            for (var j = columns - 1; j >= 0; j--)
                common[i, j] = before[start + i] == after[start + j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
        for (int i = 0, j = 0; i < rows && j < columns;)
        {
            if (before[start + i] == after[start + j]) kept[start + j++] = start + i++;
            else if (common[i + 1, j] >= common[i, j + 1]) i++;
            else j++;
        }
        return kept;
    }
}
