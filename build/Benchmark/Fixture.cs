using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace RepoLark.Benchmark;

// Repositories made for one run, away from the user's Git settings, and gone after it.
internal sealed class Fixture : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-benchmark-");

    public Fixture(int commits, int files, int repositories)
    {
        // For Git started here and for Git started by the app.
        foreach (var (name, value) in new[] { ("GIT_CONFIG_NOSYSTEM", "1"), ("GIT_CONFIG_GLOBAL", OperatingSystem.IsWindows() ? "NUL" : "/dev/null"),
                     ("GIT_TERMINAL_PROMPT", "0") })
            Environment.SetEnvironmentVariable(name, value);
        Large = Path.Combine(_root.FullName, "large");
        Import(Large, commits, files);
        Small = Enumerable.Range(0, repositories).Select(i => Path.Combine(_root.FullName, "small", $"project-{i:00}")).ToArray();
        foreach (var folder in Small)
        {
            Import(folder, 20, 20);
            File.WriteAllText(Path.Combine(folder, "note.txt"), "new\n");
        }
        // Written pages stay in memory until they are on disk, whatever is asked of them.
        if (!OperatingSystem.IsWindows()) Process.Start("sync").WaitForExit();
    }

    public string Folder => _root.FullName;
    public string Large { get; }
    public string[] Small { get; }

    // A straight history with one merge, whose sides are rows 201 and 202: the first page ends between them.
    private static void Import(string folder, int commits, int files)
    {
        Directory.CreateDirectory(folder);
        Git(folder, "init", "--quiet", "--template=", "--initial-branch=main", "--object-format=sha1");
        Git(folder, "config", "core.autocrlf", "false");
        var merge = commits > 202 ? commits - 199 : -1;
        var data = new StringBuilder("blob\nmark :1\ndata 5\ntest\n\n");
        for (var i = 1; i <= commits; i++)
        {
            data.Append($"commit refs/heads/main\nmark :{i + 1}\ncommitter Avery Chen <avery@example.invalid> {1700000000 + i} +0000\ndata 5\nrow {i % 10}\n");
            if (i > 1) data.Append($"from :{(i == merge - 1 ? i - 1 : i)}\n");
            if (i == merge) data.Append($"merge :{i - 1}\n");
            if (i == 1)
                for (var j = 0; j < files; j++) data.Append($"M 100644 :1 files/{j % 100:D2}/{j:D5}.txt\n");
            data.Append('\n');
        }
        var start = Start(folder, "fast-import", "--quiet");
        start.RedirectStandardInput = true;
        using var process = Process.Start(start)!;
        process.StandardInput.BaseStream.Write(Encoding.ASCII.GetBytes(data.ToString()));
        process.StandardInput.Close();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("git fast-import failed.");
        Git(folder, "reset", "--quiet", "--hard", "HEAD");
    }

    private static ProcessStartInfo Start(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    public static byte[] Git(string folder, params string[] arguments)
    {
        var start = Start(folder, arguments);
        start.RedirectStandardOutput = true;
        using var process = Process.Start(start)!;
        using var output = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        return process.ExitCode == 0 ? output.ToArray() : throw new InvalidOperationException($"git {arguments[0]} failed.");
    }

    // Asks Linux to forget the contents of these files, which any owner may do. What it knows of names, sizes and
    // times stays, as do pages another process has mapped. Elsewhere nothing is dropped.
    public static bool Forget(string folder)
    {
        if (!OperatingSystem.IsLinux()) return false;
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            using var handle = File.OpenHandle(file);
            if (posix_fadvise((int)handle.DangerousGetHandle(), 0, 0, 4) != 0) return false; // POSIX_FADV_DONTNEED
        }
        return true;
    }

    [DllImport("libc")]
    private static extern int posix_fadvise(int file, long offset, long length, int advice);

    public void Dispose()
    {
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories))
            if (file.IsReadOnly) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }
}
