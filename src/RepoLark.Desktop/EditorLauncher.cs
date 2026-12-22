using System.ComponentModel;
using System.Diagnostics;

namespace RepoLark.Desktop;

// Opens a file to be edited. A file from another branch is never opened the way a double click would,
// which runs a script instead of showing it.
internal static class EditorLauncher
{
    public static void Open(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                // The "edit" action of the file's type. Most types have none.
                using var edit = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "edit" });
            }
            catch (Win32Exception)
            {
                Start(Path.Combine(Environment.SystemDirectory, "notepad.exe"), path);
            }
        }
        // -t is the default text editor.
        else if (OperatingSystem.IsMacOS()) Start("/usr/bin/open", "-t", path);
        else
        {
            var editor = Output("xdg-mime", "query", "default", "text/plain");
            if (editor.Length == 0) throw new IOException("No text editor was found.");
            Start("gtk-launch", editor, path);
        }
    }

    private static void Start(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments));
    }

    private static string Output(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true })
            ?? throw new IOException($"Cannot start {program}.");
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return output;
    }
}
