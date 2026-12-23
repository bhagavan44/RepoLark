namespace RepoLark.Core;

// Git receives the original address as an argument and saves it as remote.origin.url.
public static class CloneAddress
{
    public const string Guidance = "Use a clone address without credentials, query or fragment. Sign in through Git or use SSH.";

    public static bool IsAllowed(string address)
    {
        var url = address.Trim();
        if (url.Length == 0 || url.Any(char.IsControl)) return false;

        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
        {
            // Keep local paths and scp-style user@host:path. Reject ambiguous user:password@host:path.
            var colon = url.IndexOf(':');
            if (colon < 0 || url.AsSpan(0, colon).IndexOfAny('/', '\\') >= 0
                || (colon == 1 && char.IsAsciiLetter(url[0]) && Path.IsPathFullyQualified(url))) return true;
            var first = url.Split('/', '\\')[0];
            return !url.Contains('?') && !url.Contains('#') && first.LastIndexOf('@') <= colon
                && first.IndexOf('@') == first.LastIndexOf('@');
        }

        // A token can occupy the entire HTTP username field or any query parameter.
        // Inspect the raw authority before URI normalization can discard or reinterpret delimiters.
        if (url.Contains('?') || url.Contains('#') || url.Contains('\\')) return false;
        var authority = url[(schemeEnd + 3)..].Split('/', 2)[0];
        if (authority.Length == 0) return url.StartsWith("file:///", StringComparison.OrdinalIgnoreCase);
        var at = authority.IndexOf('@');
        if (authority.Contains('%')) return false;
        if (at < 0) return true;

        var scheme = url[..schemeEnd];
        return (scheme.Equals("ssh", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("git+ssh", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("ssh+git", StringComparison.OrdinalIgnoreCase))
            && at > 0 && at == authority.LastIndexOf('@') && !authority[..at].Contains(':');
    }
}
