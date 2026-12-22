using System.ComponentModel;
using System.Diagnostics;

namespace RepoLark.Git;

// How every Git command starts and stops.
internal static class GitProcess
{
    // keep names GIT_ variables that the command needs, such as the user's SSH command for network work.
    public static ProcessStartInfo Prepare(string executable, string directory, IEnumerable<string> arguments,
        params string[] keep)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        // An inherited GIT_DIR or GIT_INDEX_FILE would point the command somewhere else.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)
                     && !keep.Contains(k, StringComparer.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    public static void Stop(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) when (process.HasExited) { }
    }
}
