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

    // A remote address to show: the host and path, never a user name, password or token.
    public static string Display(string url)
    {
        url = new string(url.Where(c => !char.IsControl(c)).ToArray()).Trim();
        // "helper::address" hands the address to another program, which the user should see.
        var helper = url.IndexOf("::", StringComparison.Ordinal);
        if (helper > 0 && url.AsSpan(0, helper).IndexOfAny(':', '/', '@') < 0) return url[..(helper + 2)] + Display(url[(helper + 2)..]);
        if (url.Contains("://"))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "An address that cannot be read";
            if (uri.IsFile) return uri.LocalPath;
            var port = uri.IsDefaultPort || uri.Port < 0 ? "" : $":{uri.Port}";
            return Trim(uri.Host + port + uri.AbsolutePath);
        }
        var colon = url.IndexOf(':');
        if (colon < 0 || url.AsSpan(0, colon).Contains('/')) return url;
        var host = url[(url.LastIndexOf('@', colon) + 1)..colon];
        return host.Length > 1 ? Trim(host + "/" + url[(colon + 1)..].TrimStart('/')) : url;

        static string Trim(string address)
        {
            address = address.TrimEnd('/');
            return address.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? address[..^4] : address;
        }
    }

    // The kind of the public hosts, known by name.
    public static HostType? Recognize(string host) => host switch
    {
        _ when host.StartsWith("github.", StringComparison.Ordinal) || host.EndsWith(".github.com", StringComparison.Ordinal) => HostType.GitHub,
        _ when host.StartsWith("gitlab.", StringComparison.Ordinal) || host.EndsWith(".gitlab.com", StringComparison.Ordinal) => HostType.GitLab,
        "dev.azure.com" or "ssh.dev.azure.com" => HostType.AzureDevOps,
        _ when host.EndsWith(".visualstudio.com", StringComparison.Ordinal) => HostType.AzureDevOps,
        "bitbucket.org" => HostType.Bitbucket,
        _ => null
    };

    public static string Name(HostType type) => type == HostType.AzureDevOps ? "Azure DevOps" : type.ToString();

    // The user's type for a host wins over the name. A host of no known kind is named by its address.
    public static string Describe(string? host, IReadOnlyList<HostSetting>? own = null)
    {
        if (host == null) return "Local only";
        var chosen = own?.FirstOrDefault(entry => entry.Address == host)?.Type;
        var type = chosen is null or HostType.Other ? Recognize(host) : chosen;
        return type is { } known ? Name(known) : host;
    }

    // The host of an address as typed: a name, or any remote URL. Null when it is neither.
    public static string? FromAddress(string address)
    {
        address = address.Trim();
        if (address.Contains("://") || address.Contains('@')) return FromUrl(address);
        return Uri.CheckHostName(address) is UriHostNameType.Unknown ? null : address.ToLowerInvariant();
    }
}
