namespace RepoLark.Core;

// macOS reaches /var and /tmp through links into /private. RepoLark writes them the short way, and Git the long way.
public static class MacPaths
{
    public static string Short(string path) => OperatingSystem.IsMacOS()
        && (path is "/private/var" or "/private/tmp" || path.StartsWith("/private/var/", StringComparison.Ordinal)
            || path.StartsWith("/private/tmp/", StringComparison.Ordinal))
        ? path["/private".Length..] : path;
}
