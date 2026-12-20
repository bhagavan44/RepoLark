using System.Text.RegularExpressions;

namespace RepoLark.Core;

public sealed partial record DiffLine(string Text, int? OldNumber = null, int? NewNumber = null)
{
    public bool Added => OldNumber is null && NewNumber.HasValue;
    public bool Removed => OldNumber.HasValue && NewNumber is null;
    public bool IsHunkHeader { get; private init; }

    [GeneratedRegex(@"^@@ -([0-9]+)(?:,[0-9]+)? \+([0-9]+)(?:,[0-9]+)? @@")]
    private static partial Regex HunkHeader();

    public static IReadOnlyList<DiffLine> Parse(string patch, CancellationToken token = default)
    {
        var lines = new List<DiffLine>();
        int old = 0, current = 0;
        bool inHunk = false;
        foreach (var range in patch.AsSpan().Split('\n'))
        {
            token.ThrowIfCancellationRequested();
            var text = patch[range].TrimEnd('\r');
            if (text.Length == 0) continue;

            if (inHunk && text[0] is ' ' or '+' or '-')
            {
                lines.Add(new(text, text[0] == '+' ? null : old++, text[0] == '-' ? null : current++));
                continue;
            }

            // Git's missing-newline marker can occur between a deletion and an insertion.
            if (text[0] != '\\')
            {
                var match = HunkHeader().Match(text);
                inHunk = match.Success && int.TryParse(match.Groups[1].ValueSpan, out old)
                    && int.TryParse(match.Groups[2].ValueSpan, out current);
            }
            lines.Add(new(text) { IsHunkHeader = inHunk && text[0] != '\\' });
        }
        return lines;
    }
}
