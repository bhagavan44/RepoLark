namespace RepoLark.Core;

public static class RemoteHost
{
    // Keeps only the host, because a remote URL can carry a user name or token.
    // Returns null for a remote that is a folder on disk.
    public static string? FromUrl(string url)
    {
        if (url.Contains("://"))
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && !uri.IsFile ? uri.Host.ToLowerInvariant() : null;

        // Git also accepts user@host:path. A slash before the colon, or a one-letter host, means a local path.
        var colon = url.IndexOf(':');
        if (colon < 0 || url.AsSpan(0, colon).Contains('/')) return null;
        var host = url[(url.LastIndexOf('@', colon) + 1)..colon];
        return host.Length > 1 ? host.ToLowerInvariant() : null;
    }

    public static string Describe(string? host) => host switch
    {
        null => "Local only",
        _ when host.StartsWith("github.", StringComparison.Ordinal) || host.EndsWith(".github.com", StringComparison.Ordinal) => "GitHub",
        _ when host.StartsWith("gitlab.", StringComparison.Ordinal) || host.EndsWith(".gitlab.com", StringComparison.Ordinal) => "GitLab",
        "dev.azure.com" or "ssh.dev.azure.com" => "Azure DevOps",
        _ when host.EndsWith(".visualstudio.com", StringComparison.Ordinal) => "Azure DevOps",
        _ => host
    };
}
