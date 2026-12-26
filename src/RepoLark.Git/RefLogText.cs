using RepoLark.Core;

namespace RepoLark.Git;

// What Git recorded beside a move of HEAD or a branch, made safe to show. A pull, fetch or clone is recorded with the
// address as it was typed, which can hold a password or token.
internal static class RefLogText
{
    private const int Longest = 300;

    public static string Clean(string recorded)
    {
        var text = GitMessage.Sanitize(recorded).Replace('\n', ' ');
        if (text.Split(' ', 2)[0].TrimEnd(':') is "pull" or "fetch" or "clone") text = Addresses(text);
        return text.Length <= Longest ? text : text[..Longest] + "…";
    }

    private static string Addresses(string text)
    {
        var words = new List<string>();
        foreach (var word in text.Split(' '))
        {
            // "pull <address>: Fast-forward"
            var address = word.TrimEnd(':');
            var at = address.IndexOf('@');
            if (!address.Contains("://", StringComparison.Ordinal) && !address.Contains("::", StringComparison.Ordinal)
                && (at < 0 || address.IndexOf(':') < 0))
            {
                words.Add(word);
                continue;
            }
            var read = RemoteAddress.Parse(address);
            words.Add(read.Display + word[address.Length..]);
            // The rest can be the command of the helper program.
            if (read.Transport == RemoteTransport.Helper) break;
        }
        return string.Join(' ', words);
    }
}
