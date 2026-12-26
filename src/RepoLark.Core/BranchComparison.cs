namespace RepoLark.Core;

// How a branch stands against another. Ahead and behind are clean: only one side has commits of its own.
public enum BranchRelation
{
    Equal, Ahead, Behind, Diverged,
    // The two share no commit, so there is no point where they parted.
    Unrelated
}

// Two tips side by side. Ahead and Behind count every commit that only one side has. The lists hold the newest of
// them, up to Limit.
public sealed record BranchComparison(string Ours, string Theirs)
{
    public const int Limit = 100;

    public int Ahead { get; init; }
    public int Behind { get; init; }
    public IReadOnlyList<Commit> OnlyOurs { get; init; } = [];
    public IReadOnlyList<Commit> OnlyTheirs { get; init; } = [];
    // The last commit both sides have. Null when they are unrelated.
    public Commit? Base { get; init; }
    // What their side changed since the base. A rename is the old name deleted and the new one added. Null when Git
    // could not list them.
    public IReadOnlyList<FileChange>? Files { get; init; } = [];

    public BranchRelation Relation => Classify(Ahead, Behind, Base != null);

    public static BranchRelation Classify(int ahead, int behind, bool related) => (ahead, behind) switch
    {
        (0, 0) => BranchRelation.Equal,
        (_, 0) => BranchRelation.Ahead,
        (0, _) => BranchRelation.Behind,
        _ => related ? BranchRelation.Diverged : BranchRelation.Unrelated
    };

    // The local changes, staged and untracked ones too, that are in the way of the files coming in.
    public static IReadOnlyList<FileChange> Overlap(IReadOnlyList<FileChange> incoming, IReadOnlyList<FileChange> local)
    {
        var files = incoming.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        // A folder on one side can have the name of a file on the other.
        var folders = files.SelectMany(Folders).ToHashSet(StringComparer.Ordinal);
        bool Touched(string? path) => path != null && (files.Contains(path) || folders.Contains(path.TrimEnd('/'))
            || Folders(path).Any(files.Contains));
        return local.Where(file => Touched(file.Path) || Touched(file.OriginalPath)).ToArray();
    }

    private static IEnumerable<string> Folders(string path)
    {
        for (var at = path.IndexOf('/'); at >= 0; at = path.IndexOf('/', at + 1)) yield return path[..at];
    }
}

public interface IBranchComparer
{
    // Compares two commits by full ID. Changes nothing and contacts nothing.
    Task<BranchComparison> CompareAsync(Repository trustedRoot, string ours, string theirs, CancellationToken token);
}
