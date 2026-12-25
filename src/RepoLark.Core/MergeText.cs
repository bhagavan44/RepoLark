namespace RepoLark.Core;

// Lines that a diff replaced: where they were, and where the new ones are. Counted from 0.
public readonly record struct LineEdit(int OldStart, int OldCount, int NewStart, int NewCount);

// Reads the merge that Git wrote, and lines it up with the two files it came from.
public static class MergeText
{
    public static string[] Lines(string text)
    {
        var lines = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start);
            end = end < 0 ? text.Length : end + 1;
            lines.Add(text[start..end]);
            start = end;
        }
        return lines.ToArray();
    }

    // The line without its ending, and the ending alone.
    public static string Body(string line) => line.EndsWith("\r\n", StringComparison.Ordinal) ? line[..^2]
        : line.EndsWith('\n') ? line[..^1] : line;

    public static string Ending(string line) => line[Body(line).Length..];

    // A marker is this long exactly, and then ends or has a label.
    public static bool IsMarker(string line, char mark, int size)
    {
        if (line.Length < size) return false;
        for (var i = 0; i < size; i++)
            if (line[i] != mark) return false;
        return line.Length == size || line[size] is ' ' or '\r' or '\n';
    }

    public static bool HasMarker(IEnumerable<string> lines, int size) =>
        lines.Any(line => "<|=>".Any(mark => IsMarker(line, mark, size)));

    // Longer than anything in the text that could be taken for a marker.
    public static int UnusedMarkerSize(params IReadOnlyList<string>[] files)
    {
        var longest = 6;
        foreach (var line in files.SelectMany(file => file))
        {
            if (line[0] is not ('<' or '|' or '=' or '>')) continue;
            var run = 1;
            while (run < line.Length && line[run] == line[0]) run++;
            longest = Math.Max(longest, run);
        }
        return longest + 1;
    }

    // Null when the markers do not pair up.
    public static IReadOnlyList<MergePart>? Parse(string text, int size)
    {
        var parts = new List<MergePart>();
        List<string> merged = [], ours = [], common = [], theirs = [];
        var into = merged;
        var end = "";
        void Close()
        {
            if (merged.Count > 0) parts.Add(Same(merged.ToArray()));
            merged.Clear();
        }
        foreach (var line in Lines(text))
        {
            if (IsMarker(line, '<', size))
            {
                if (into != merged) return null;
                Close();
                into = ours;
                end = Ending(line);
            }
            else if (IsMarker(line, '|', size))
            {
                if (into != ours) return null;
                into = common;
            }
            else if (IsMarker(line, '=', size))
            {
                if (into != ours && into != common) return null;
                into = theirs;
            }
            else if (IsMarker(line, '>', size))
            {
                if (into != theirs) return null;
                parts.Add(new(ours.ToArray(), theirs.ToArray()) { Base = common.ToArray(), MarkerEnd = end });
                ours.Clear();
                common.Clear();
                theirs.Clear();
                into = merged;
            }
            else into.Add(line);
        }
        if (into != merged) return null;
        Close();
        return parts;
    }

    private static MergePart Same(IReadOnlyList<string> lines) => new(lines, lines) { Merged = lines };

    // Git ends the last line of a file that lacks a line ending before it writes a marker. Takes that out again.
    public static IReadOnlyList<MergePart> Unended(IReadOnlyList<MergePart> parts, IReadOnlyList<string> ours,
        IReadOnlyList<string> common, IReadOnlyList<string> theirs)
    {
        static IReadOnlyList<string> Fix(IReadOnlyList<string> lines, IReadOnlyList<string> file) =>
            lines.Count == 0 || file.Count == 0 || file[^1].EndsWith('\n') || Body(lines[^1]) != Body(file[^1])
                ? lines : [.. lines.Take(lines.Count - 1), file[^1]];
        return parts is not [.., { Conflict: true } last] ? parts
            : [.. parts.Take(parts.Count - 1), last with
            {
                Ours = Fix(last.Ours, ours), Theirs = Fix(last.Theirs, theirs), Base = Fix(last.Base, common)
            }];
    }

    // The file with one side taken everywhere.
    public static string[] All(IReadOnlyList<MergePart> parts, bool theirs) =>
        parts.SelectMany(part => part.Merged ?? (theirs ? part.Theirs : part.Ours)).ToArray();

    // Gives each conflict the lines from before, out of another merge of the same files that lists them. The two can cut
    // the file up differently, but with one side taken everywhere they are the same text, which is what places them.
    public static IReadOnlyList<MergePart> WithBase(IReadOnlyList<MergePart> parts, IReadOnlyList<MergePart> listed)
    {
        var found = new List<(int Start, int End, MergePart Part)>();
        var at = 0;
        foreach (var part in listed)
        {
            var start = at;
            at += (part.Merged ?? part.Ours).Count;
            if (part.Conflict) found.Add((start, at, part));
        }
        var all = All(listed, theirs: false);
        var result = new List<MergePart>();
        at = 0;
        foreach (var part in parts)
        {
            var start = at;
            at += (part.Merged ?? part.Ours).Count;
            if (!part.Conflict)
            {
                result.Add(part);
                continue;
            }
            var lines = new List<string>();
            var end = -1;
            foreach (var other in found.Where(other => other.Start <= at && start <= other.End))
            {
                if (end >= 0) lines.AddRange(all[end..other.Start]);
                lines.AddRange(other.Part.Base);
                end = other.End;
            }
            result.Add(part with { Base = lines });
        }
        return result;
    }

    // Finds each conflict that is left in the file among those Git's merge has, in order. Null when one is not there
    // as Git wrote it, as nobody can then say what the sides were.
    public static IReadOnlyList<MergePart>? Match(IReadOnlyList<MergePart> file, IReadOnlyList<MergePart> merge, bool withBase)
    {
        var conflicts = merge.Where(part => part.Conflict).ToArray();
        var next = 0;
        var result = new List<MergePart>();
        foreach (var part in file)
        {
            if (!part.Conflict)
            {
                result.Add(part);
                continue;
            }
            while (next < conflicts.Length && !(SameLines(part.Ours, conflicts[next].Ours) && SameLines(part.Theirs, conflicts[next].Theirs)
                       && (!withBase || SameLines(part.Base, conflicts[next].Base)))) next++;
            if (next == conflicts.Length) return null;
            result.Add(conflicts[next++]);
        }
        return result;
    }

    // The last line can have been given an ending by the marker after it.
    private static bool SameLines(IReadOnlyList<string> written, IReadOnlyList<string> side)
    {
        if (written.Count != side.Count) return false;
        for (var i = 0; i < side.Count; i++)
            if (written[i] != side[i] && (i < side.Count - 1 || side[i].EndsWith('\n') || Body(written[i]) != side[i])) return false;
        return true;
    }

    // Cuts up what Git merged on its own, so that each part has the lines the two files really have there. The edits
    // lead from each file to the file with that side taken everywhere.
    public static IReadOnlyList<MergePart> Align(IReadOnlyList<MergePart> parts, IReadOnlyList<string> ours,
        IReadOnlyList<LineEdit> oursEdits, IReadOnlyList<string> theirs, IReadOnlyList<LineEdit> theirsEdits)
    {
        var mine = SideEdits(parts, ours, oursEdits, part => part.Ours);
        var other = SideEdits(parts, theirs, theirsEdits, part => part.Theirs);
        return parts.SelectMany((part, i) => part.Merged is { } merged ? Split(merged.ToArray(), mine[i], other[i]) : [part]).ToArray();
    }

    // In a merged part, these lines are Lines in the file of one side.
    private readonly record struct SideEdit(int At, int Count, IReadOnlyList<string> Lines);

    private static List<SideEdit>[] SideEdits(IReadOnlyList<MergePart> parts, IReadOnlyList<string> file,
        IReadOnlyList<LineEdit> edits, Func<MergePart, IReadOnlyList<string>> side)
    {
        var result = parts.Select(_ => new List<SideEdit>()).ToArray();
        // Where each conflict is in the file: its lines are there unchanged, near where the diff puts them.
        var slices = new (int Start, int End)[parts.Count];
        int at = 0, used = 0;
        for (var i = 0; i < parts.Count; i++)
        {
            var lines = parts[i].Merged ?? side(parts[i]);
            if (parts[i].Conflict)
            {
                if (Nearest(file, lines, Old(edits, at), used) is not { } start) return result;
                slices[i] = (start, used = start + lines.Count);
            }
            at += lines.Count;
        }
        at = 0;
        for (var i = 0; i < parts.Count; i++)
        {
            var count = (parts[i].Merged ?? side(parts[i])).Count;
            if (parts[i].Merged is { } merged)
            {
                var start = i == 0 ? 0 : slices[i - 1].End;
                var end = i == parts.Count - 1 ? file.Count : slices[i + 1].Start;
                var slice = Range(file, start, Math.Max(0, end - start));
                var inside = edits.Where(edit => edit.NewStart >= at && edit.NewStart + edit.NewCount <= at + count
                        && edit.OldStart >= start && edit.OldStart + edit.OldCount <= end)
                    .Select(edit => new SideEdit(edit.NewStart - at, edit.NewCount, Range(file, edit.OldStart, edit.OldCount))).ToList();
                // A diff can also run on into a conflict. The part is then cut in three at most.
                result[i] = Apply(merged, inside, 0, count).SequenceEqual(slice) ? inside : Whole(merged, slice);
            }
            at += count;
        }
        return result;
    }

    private static List<SideEdit> Whole(IReadOnlyList<string> merged, string[] slice)
    {
        var start = 0;
        while (start < merged.Count && start < slice.Length && merged[start] == slice[start]) start++;
        var end = 0;
        while (end < merged.Count - start && end < slice.Length - start && merged[merged.Count - 1 - end] == slice[^(end + 1)]) end++;
        return start == merged.Count && start == slice.Length ? []
            : [new(start, merged.Count - start - end, slice[start..^end])];
    }

    private static int Old(IReadOnlyList<LineEdit> edits, int at)
    {
        var shift = 0;
        foreach (var edit in edits)
        {
            if (at >= edit.NewStart + edit.NewCount) shift += edit.OldCount - edit.NewCount;
            else if (at > edit.NewStart) return edit.OldStart + Math.Min(at - edit.NewStart, edit.OldCount);
            else break;
        }
        return at + shift;
    }

    private static int? Nearest(IReadOnlyList<string> file, IReadOnlyList<string> lines, int near, int from)
    {
        var last = file.Count - lines.Count;
        if (last < from) return null;
        near = Math.Clamp(near, from, last);
        bool Here(int at)
        {
            for (var i = 0; i < lines.Count; i++)
                if (file[at + i] != lines[i]) return false;
            return true;
        }
        for (var away = 0; near - away >= from || near + away <= last; away++)
        {
            if (near - away >= from && Here(near - away)) return near - away;
            if (near + away <= last && Here(near + away)) return near + away;
        }
        return null;
    }

    private static string[] Range(IReadOnlyList<string> lines, int start, int count)
    {
        var range = new string[count];
        for (var i = 0; i < count; i++) range[i] = lines[start + i];
        return range;
    }

    // What one side has for these merged lines.
    private static string[] Apply(IReadOnlyList<string> merged, IEnumerable<SideEdit> edits, int start, int end)
    {
        var lines = new List<string>();
        foreach (var edit in edits)
        {
            while (start < edit.At) lines.Add(merged[start++]);
            lines.AddRange(edit.Lines);
            start = edit.At + edit.Count;
        }
        while (start < end) lines.Add(merged[start++]);
        return lines.ToArray();
    }

    private static IEnumerable<MergePart> Split(string[] merged, List<SideEdit> ours, List<SideEdit> theirs)
    {
        int at = 0, o = 0, t = 0;
        while (o < ours.Count || t < theirs.Count)
        {
            var start = Math.Min(o < ours.Count ? ours[o].At : int.MaxValue, t < theirs.Count ? theirs[t].At : int.MaxValue);
            var (end, firstOurs, firstTheirs) = (start, o, t);
            // Edits that touch are one change.
            while (true)
            {
                if (o < ours.Count && ours[o].At <= end) end = Math.Max(end, ours[o].At + ours[o++].Count);
                else if (t < theirs.Count && theirs[t].At <= end) end = Math.Max(end, theirs[t].At + theirs[t++].Count);
                else break;
            }
            if (start > at) yield return Same(merged[at..start]);
            yield return new(Apply(merged, ours[firstOurs..o], start, end), Apply(merged, theirs[firstTheirs..t], start, end))
            {
                Merged = merged[start..end]
            };
            at = end;
        }
        if (at < merged.Length) yield return Same(merged[at..]);
    }
}
