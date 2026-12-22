using System.Text;

namespace RepoLark.Core;

// One hunk as it was shown: its "@@" line and everything under it. Staging looks for exactly this text again.
public sealed record DiffHunk(string Text);

// The diff that was on screen is no longer what Git would report.
public sealed class StaleDiffException() : IOException("The file changed since its diff was read.");

// Picks single hunks out of Git's diff of one file. It works on bytes, so that what Git applies is what Git wrote,
// whatever the encoding and line endings of the file.
public sealed class PatchBuilder
{
    private readonly List<byte[]> _header = [];
    private readonly List<List<byte[]>> _hunks = [];

    private PatchBuilder()
    {
    }

    public int Count => _hunks.Count;

    public static PatchBuilder Read(byte[] patch)
    {
        var builder = new PatchBuilder();
        var files = 0;
        var whole = false; // A combined diff, a link or a submodule.
        for (var start = 0; start < patch.Length;)
        {
            var end = Array.IndexOf(patch, (byte)'\n', start);
            var line = patch[start..(end < 0 ? patch.Length : end + 1)];
            start += line.Length;
            if (Starts(line, "diff "))
            {
                files++;
                whole |= !Starts(line, "diff --git ");
            }
            if (Starts(line, "@@ ")) builder._hunks.Add([line]);
            else if (builder._hunks.Count > 0) builder._hunks[^1].Add(line);
            else
            {
                builder._header.Add(line);
                var text = Encoding.UTF8.GetString(line).TrimEnd();
                whole |= text.Split(' ') is [.., "120000" or "160000"];
            }
        }
        if (files != 1 || whole) builder._hunks.Clear(); // Only the whole file can be moved.
        return builder;
    }

    public DiffHunk Hunk(int index) => new(Encoding.UTF8.GetString(_hunks[index].SelectMany(line => line).ToArray()));

    // The hunks of a diff, in order. None when the file can only be staged whole.
    public static IReadOnlyList<DiffHunk> Hunks(string patch)
    {
        var builder = Read(Encoding.UTF8.GetBytes(patch));
        return Enumerable.Range(0, builder.Count).Select(builder.Hunk).ToArray();
    }

    // A patch with only this hunk, or null when the diff no longer has it. Reverse is for "git apply --reverse".
    public byte[]? Build(DiffHunk hunk, bool reverse)
    {
        var at = Enumerable.Range(0, Count).Where(i => Hunk(i) == hunk).DefaultIfEmpty(-1).First();
        if (at < 0) return null;

        var patch = new MemoryStream();
        var renamed = _header.Any(line => Starts(line, "rename "));
        var target = _header.FirstOrDefault(line => Starts(line, "+++ "));
        if (renamed && target != null)
        {
            // Moving one hunk leaves the rename where it is, so the patch changes the new name only.
            var name = Encoding.Latin1.GetString(target)[4..].TrimEnd('\r', '\n', '\t');
            var old = name.StartsWith('"') ? "\"a/" + name[3..] : "a/" + name[2..];
            var tab = name.Contains(' ') && !name.StartsWith('"') ? "\t" : "";
            patch.Write(Encoding.Latin1.GetBytes($"diff --git {old} {name}\n--- {old}{tab}\n+++ {name}{tab}\n"));
        }
        else
            // A change of file mode is not part of any hunk.
            foreach (var line in _header.Where(line => !Starts(line, "old mode ") && !Starts(line, "new mode ")))
                patch.Write(line);

        patch.Write(Renumber(_hunks[at][0], reverse));
        foreach (var line in _hunks[at].Skip(1)) patch.Write(line);
        return patch.ToArray();
    }

    // The other side's line number counts the hunks before this one, which are not being applied. Git starts its
    // search there, so it is set to where the hunk really goes.
    private static byte[] Renumber(byte[] line, bool reverse)
    {
        var parts = Encoding.Latin1.GetString(line).Split(' ', 4);
        if (parts.Length < 4) throw new InvalidDataException();
        static (int Start, int Count) Range(string text)
        {
            var values = text[1..].Split(',');
            return (int.Parse(values[0]), values.Length > 1 ? int.Parse(values[1]) : 1);
        }
        var old = Range(parts[1]);
        var next = Range(parts[2]);
        var (from, to) = reverse ? (next, old) : (old, next);
        // An empty range is numbered by the line before it.
        var start = from.Count == 0 ? from.Start + 1 : to.Count == 0 ? from.Start - 1 : from.Start;
        if (reverse) parts[1] = $"-{start},{old.Count}";
        else parts[2] = $"+{start},{next.Count}";
        return Encoding.Latin1.GetBytes(string.Join(' ', parts));
    }

    private static bool Starts(byte[] line, string prefix) => line.AsSpan().StartsWith(Encoding.ASCII.GetBytes(prefix));
}
