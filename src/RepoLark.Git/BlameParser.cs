using System.Globalization;
using System.Text;

namespace RepoLark.Git;

// Reads "git blame --porcelain" piece by piece. Each line of the file has a header, "commit original-line line", and
// its text after a tab. The first header of a group ends with its size. Between the two, Git describes a commit the
// first time it comes up.
internal sealed class BlameParser
{
    internal sealed class Source
    {
        public string Author { get; set; } = "";
        public bool Boundary { get; set; }
        public string? Path { get; set; }
    }

    internal sealed record Group(string Id, int Start, int Count, string Path, int OriginalStart);

    private readonly MemoryStream _pending = new();
    private (string Id, int Start, int Count, int OriginalStart) _group;
    private Source? _source;
    private bool _inHeader;
    // Whoever feeds this still has Git to finish, so a bad line is only reported at the end.
    private bool _bad;

    public List<string> Lines { get; } = [];
    public List<Group> Groups { get; } = [];
    public Dictionary<string, Source> Commits { get; } = new(StringComparer.Ordinal);

    public void Read(ReadOnlySpan<byte> piece)
    {
        while (!_bad && piece.IndexOf((byte)'\n') is >= 0 and var end)
        {
            if (_pending.Length == 0) Take(piece[..end]);
            else
            {
                _pending.Write(piece[..end]);
                Take(_pending.GetBuffer().AsSpan(0, (int)_pending.Length));
                _pending.SetLength(0);
            }
            piece = piece[(end + 1)..];
        }
        if (!_bad) _pending.Write(piece);
    }

    // Git ends the last line even when the file does not.
    public BlameParser Finish() => _bad || _inHeader || _pending.Length > 0 || Lines.Count != End ? throw new InvalidDataException() : this;

    // The last line of the current group.
    private int End => _source == null ? 0 : _group.Start + _group.Count - 1;

    private void Take(ReadOnlySpan<byte> line)
    {
        if (!_inHeader) _bad = !Begin(Encoding.ASCII.GetString(line).Split(' '));
        else if (line is [(byte)'\t', .. var text])
        {
            _inHeader = false;
            if (Lines.Count + 1 == _group.Start)
            {
                if (_source!.Path is not { } path) _bad = true;
                else Groups.Add(new(_group.Id, _group.Start, _group.Count, path, _group.OriginalStart));
            }
            // A file with Windows line endings keeps half of each here.
            if (text is [.., (byte)'\r']) text = text[..^1];
            Lines.Add(Encoding.UTF8.GetString(text));
        }
        else if (line.StartsWith("author "u8)) _source!.Author = Encoding.UTF8.GetString(line["author ".Length..]);
        else if (line.SequenceEqual("boundary"u8)) _source!.Boundary = true;
        else if (line.StartsWith("filename "u8))
        {
            _source!.Path = Unquote(line["filename ".Length..]);
            _bad = _source.Path == null;
        }
    }

    private bool Begin(string[] fields)
    {
        if (fields.Length is not (3 or 4) || fields[0].Length is not (40 or 64) || !fields[0].All(char.IsAsciiHexDigit)
            || !Number(fields[1], out var original) || !Number(fields[2], out var line) || line != Lines.Count + 1)
            return false;
        _inHeader = true;
        if (line <= End) return fields[0] == _group.Id && original - _group.OriginalStart == line - _group.Start;
        if (fields.Length != 4 || !Number(fields[3], out var count)) return false;
        _group = (fields[0], line, count, original);
        if (!Commits.TryGetValue(fields[0], out _source)) Commits[fields[0]] = _source = new();
        return true;
    }

    private static bool Number(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;

    // Git puts a name with unusual characters in quotes, with an escape for each such byte.
    private static string? Unquote(ReadOnlySpan<byte> name)
    {
        if (name is not [(byte)'"', ..]) return Encoding.UTF8.GetString(name);
        if (name is not [_, .. var quoted, (byte)'"']) return null;
        var bytes = new List<byte>(quoted.Length);
        for (var i = 0; i < quoted.Length; i++)
        {
            if (quoted[i] != '\\')
            {
                bytes.Add(quoted[i]);
                continue;
            }
            if (++i == quoted.Length) return null;
            if (quoted[i] is >= (byte)'0' and <= (byte)'3')
            {
                if (i + 2 >= quoted.Length) return null;
                bytes.Add((byte)((quoted[i] - '0') * 64 + (quoted[i + 1] - '0') * 8 + quoted[i + 2] - '0'));
                i += 2;
                continue;
            }
            var escaped = "abtnvfr\"\\".IndexOf((char)quoted[i]);
            if (escaped < 0) return null;
            bytes.Add("\a\b\t\n\v\f\r\"\\"u8[escaped]);
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
