using System.ComponentModel;
using System.Diagnostics;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

public sealed class ProgramLauncher : IProgramLauncher
{
    // Only full entries of PATH are searched, so that a program in a repository is never taken for a tool.
    public string? Find(string program)
    {
        if (Path.IsPathFullyQualified(program)) return File.Exists(program) ? program : null;
        if (OperatingSystem.IsWindows() && program == "Code.exe")
        {
            // The installer adds bin to PATH. Use the executable beside bin, never the batch script.
            if (Find("code.cmd") is { } script && Directory.GetParent(script)?.Parent is { } install)
            {
                var executable = Path.Combine(install.FullName, program);
                if (File.Exists(executable)) return executable;
            }
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var system = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (var folder in new[] { Path.Combine(local, "Programs"), system })
            {
                var executable = Path.Combine(folder, "Microsoft VS Code", program);
                if (Path.IsPathFullyQualified(executable) && File.Exists(executable)) return executable;
            }
        }
        return (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, program))
            .FirstOrDefault(Runnable);
    }

    public void Start(ProgramStart start)
    {
        using var process = Process.Start(Prepare(start));
    }

    public string Read(ProgramStart start)
    {
        var info = Prepare(start);
        info.RedirectStandardOutput = true;
        using var process = Process.Start(info) ?? throw new IOException($"Cannot start {start.Program}.");
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
        {
            process.Kill(entireProcessTree: true);
            throw new IOException($"{Path.GetFileName(start.Program)} did not answer.");
        }
        return output.GetAwaiter().GetResult();
    }

    internal static ProcessStartInfo Prepare(ProgramStart start)
    {
        var info = new ProcessStartInfo(start.Program)
        {
            UseShellExecute = start.UseShell,
            WorkingDirectory = start.WorkingDirectory
        };
        if (start.Verb != null) info.Verb = start.Verb;
        if (start.CommandLine != null) info.Arguments = start.CommandLine;
        else foreach (var argument in start.Arguments) info.ArgumentList.Add(argument);
        return info;
    }

    private static bool Runnable(string path)
    {
        if (!File.Exists(path)) return false;
        if (OperatingSystem.IsWindows()) return true;
        try
        {
            return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
