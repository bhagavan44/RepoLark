using System.Diagnostics;
using System.Text;

namespace RepoLark.Tests;

// Hooks and stand-ins for programs that a test runs right after writing them.
internal static class ShellScript
{
    // Another test may start a process at any moment, and the copy of this one that does it holds every file open here
    // until it runs the program. Were the script open for writing here then, running it would fail with "Text file
    // busy". So a shell writes it, and nothing in this process ever has it open.
    public static void Write(string path, string body)
    {
        var text = "#!/bin/sh\n" + body.TrimEnd('\n') + "\n";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(path, text); // Git brings a shell that runs it from there.
            return;
        }
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true };
        foreach (var argument in new[] { "-c", "cat > \"$1\" && chmod 700 \"$1\"", "sh", path }) start.ArgumentList.Add(argument);
        using var shell = Process.Start(start)!;
        shell.StandardInput.BaseStream.Write(Encoding.UTF8.GetBytes(text));
        shell.StandardInput.Close();
        shell.WaitForExit();
        if (shell.ExitCode != 0) throw new IOException($"Could not write {path}.");
    }
}
