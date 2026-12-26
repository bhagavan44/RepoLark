using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// What the window has to say when the app starts.
internal static class StartUp
{
    // Without a store, nothing is known or trusted, and nothing is saved. Damaged data is never replaced, and an
    // older trust list never comes back by itself.
    public static async Task<(SqliteWorkspaceStore? Store, string? Problem)> OpenWorkspaceAsync(string path)
    {
        try
        {
            return (await SqliteWorkspaceStore.OpenAsync(path), null);
        }
        catch (IOException ex) when (ex.InnerException is WorkspaceFailure failure)
        {
            return (null, Describe(failure.Problem, failure.File));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, Describe(WorkspaceProblem.NoAccess, path));
        }
    }

    internal static string Describe(WorkspaceProblem problem, string file) => "Your saved repositories and settings could not be opened. " + problem switch
    {
        WorkspaceProblem.Newer => $"A newer RepoLark saved {file}. Install that version again to use it.",
        WorkspaceProblem.Locked => $"Another program is using {file}. Close it, then restart RepoLark.",
        WorkspaceProblem.NoAccess => $"RepoLark cannot read or write {file}. Check access to the file, its folder and the disk, then restart RepoLark.",
        WorkspaceProblem.DiskFull => $"The disk with {file} is full. Free some space, then restart RepoLark.",
        _ => $"{file} is damaged. Close RepoLark, put a backup in its place, then start it again."
    } + " The file was left as it was. Until then the list is empty, and what you change here is lost when you close RepoLark.";

    // Null when nothing was. The log names no repository, so neither can this.
    public static string? Interrupted(IReadOnlyList<OperationKind> kinds)
    {
        kinds = kinds.Distinct().ToArray();
        if (kinds.Count == 0) return null;
        return $"RepoLark closed before this finished: {string.Join(", ", kinds.Select(OperationText.Title))}. It may have taken effect, "
            + $"and RepoLark does not repeat it. {(kinds.Count == 1 ? OperationText.Check(kinds[0]) : "Check the branch, History and Changes of the repository before trying again.")}";
    }
}
