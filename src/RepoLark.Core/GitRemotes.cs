namespace RepoLark.Core;

public enum RemoteTransport
{
    // A folder or bundle on this computer or a network share.
    Local, Ssh, Http, Git,
    // Git would hand the address to another program.
    Helper,
    Unknown
}

// One address of a remote, as Git uses it after its own rewriting rules. The address itself is not kept: Display
// has no user name, password, token or helper command in it. Blocked says why RepoLark will not contact it.
public sealed record RemoteAddress(string Display, RemoteTransport Transport, string? Blocked = null)
{
    private const string Unreadable = "An address that cannot be read";

    public static RemoteAddress Parse(string url)
    {
        if (url.Length == 0 || url.Any(char.IsControl)) return new(Unreadable, RemoteTransport.Unknown, "Its address cannot be read.");
        if (url.StartsWith('-')) return new(Unreadable, RemoteTransport.Unknown, "Its address starts with a hyphen.");

        // The same test as Git's: the letters of a scheme, then "::" for a helper or "://" for a URL.
        var length = url.TakeWhile((c, i) => char.IsAsciiLetterOrDigit(c) || i > 0 && c is '+' or '-' or '.').Count();
        var scheme = url[..length].ToLowerInvariant();
        var rest = url.AsSpan(length);
        // What follows is a command or anything else the helper understands, so it can hold a secret.
        if (rest.StartsWith("::")) return new(scheme + "::…", RemoteTransport.Helper, "Its address runs a helper program.");
        if (length > 0 && rest.StartsWith("://"))
        {
            var transport = scheme switch
            {
                "file" => RemoteTransport.Local,
                "ssh" or "git+ssh" or "ssh+git" => RemoteTransport.Ssh,
                "http" or "https" => RemoteTransport.Http,
                "git" => RemoteTransport.Git,
                _ => RemoteTransport.Unknown
            };
            return transport == RemoteTransport.Unknown
                ? new(scheme + "://…", transport, $"RepoLark does not support {scheme} addresses.")
                : new(RemoteHost.Display(url), transport);
        }

        // As Git tells them apart: a slash before the colon means a folder. So does a drive letter.
        var colon = url.IndexOf(':');
        if (colon < 0 || url.AsSpan(0, colon).Contains('/') || colon == 1 && char.IsAsciiLetter(url[0]))
            return new(RemoteHost.Display(url), RemoteTransport.Local);
        // user:password@host:path is not an address Git understands, and shows the password after the first colon.
        return new(CloneAddress.IsAllowed(url) ? RemoteHost.Display(url) : Unreadable, RemoteTransport.Ssh);
    }
}

public static class FetchHead
{
    // Whether what Git last fetched came from this address, by the first line of its FETCH_HEAD. An address there has no
    // user name or password. A line that says nothing about it counts as yes.
    public static bool IsFrom(string? line, RemoteAddress address)
    {
        if (line?.Split('\t', 3) is not [_, _, { Length: > 0 } what]) return true;
        var of = what.IndexOf("' of ", StringComparison.Ordinal);
        return Plain(RemoteHost.Display(of < 0 ? what : what[(of + 5)..])) == Plain(address.Display);

        // Git leaves the ending out.
        static string Plain(string display)
        {
            display = display.TrimEnd('/');
            return (display.EndsWith(".git", StringComparison.Ordinal) ? display[..^4] : display).TrimEnd('/');
        }
    }
}

// A configured remote. A fetch asks only the first of FetchUrls. A push goes to every one of PushUrls, which are the
// fetch addresses unless the remote has its own for pushing. Either list is empty when nothing is configured for it.
public sealed record GitRemote(string Name, IReadOnlyList<RemoteAddress> FetchUrls, IReadOnlyList<RemoteAddress> PushUrls)
{
    // The one a fetch asks when none is named.
    public bool IsDefault { get; init; }
    // The remote is set up to go through another program, whatever its address says.
    public bool UsesHelper { get; init; }
    // Tells whether the address a fetch asks is still exactly the same one, also in what is not shown, such as http in
    // place of https. It says nothing about the address and means nothing in another run of the app.
    public string? FetchMark { get; init; }

    // Why it cannot be fetched, or null when it can.
    public string? Blocked => Name.StartsWith('-') ? "Its name starts with a hyphen."
        : UsesHelper ? "It is set up to use a helper program."
        : FetchUrls.Count == 0 ? "It has no address to fetch from."
        : FetchUrls[0].Blocked;

    // Why nothing can be pushed to it, or null when it can. One address of several is enough to stop it.
    public string? PushBlocked => Name.StartsWith('-') ? "Its name starts with a hyphen."
        : UsesHelper ? "It is set up to use a helper program."
        : PushUrls.Count == 0 ? "It has no address to push to."
        : PushUrls.Select(url => url.Blocked).FirstOrDefault(reason => reason != null);

    // The remote to talk to when none is named: the one the branch follows, else origin, else the only one.
    public static string? DefaultOf(IReadOnlyList<string> names, string? followed) =>
        followed != null && names.Contains(followed) ? followed
        : names.Contains("origin") ? "origin"
        : names.Count == 1 ? names[0] : null;
}

public interface IRemoteReader
{
    // Every configured remote. Reads the config only and contacts nothing.
    Task<IReadOnlyList<GitRemote>> RemotesAsync(Repository trustedRoot, CancellationToken token);
}
