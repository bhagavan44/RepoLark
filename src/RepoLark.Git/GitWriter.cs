using System.Diagnostics;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed class GitWriter(string executable) : IRepositoryWriter
{
    // Settings can change the program. A command already running keeps the one it started with.
    public string Executable { get; set; } = executable;

    // A hook can leave a process running that still holds Git's pipes. Its output is not worth waiting for.
    private static readonly TimeSpan Drain = TimeSpan.FromSeconds(2);

    // Takes the files as they are now, including deletions.
    public Task StageAsync(Repository trustedRoot, IReadOnlyList<FileChange> files, CancellationToken token) =>
        PathsAsync(trustedRoot, files, 1, token, "add", "--all");

    // Puts the index back to HEAD for these files. Before the first commit that removes them from the index.
    public Task UnstageAsync(Repository trustedRoot, IReadOnlyList<FileChange> files, CancellationToken token) =>
        PathsAsync(trustedRoot, files, 0, token, "reset", "--quiet");

    // The message goes in on standard input, so none of it is read as an option.
    public Task CommitAsync(Repository trustedRoot, string message, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return RunAsync(trustedRoot, message, token, "commit", "--quiet", "--file=-");
    }

    // Paths go in on standard input, which has no length limit, and are never read as patterns.
    private Task PathsAsync(Repository repository, IReadOnlyList<FileChange> files, int side, CancellationToken token,
        params string[] command)
    {
        // With no paths, both commands would take the whole working tree.
        if (files.Count == 0) return Task.CompletedTask;
        var paths = files.SelectMany(file => file.OriginalPath != null && file.Code[side] == 'R'
            ? new[] { file.OriginalPath, file.Path } : [file.Path]).ToArray();
        // A name that is not valid UTF-8 cannot be passed back to Git as it was.
        if (paths.Any(path => path.Length == 0 || path.Contains('\uFFFD') || path.Contains('\0')))
            throw new InvalidDataException("A file name cannot be passed to Git.");
        return RunAsync(repository, string.Join('\0', paths) + '\0', token,
            ["--literal-pathspecs", .. command, "--pathspec-from-file=-", "--pathspec-file-nul"]);
    }

    private Task RunAsync(Repository repository, string input, CancellationToken token, params string[] arguments) =>
        Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            var root = repository.RootPath;
            if (!Path.IsPathFullyQualified(root) || !Path.Exists(Path.Combine(root, ".git")))
                throw new DirectoryNotFoundException("Select a Git working tree root.");
            if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable))
                throw new FileNotFoundException("Git Executable unavailable.");

            using var process = Process.Start(GitProcess.Prepare(Executable, root, arguments))
                ?? throw new IOException("Cannot start Git.");
            using var registration = token.Register(() => GitProcess.Stop(process));
            var errors = GitMessage.ReadAsync(process.StandardError.BaseStream);
            // Git says why on standard output when there is nothing to commit.
            var output = GitMessage.ReadAsync(process.StandardOutput.BaseStream);
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(input));
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Git stopped reading. Its exit code and message say why.
            }
            await process.WaitForExitAsync();
            await Task.WhenAny(Task.WhenAll(errors, output), Task.Delay(Drain));
            token.ThrowIfCancellationRequested();
            if (process.ExitCode == 0) return;
            var detail = errors.IsCompletedSuccessfully ? errors.Result : "";
            if (detail.Length == 0 && output.IsCompletedSuccessfully) detail = output.Result;
            throw new GitException("Git command failed.", detail);
        }, token);
}
