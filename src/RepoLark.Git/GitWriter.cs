using System.Diagnostics;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitWriter(string executable) : IRepositoryWriter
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

    public Task StageHunkAsync(Repository trustedRoot, FileChange file, DiffHunk hunk, CancellationToken token) =>
        // A file Git does not know yet is one hunk, and only "add" applies the file's line ending rules to it.
        file.Untracked || file.Code == ".A" ? StageAsync(trustedRoot, [file], token)
            : HunkAsync(trustedRoot, file, hunk, staged: false, token);

    public Task UnstageHunkAsync(Repository trustedRoot, FileChange file, DiffHunk hunk, CancellationToken token) =>
        HunkAsync(trustedRoot, file, hunk, staged: true, token);

    // Reads the diff again, so that only a hunk the file still has is applied, then changes the index alone.
    private async Task HunkAsync(Repository repository, FileChange file, DiffHunk hunk, bool staged,
        CancellationToken token)
    {
        Check([file.Path, file.OriginalPath ?? file.Path]);
        var diff = await new GitReader(Executable).DiffBytesAsync(Root(repository), file, staged, ignoreSpacing: false, token);
        var patch = PatchBuilder.Read(diff).Build(hunk, reverse: staged) ?? throw new StaleDiffException();
        // The user's apply settings could rewrite spacing on the way into the index.
        await RunAsync(repository, patch, token, ["-c", "apply.ignoreWhitespace=no", "apply", "--cached",
            "--whitespace=nowarn", .. staged ? new[] { "--reverse" } : [], "-"]);
    }

    // The message goes in on standard input, so none of it is read as an option.
    public Task CommitAsync(Repository trustedRoot, string message, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return RunAsync(trustedRoot, Encoding.UTF8.GetBytes(message), token, "commit", "--quiet", "--file=-");
    }

    // Paths go in on standard input, which has no length limit, and are never read as patterns.
    private Task PathsAsync(Repository repository, IReadOnlyList<FileChange> files, int side, CancellationToken token,
        params string[] command)
    {
        // With no paths, both commands would take the whole working tree.
        if (files.Count == 0) return Task.CompletedTask;
        var paths = files.SelectMany(file => file.OriginalPath != null && file.Code[side] == 'R'
            ? new[] { file.OriginalPath, file.Path } : [file.Path]).ToArray();
        Check(paths);
        return RunAsync(repository, Encoding.UTF8.GetBytes(string.Join('\0', paths) + '\0'), token,
            ["--literal-pathspecs", .. command, "--pathspec-from-file=-", "--pathspec-file-nul"]);
    }

    // A name that is not valid UTF-8 cannot be passed back to Git as it was.
    private static void Check(IEnumerable<string> paths)
    {
        if (paths.Any(path => path.Length == 0 || path.Contains('\uFFFD') || path.Contains('\0')))
            throw new InvalidDataException("A file name cannot be passed to Git.");
    }

    private static string Root(Repository repository)
    {
        var root = repository.RootPath;
        if (!Path.IsPathFullyQualified(root) || !Path.Exists(Path.Combine(root, ".git")))
            throw new DirectoryNotFoundException("Select a Git working tree root.");
        return root;
    }

    private Task RunAsync(Repository repository, byte[] input, CancellationToken token, params string[] arguments) =>
        RunAsync(repository, input, token, result: null, arguments);

    // With a result, what Git writes on standard output is kept there whole, for reading files back.
    private Task RunAsync(Repository repository, byte[] input, CancellationToken token, MemoryStream? result,
        string[] arguments) =>
        Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            var root = Root(repository);
            if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable))
                throw new FileNotFoundException("Git Executable unavailable.");

            using var process = Process.Start(GitProcess.Prepare(Executable, root, arguments))
                ?? throw new IOException("Cannot start Git.");
            using var registration = token.Register(() => GitProcess.Stop(process));
            var errors = GitMessage.ReadAsync(process.StandardError.BaseStream);
            // Git says why on standard output when there is nothing to commit.
            Task<string> output;
            Task copied = Task.CompletedTask;
            if (result == null) output = GitMessage.ReadAsync(process.StandardOutput.BaseStream);
            else
            {
                output = Task.FromResult("");
                copied = process.StandardOutput.BaseStream.CopyToAsync(result, token);
            }
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(input);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Git stopped reading. Its exit code and message say why.
            }
            await copied;
            await process.WaitForExitAsync();
            await Task.WhenAny(Task.WhenAll(errors, output), Task.Delay(Drain));
            token.ThrowIfCancellationRequested();
            if (process.ExitCode == 0) return;
            var detail = errors.IsCompletedSuccessfully ? errors.Result : "";
            if (detail.Length == 0 && output.IsCompletedSuccessfully) detail = output.Result;
            throw new GitException("Git command failed.", detail);
        }, token);
}
