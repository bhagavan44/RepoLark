namespace RepoLark.Core;

public sealed record FileChange(string Path, string Code, string? OriginalPath = null)
{
    public bool Conflict => Code is "DD" or "AU" or "UD" or "UA" or "DU" or "AA" or "UU";
    public bool Staged => !Conflict && Code[0] is not ('.' or '?');
    public bool Unstaged => !Conflict && Code[1] is not ('.' or '?');
    public string State => Conflict ? "Conflict" : Code == "??" ? "Untracked" :
        Staged && Unstaged ? "Staged + edits" : Staged ? "Staged" : "Unstaged";
    public string Action => Conflict ? "Unmerged" : Code == "??" ? "New" :
        (Staged ? Code[0] : Code[1]) switch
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
    public string Summary => Files.Count == 0 ? "Working tree clean" :
        $"{Files.Count(f => f.Staged)} staged    {Files.Count(f => f.Unstaged)} unstaged    " +
        $"{Files.Count(f => f.Code == "??")} untracked    " +
        (Files.Count(f => f.Conflict) switch { 1 => "1 conflict", var count => $"{count} conflicts" });
}

public interface IRepositoryReader
{
    Task<string> CommitDiffAsync(Repository trustedRoot, Commit commit, FileChange file, CancellationToken token,
        string? baseId = null);
    Task<IReadOnlyList<FileChange>> CommitFilesAsync(Repository trustedRoot, Commit commit, CancellationToken token,
        string? baseId = null);
    Task<HistoryPage> HistoryAsync(Repository trustedRoot, string head, int skip, CancellationToken token);
    Task<RepositoryStatus> ReadAsync(Repository trustedRoot, CancellationToken token);
}
