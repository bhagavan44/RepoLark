namespace RepoLark.Core;

public sealed record FileChange(string Path, string Code, string? OriginalPath = null)
{
    public bool Conflict => Code is "DD" or "AU" or "UD" or "UA" or "DU" or "AA" or "UU";
    public bool Staged => !Conflict && Code[0] is not ('.' or '?');
    public bool Unstaged => !Conflict && Code[1] is not ('.' or '?');
    public bool Untracked => Code == "??";
    public string State => Conflict ? "Conflict" : Untracked ? "Untracked" :
        Staged && Unstaged ? "Staged + edits" : Staged ? "Staged" : "Unstaged";
    public string Action => Conflict ? "Unmerged" : Untracked ? "New" : Describe(Staged ? Code[0] : Code[1]);

    // A file edited after staging has a different action on each side.
    public string StagedAction => Staged ? Describe(Code[0]) : Action;
    public string UnstagedAction => Unstaged ? Describe(Code[1]) : Action;

    private static string Describe(char code) => code switch
    {
        'M' => "Modified",
        'T' => "Type changed",
        'A' => "Added",
        'D' => "Deleted",
        'R' => "Renamed",
        'C' => "Copied",
        _ => "Changed"
    };

    public string DisplayPath => OriginalPath is null ? Path : $"{OriginalPath} → {Path}";
    // Git uses forward slashes on every platform. A backslash can be part of a name.
    private int NameStart => Path.AsSpan().TrimEnd('/').LastIndexOf('/') + 1;
    public string FileName => Path[NameStart..];
    public string PathContext => OriginalPath is null ? Path[..NameStart] :
        NameStart == 0 ? $"(from {OriginalPath})" : $"{Path[..NameStart]} (from {OriginalPath})";
}

public sealed record RepositoryStatus(string Branch, string Tracking, IReadOnlyList<FileChange> Files, string? Head = null)
{
    // Counts use local tracking refs. They are null without an upstream, or when the upstream branch is gone.
    public string? Upstream { get; init; }
    public int? Ahead { get; init; }
    public int? Behind { get; init; }

    public string Summary => Files.Count == 0 ? "Working tree clean" :
        $"{Files.Count(f => f.Staged)} staged    {Files.Count(f => f.Unstaged)} unstaged    " +
        $"{Files.Count(f => f.Code == "??")} untracked    " +
        (Files.Count(f => f.Conflict) switch { 1 => "1 conflict", var count => $"{count} conflicts" });
}

// What the repository lists show without opening the repository.
public sealed record RepositorySummary(RepositoryStatus Status, string? RemoteHost, DateTimeOffset? LastCommit);

public interface IRepositoryReader
{
    Task<RepositorySummary> SummaryAsync(Repository trustedRoot, CancellationToken token);
    // An untracked file is all added lines. Otherwise staged compares the index with HEAD, and unstaged the worktree
    // with the index.
    Task<string> WorkingDiffAsync(Repository trustedRoot, FileChange file, bool staged, CancellationToken token);
    Task<RepositoryRefs> RefsAsync(Repository trustedRoot, CancellationToken token);
    Task<string> CommitDiffAsync(Repository trustedRoot, Commit commit, FileChange file, CancellationToken token,
        string? baseId = null);
    Task<IReadOnlyList<FileChange>> CommitFilesAsync(Repository trustedRoot, Commit commit, CancellationToken token,
        string? baseId = null);
    Task<HistoryPage> HistoryAsync(Repository trustedRoot, string head, int skip, CancellationToken token);
    Task<RepositoryStatus> ReadAsync(Repository trustedRoot, CancellationToken token);
}
