namespace RepoLark.Tests;

// Not safe for use from two tests at once. As a class fixture it needs no lock: xUnit gives each test class its own
// instance and runs its cases one after another.
// Only use for small, self-contained repositories of ordinary files, before adding
// executable hooks, linked worktrees, symlinks or configuration with absolute paths.
public sealed class GitRepositoryTemplate
{
    private sealed record Snapshot(string[] Directories, Dictionary<string, byte[]> Files);
    private readonly Dictionary<string, Snapshot> _variants = new();

    public void Initialize(string root, Action prepare, string variant = "default")
    {
        if (!_variants.TryGetValue(variant, out var snapshot))
        {
            prepare();
            string Relative(string path) => Path.GetRelativePath(root, path);
            var directories = Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories);
            var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories);
            _variants.Add(variant, new(directories.Select(Relative).ToArray(), files.ToDictionary(Relative, File.ReadAllBytes)));
            return;
        }

        // Restore empty directories too. Each test owns all its files, including the index and refs.
        foreach (var path in snapshot.Directories)
            Directory.CreateDirectory(Path.Combine(root, path));
        foreach (var (path, bytes) in snapshot.Files)
            File.WriteAllBytes(Path.Combine(root, path), bytes);
    }
}
