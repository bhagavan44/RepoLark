namespace RepoLark.Core;

// What a trusted folder covers. Paths must already have their links followed, or a link could place an
// outside folder inside a trusted one.
public static class TrustRule
{
    public static bool Covers(string folder, string path, StringComparison comparison)
    {
        folder = folder.TrimEnd('/', '\\');
        path = path.TrimEnd('/', '\\');
        return path.StartsWith(folder, comparison) && (path.Length == folder.Length || path[folder.Length] is '/' or '\\');
    }
}
