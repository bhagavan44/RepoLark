using System.Diagnostics;
using System.Text;

namespace RepoLark.IntegrationTests;

internal sealed class RepositoryFixture : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-");

    public string Root => _root.FullName;

    // When the next commands say they happen.
    public string Date { get; set; } = FirstDate;

    private const string FirstDate = "2025-01-01T00:00:00Z";

    // The same first commit for every test, made by Git once. Each test gets files of its own.
    private static readonly GitRepositoryTemplate First = new();
    private static readonly Lock FirstLock = new();

    public void Initialize()
    {
        if (Date != FirstDate) Create();
        else lock (FirstLock) First.Initialize(Root, Create);
    }

    private void Create()
    {
        Run("init", "--initial-branch=main", "--object-format=sha1", "--template=");
        File.WriteAllText(Path.Combine(_root.FullName, "hello world.txt"), "first\n");
        Run("add", "--", "hello world.txt");
        Run("commit", "-m", "Initial fixture");
    }

    public string Run(params string[] arguments) => RunExpecting(0, arguments);

    public string RunExpecting(int exitCode, params string[] arguments) => Execute(exitCode, null, arguments);

    public void Import(string data) => Execute(0, data, ["fast-import", "--quiet"]);

    private string Execute(int exitCode, string? input, string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = _root.FullName,
            UseShellExecute = false,
            RedirectStandardInput = input != null,
            // Git reads UTF-8. On Windows the default is the console's code page, which garbles other letters.
            StandardInputEncoding = input != null ? new UTF8Encoding(false) : null,
            RedirectStandardOutput = true
        };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(key);
        }

        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_TEST_FSYNC"] = "0";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_root.FullName, "empty.gitconfig");
        foreach (var role in new[] { "AUTHOR", "COMMITTER" })
        {
            start.Environment[$"GIT_{role}_NAME"] = "Fixture";
            start.Environment[$"GIT_{role}_EMAIL"] = "test@example.invalid";
            start.Environment[$"GIT_{role}_DATE"] = Date;
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        if (input != null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(exitCode, process.ExitCode);
        return output.TrimEnd();
    }

    public void Dispose()
    {
        // A closed window kills its Git processes without waiting for them to exit. Until they have,
        // Windows refuses to delete the folder they were started in.
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                // Git objects can be read-only on Windows.
                if (OperatingSystem.IsWindows())
                {
                    foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories))
                        if (file.IsReadOnly) file.IsReadOnly = false;
                }

                _root.Delete(recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && waited.Elapsed < TimeSpan.FromSeconds(10))
            {
                Thread.Sleep(100);
            }
        }
    }
}
