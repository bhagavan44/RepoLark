using System.Diagnostics;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Makes a repository in an empty folder.
public sealed class GitInitializer : IRepositoryInitializer
{
    private readonly string? _globalFile;

    public GitInitializer(string executable) => Executable = executable;

    // For tests, which must not depend on the user's own config.
    internal GitInitializer(string executable, string globalFile) : this(executable) => _globalFile = globalFile;

    // Settings can change the program. A command already running keeps the one it started with.
    public string Executable { get; set; }

    // For tests: runs once the repository is made, before it is moved into place.
    internal Action? Prepared { get; set; }

    // Run beside Git itself, which is never inside a repository whose config could apply.
    private string Neutral => Path.GetDirectoryName(Executable)!;

    public async Task<string> DefaultBranchAsync(CancellationToken token)
    {
        // Exit code 1 says it is not set.
        var name = (await RunAsync(Neutral, token, 1, "config", "--get", "init.defaultBranch")).Trim();
        return name.Length > 0 ? name : "main";
    }

    public Task InitializeAsync(NewRepository repository, CancellationToken token) => Task.Run(async () =>
    {
        var (folder, branch) = (repository.Folder, repository.Branch);
        if (!WorkflowRules.IsBranchName(branch) || BranchPattern.IsPattern(branch))
            throw new RefusedException($"Git does not allow a branch named {branch}.");
        if (!Path.IsPathFullyQualified(folder)) throw new InvalidDataException("Choose a folder.");
        await RunAsync(Neutral, token, 0, "check-ref-format", "refs/heads/" + branch);
        repository.Verify?.Invoke();

        // Made inside the folder and then moved into place, so a failed or stopped run leaves nothing behind.
        var name = $".repolark-{Guid.NewGuid():N}";
        var pending = Path.Combine(folder, name);
        Directory.CreateDirectory(pending);
        try
        {
            await RunAsync(pending, token, 0, "init", "--quiet");
            // "init --initial-branch" needs a newer Git than the oldest that RepoLark works with.
            await RunAsync(pending, token, 0, "symbolic-ref", "HEAD", "refs/heads/" + branch);
            Prepared?.Invoke();
            token.ThrowIfCancellationRequested();
            if (Directory.EnumerateFileSystemEntries(folder).Any(entry => Path.GetFileName(entry) != name))
                throw new RefusedException("Something else was put in the folder just now, so no repository was made.");
            Directory.Move(Path.Combine(pending, ".git"), Path.Combine(folder, ".git"));
        }
        finally
        {
            Delete(pending);
        }
    }, token);

    private static void Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Why the run failed matters more than a leftover folder.
        }
    }

    private async Task<string> RunAsync(string directory, CancellationToken token, int alsoAllowed, params string[] arguments)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable))
            throw new FileNotFoundException("Git executable unavailable.");
        var start = GitProcess.Prepare(Executable, directory, arguments);
        start.StandardOutputEncoding = Encoding.UTF8;
        if (_globalFile != null)
        {
            start.Environment["GIT_CONFIG_GLOBAL"] = _globalFile;
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        }
        using var process = Process.Start(start) ?? throw new IOException("Cannot start Git.");
        process.StandardInput.Close();
        using var registration = token.Register(() => GitProcess.Stop(process));
        var errors = GitMessage.ReadAsync(process.StandardError.BaseStream);
        var output = await process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        await process.WaitForExitAsync(CancellationToken.None);
        var detail = await errors;
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 && process.ExitCode != alsoAllowed)
            throw new GitException("Git command failed.", detail) { ExitCode = process.ExitCode };
        return output;
    }
}
