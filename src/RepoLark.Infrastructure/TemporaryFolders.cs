using System.Text.RegularExpressions;

namespace RepoLark.Infrastructure;

// Folders in the system's temporary folder that RepoLark deletes itself when it is done with them. A crash leaves
// them there, with copies of files being merged or a commit message inside.
public static partial class TemporaryFolders
{
    // Far longer than any of them is in use, also by another RepoLark that is running.
    private static readonly TimeSpan Unused = TimeSpan.FromDays(1);

    // Call it only while no other RepoLark is running. Only what has a name that RepoLark gives and was made as a folder there. A link is left alone.
    public static void RemoveLeftovers(string? temporary = null, TimeProvider? clock = null)
    {
        var before = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime - Unused;
        try
        {
            foreach (var folder in new DirectoryInfo(temporary ?? Path.GetTempPath()).EnumerateDirectories())
            {
                if (!Own().IsMatch(folder.Name) || folder.LinkTarget != null || folder.LastWriteTimeUtc >= before) continue;
                try
                {
                    folder.Delete(recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Someone else's, or in use. Tried again at the next launch.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // Merged text, a message for a hook, a question to Git, and the working tree of a merge into the next stage.
    [GeneratedRegex("^(repolark-(merge|message)-[A-Za-z0-9]{6}|RepoLark-probe-[A-Za-z0-9]{6}|RepoLark-merge-[0-9a-f]{32})$")]
    private static partial Regex Own();
}
