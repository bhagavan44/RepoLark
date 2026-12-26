namespace RepoLark.Core;

// Where a remote is on the web. It is made without the user name, password or token a remote URL can carry.
public sealed record WebRemote(string Scheme, string Host, int? Port, string Path)
{
    // Null for a folder on disk, and for an address that is handed to another program.
    public static WebRemote? FromUrl(string url)
    {
        url = url.Trim();
        if (url.Any(char.IsControl) || url.Contains("::", StringComparison.Ordinal) && !url.Contains("://")) return null;
        string scheme = "https", host, path;
        int? port = null;
        if (url.Contains("://"))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.IsFile || uri.Host.Length == 0
                || uri.Scheme is not ("http" or "https" or "ssh" or "git")) return null;
            // A port for SSH says nothing about where the web pages are.
            if (uri.Scheme is "http" or "https")
            {
                scheme = uri.Scheme;
                if (!uri.IsDefaultPort) port = uri.Port;
            }
            (host, path) = (uri.Host, Uri.UnescapeDataString(uri.AbsolutePath));
        }
        else
        {
            // user@host:path, as in RemoteHost.FromUrl.
            var colon = url.IndexOf(':');
            if (colon < 0 || url.AsSpan(0, colon).Contains('/')) return null;
            (host, path) = (url[(url.LastIndexOf('@', colon) + 1)..colon], url[(colon + 1)..]);
            if (host.Length < 2) return null;
        }
        path = path.Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        host = host.ToLowerInvariant();
        return path.Length == 0 || Uri.CheckHostName(host) == UriHostNameType.Unknown
            || path.Split('/').Any(part => part is "" or "." or "..") ? null : new(scheme, host, port, path);
    }
}

// Links to the pages of a host where the user can carry on.
public static class HostLinks
{
    // The type the user gave the host, else the one its name shows. Null for a host of no known kind.
    public static HostType? TypeOf(WebRemote remote, IReadOnlyList<HostSetting>? own = null)
    {
        var chosen = own?.FirstOrDefault(entry => entry.Address == remote.Host)?.Type;
        return chosen == HostType.Other ? null : chosen ?? RemoteHost.Recognize(remote.Host);
    }

    // The repository's own page, always over https. Null when the address does not say enough.
    public static Uri? Home(WebRemote remote, HostType type)
    {
        // Hosts that answer SSH on another name than their pages.
        remote = remote.Host switch
        {
            "ssh.github.com" => remote with { Host = "github.com" },
            "altssh.gitlab.com" => remote with { Host = "gitlab.com" },
            _ => remote
        };
        var parts = remote.Path.Split('/');
        var repository = type switch
        {
            HostType.GitHub when parts.Length == 2 => remote,
            HostType.GitLab when parts.Length >= 2 => remote,
            HostType.Bitbucket when parts.Length == 2 && remote.Host == "bitbucket.org" => remote,
            HostType.AzureDevOps => Azure(remote),
            _ => null
        };
        // user@host:path has no query of its own, so anything like one is left out.
        var path = repository?.Path.Split('?', '#')[0].TrimEnd('/');
        if (path?.EndsWith(".git", StringComparison.OrdinalIgnoreCase) == true) path = path[..^4];
        if (repository == null || path is not { Length: > 0 } || path.Contains('@')) return null;
        // The port of an http address is not one for https.
        var port = repository.Scheme == "https" && repository.Port is { } number ? $":{number}" : "";
        return new($"https://{repository.Host}{port}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}");
    }

    public static string RequestName(HostType type) => type == HostType.GitLab ? "merge request" : "pull request";

    // The host's new-request page with both branches filled in. Null when the address does not say enough.
    public static Uri? ReviewRequest(WebRemote remote, HostType type, string source, string target)
    {
        var parts = remote.Path.Split('/');
        switch (type)
        {
            case HostType.GitHub when parts.Length == 2:
                return Page(remote, $"compare/{Branch(target)}...{Branch(source)}?expand=1");
            case HostType.GitLab when parts.Length >= 2:
                return Page(remote, "-/merge_requests/new?merge_request%5Bsource_branch%5D="
                    + $"{Value(source)}&merge_request%5Btarget_branch%5D={Value(target)}");
            // Bitbucket Server, on a host of one's own, has other addresses.
            case HostType.Bitbucket when parts.Length == 2 && remote.Host == "bitbucket.org":
                return Page(remote, $"pull-requests/new?source={Value(source)}&dest={Value(target)}");
            case HostType.AzureDevOps when Azure(remote) is { } repository:
                return Page(repository, $"pullrequestcreate?sourceRef={Value(source)}&targetRef={Value(target)}");
            default:
                return null;
        }
    }

    // The new-release page. The host makes the tag, when the user says so, from the branch. Only GitHub and
    // GitLab have such a page, and GitLab's takes the tag name alone.
    public static Uri? Release(WebRemote remote, HostType type, string? tag, string branch)
    {
        var parts = remote.Path.Split('/');
        switch (type)
        {
            case HostType.GitHub when parts.Length == 2:
                var named = tag == null ? "" : $"tag={Value(tag)}&title={Value(tag)}&";
                return Page(remote, $"releases/new?{named}target={Value(branch)}");
            case HostType.GitLab when parts.Length >= 2:
                return Page(remote, tag == null ? "-/releases/new" : $"-/releases/new?tag_name={Value(tag)}");
            default:
                return null;
        }
    }

    // Azure DevOps names a repository one way over HTTPS and another over SSH.
    private static WebRemote? Azure(WebRemote remote)
    {
        var parts = remote.Path.Split('/');
        if (remote.Host is "ssh.dev.azure.com" or "vs-ssh.visualstudio.com")
            return parts is ["v3", var organization, var project, var name]
                ? new("https", "dev.azure.com", null, $"{organization}/{project}/_git/{name}") : null;
        return parts.Length >= 3 && parts[^2] == "_git" ? remote : null;
    }

    private static Uri Page(WebRemote remote, string rest)
    {
        var port = remote.Port is { } number ? $":{number}" : "";
        var path = string.Join('/', remote.Path.Split('/').Select(Uri.EscapeDataString));
        return new($"{remote.Scheme}://{remote.Host}{port}/{path}/{rest}");
    }

    // In a path the slashes of a branch name stay.
    private static string Branch(string name) => string.Join('/', name.Split('/').Select(Uri.EscapeDataString));
    private static string Value(string text) => Uri.EscapeDataString(text);
}
