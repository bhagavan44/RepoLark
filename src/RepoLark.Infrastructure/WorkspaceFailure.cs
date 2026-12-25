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

// Inside the IOException that says that the workspace could not be opened or saved. The file is as it was before.
// File is the one that cannot be used.
public sealed class WorkspaceFailure(WorkspaceProblem problem, string file, Exception? inner = null) : Exception(problem.ToString(), inner)
{
    public WorkspaceProblem Problem => problem;
    public string File => file;

    internal static IOException Of(WorkspaceProblem problem, string file, Exception? inner = null) =>
        new("Cannot open or save the workspace. Check for a lock or damaged data.", new WorkspaceFailure(problem, file, inner));

    // The primary result codes of SQLite.
    internal static WorkspaceProblem ProblemOf(Exception failure) => (failure as SqliteException)?.SqliteErrorCode switch
    {
        5 or 6 => WorkspaceProblem.Locked,
        // Not permitted, read only, an error of the disk, and a file that cannot be opened.
        3 or 8 or 10 or 14 => WorkspaceProblem.NoAccess,
        13 => WorkspaceProblem.DiskFull,
        _ => WorkspaceProblem.Damaged
    };
}
