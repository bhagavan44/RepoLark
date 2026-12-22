using System.Text;
using System.Text.RegularExpressions;

namespace RepoLark.Git;

// What Git writes to standard error. Only the sanitized text leaves this project.
internal static partial class GitMessage
{
    private const int Limit = 8 * 1024;

    // Reads to the end, so Git never blocks on a full pipe, and keeps the last of it.
    // line, when given, receives each line as it arrives, including the ones progress rewrites in place.
    public static async Task<string> ReadAsync(Stream errors, Action<string>? line = null)
    {
        var pending = new List<byte>();
        var kept = new byte[Limit];
        var chunk = new byte[4096];
        var length = 0;
        var cut = false;
        int size;
        while ((size = await errors.ReadAsync(chunk)) > 0)
        {
            if (line != null)
                foreach (var character in chunk.AsSpan(0, size))
                    if (character is (byte)'\r' or (byte)'\n')
                    {
                        if (pending.Count > 0 && Sanitize(Encoding.UTF8.GetString(pending.ToArray())) is { Length: > 0 } text) line(text);
                        pending.Clear();
                    }
                    else if (pending.Count < Limit) pending.Add(character);

            var drop = Math.Max(0, length + size - Limit);
            if (drop > 0)
            {
                kept.AsSpan(drop, length - drop).CopyTo(kept);
                length -= drop;
                cut = true;
            }
            chunk.AsSpan(0, size).CopyTo(kept.AsSpan(length));
            length += size;
        }

        // The first line may have lost its start, and half a URL would slip past the rules below.
        var start = 0;
        if (cut)
        {
            var end = Array.IndexOf(kept, (byte)'\n', 0, length);
            start = end < 0 ? length : end + 1;
        }
        return Sanitize(Encoding.UTF8.GetString(kept, start, length - start));
    }

    // Control characters go first, so that none can hide part of a URL or header from the other rules.
    public static string Sanitize(string text)
    {
        text = TerminalEscape().Replace(text, "");
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ");
        text = ControlCharacter().Replace(text, "");
        text = UrlUser().Replace(text, "");
        text = UrlQuery().Replace(text, "");
        text = Authorization().Replace(text, "$1 [removed]");
        return text.Trim('\n', ' ');
    }

    [GeneratedRegex(@"\x1B(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\)|.)")]
    private static partial Regex TerminalEscape();

    [GeneratedRegex(@"[\p{Cc}-[\n]]")]
    private static partial Regex ControlCharacter();

    [GeneratedRegex(@"(?<=://)[^/\s]*@")]
    private static partial Regex UrlUser();

    [GeneratedRegex(@"(?<=://[^\s'""?]*)\?[^\s'""]*")]
    private static partial Regex UrlQuery();

    [GeneratedRegex(@"(authorization:)[^\n]*", RegexOptions.IgnoreCase)]
    private static partial Regex Authorization();
}
