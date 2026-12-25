using Microsoft.Data.Sqlite;

namespace RepoLark.Infrastructure;

// Why the workspace could not be opened or saved, as far as it changes what the user can do about it.
public enum WorkspaceProblem
{
    // Something in the file is not as RepoLark writes it.
    Damaged,
    // A later RepoLark wrote it.
    Newer,
    Locked, NoAccess, DiskFull
}

// The file is as it was before. File is the one that cannot be used.
public sealed class WorkspaceException(WorkspaceProblem problem, string file, Exception? inner = null)
    : IOException("Cannot open or save the workspace. Check for a lock or damaged data.", inner)
{
    public WorkspaceProblem Problem => problem;
    public string File => file;

    // The primary result codes of SQLite.
    internal static WorkspaceProblem Of(Exception failure) => (failure as SqliteException)?.SqliteErrorCode switch
    {
        5 or 6 => WorkspaceProblem.Locked,
        // Not permitted, read only, an error of the disk, and a file that cannot be opened.
        3 or 8 or 10 or 14 => WorkspaceProblem.NoAccess,
        13 => WorkspaceProblem.DiskFull,
        _ => WorkspaceProblem.Damaged
    };
}
