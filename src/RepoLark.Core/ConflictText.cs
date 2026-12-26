namespace RepoLark.Core;

// A stretch of a file with a conflict, in the order Git keeps the sides: ours is its stage 2, theirs its stage 3.
// Lines keep their own endings, so that they can be written back byte for byte.
public sealed record MergePart(IReadOnlyList<string> Ours, IReadOnlyList<string> Theirs)
{
    // What Git merged on its own. Null where the sides conflict.
    public IReadOnlyList<string>? Merged { get; init; }
    // What was there before either side changed it. Only known for a conflict.
    public IReadOnlyList<string> Base { get; init; } = [];
    // How the marker lines around a conflict end, which in a file with mixed endings only Git can say.
    public string? MarkerEnd { get; init; }
    public bool Conflict => Merged == null;
}

// How the conflicts that are left are written back: like Git wrote them.
public sealed record MarkerStyle(int Size, bool WithBase, string Ours, string Base, string Theirs);

// A conflicted text file as it was opened, with what a save is checked against.
public sealed record ConflictText(string Path, GitOperation Operation, IReadOnlyList<MergePart> Parts, MarkerStyle Markers)
{
    // The mode and object of each side in the index.
    public required string Stages { get; init; }
    // The file on disk.
    public required byte[] Disk { get; init; }
    // Git writes this file with CRLF and keeps it with LF.
    public bool WritesCrlf { get; init; }
    // For a line that has no ending of its own to keep.
    public string NewLine { get; init; } = "\n";
    // The file was changed since Git stopped. The parts were then read from the file, not from Git's merge.
    public bool Edited { get; init; }
    // In a rebase the user's own commit is the one Git calls theirs.
    public bool MineIsTheirs => Operation == GitOperation.Rebase;

    public IReadOnlyList<string> Mine(MergePart part) => MineIsTheirs ? part.Theirs : part.Ours;
    public IReadOnlyList<string> Other(MergePart part) => MineIsTheirs ? part.Ours : part.Theirs;
}

// A save, and what it takes to go back. After is the hash of what was written.
public sealed record SavedConflictText(string Path, string Stages, byte[] Before, string After);

public interface IConflictTextEditor
{
    // Changes nothing. Throws RefusedException, with what to do instead, for a file that cannot be resolved by lines.
    Task<ConflictText> OpenConflictAsync(Repository trustedRoot, string path, CancellationToken token);
    // Writes the file and leaves the index alone, so the file still has to be marked resolved. Throws RefusedException,
    // and changes nothing, when the sides or the file are no longer those that were opened.
    Task<SavedConflictText> SaveConflictAsync(Repository trustedRoot, ConflictText opened, string text, CancellationToken token);
    // Puts back the file as it was before the save. Throws UndoRefusedException, and changes nothing, when it has changed since.
    Task UndoSaveConflictAsync(Repository trustedRoot, SavedConflictText saved, CancellationToken token);
}
