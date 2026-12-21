using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed class GitReader(string executable) : IRepositoryReader
{
    public static string? Discover()
    {
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        string[] defaults = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd"),
               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd")]
            : ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"];
        foreach (var directory in directories.Concat(defaults))
        {
            var path = directory.Trim('"');
            if (!Path.IsPathFullyQualified(path)) continue;
            var candidate = Path.Combine(path, OperatingSystem.IsWindows() ? "git.exe" : "git");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public async Task<string> VersionAsync(CancellationToken token)
    {
        var bytes = await RunAsync(Path.GetDirectoryName(executable)!, token, "--version");
        var version = Encoding.UTF8.GetString(bytes).Trim();
        if (!version.StartsWith("git version ", StringComparison.Ordinal)) throw new InvalidDataException();
        return version[12..];
    }

    public Task<RepositoryStatus> ReadAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var output = await RunAsync(root, token, "--no-optional-locks", "-c", "core.fsmonitor=false",
                "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all");
            return StatusParser.Parse(output, token);
        }, token);

    private static string ValidateRoot(Repository repository)
    {
        var root = repository.RootPath;
        if (!Path.IsPathFullyQualified(root) || !Path.Exists(Path.Combine(root, ".git")))
            throw new DirectoryNotFoundException("Select a Git working tree root.");
        return root;
    }

    public Task<HistoryPage> HistoryAsync(Repository trustedRoot, string head, int skip, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            ArgumentOutOfRangeException.ThrowIfNegative(skip);
            if (!IsId(head)) throw new InvalidDataException();
            var current = await RunAsync(root, token, "rev-parse", "--verify", "HEAD");
            if (Encoding.ASCII.GetString(current).Trim() != head)
                throw new IOException("HEAD changed.");

            var output = await RunAsync(root, token, "--no-pager", "log", "--topo-order", "--no-color",
                "--no-show-signature", "--no-notes", "--no-patch", "--encoding=UTF-8", "-z",
                "--format=%H%x00%P%x00%an%x00%as%x00%s", $"--skip={skip}",
                $"--max-count={HistoryPage.Size + 1}", head, "--");
            var fields = Encoding.UTF8.GetString(output).Split('\0');
            if (fields[^1] != "" || (fields.Length - 1) % 5 != 0) throw new InvalidDataException();
            var commits = new List<Commit>();
            for (int i = 0; i < fields.Length - 1; i += 5)
            {
                token.ThrowIfCancellationRequested();
                if (commits.Count == HistoryPage.Size) break;
                var parents = fields[i + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (!IsId(fields[i]) || !parents.All(IsId)) throw new InvalidDataException();
                commits.Add(new(fields[i], parents, fields[i + 2], fields[i + 3], fields[i + 4]));
            }
            return new HistoryPage(commits, fields.Length - 1 > HistoryPage.Size * 5)
            {
                LabelsById = skip == 0 ? await ReadLabelsAsync(root, token) : null
            };
        }, token);

    private async Task<IReadOnlyDictionary<string, string>> ReadLabelsAsync(string root, CancellationToken token)
    {
        var output = await RunAsync(root, token, "for-each-ref", "--sort=refname",
            "--format=%(objectname)%00%(*objectname)%00%(refname)%00%(symref)",
            "refs/heads", "refs/remotes", "refs/tags");
        var labels = new Dictionary<string, List<string>>();
        foreach (var line in Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            var fields = line.TrimEnd('\r').Split('\0');
            if (fields.Length != 4) throw new InvalidDataException();
            if (fields[3].Length != 0) continue; // Skip aliases such as origin/HEAD.
            var id = fields[1].Length == 0 ? fields[0] : fields[1]; // Peel annotated tags.
            if (!IsId(id)) throw new InvalidDataException();
            var label = fields[2].Split('/', 3) switch
            {
                ["refs", "heads", var name] => $"Branch {name}",
                ["refs", "remotes", var name] => $"Remote {name}",
                ["refs", "tags", var name] => $"Tag {name}",
                _ => throw new InvalidDataException()
            };
            if (!labels.TryGetValue(id, out var names)) labels[id] = names = [];
            names.Add(label);
        }
        return labels.ToDictionary(pair => pair.Key, pair => string.Join(" · ", pair.Value));
    }

    private static string[] Revisions(Commit commit, string? baseId)
    {
        if (!IsId(commit.Id) || !commit.Parents.All(IsId)) throw new InvalidDataException();
        if (baseId != null && !IsId(baseId)) throw new InvalidDataException();
        var from = baseId ?? commit.Parents.FirstOrDefault();
        return from == null ? [commit.Id] : [from, commit.Id];
    }

    public Task<string> CommitDiffAsync(Repository trustedRoot, Commit commit, FileChange file, CancellationToken token,
        string? baseId = null) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            string[] paths = file.OriginalPath == null ? [file.Path] : [file.OriginalPath, file.Path];
            var output = await RunLimitedAsync(root, token, 2 * 1024 * 1024,
                ["--literal-pathspecs", "diff-tree", "--root", "-r", "--no-commit-id", "-p", "-M",
                 "--no-color", "--no-ext-diff", "--no-textconv", .. Revisions(commit, baseId), "--", .. paths]);
            return Encoding.UTF8.GetString(output);
        }, token);

    public Task<IReadOnlyList<FileChange>> CommitFilesAsync(Repository trustedRoot, Commit commit, CancellationToken token,
        string? baseId = null) =>
        Task.Run<IReadOnlyList<FileChange>>(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var revisions = Revisions(commit, baseId);
            var output = await RunAsync(root, token, ["diff-tree", "--root", "-r", "--no-commit-id",
                "--name-status", "-z", "-M", "--no-ext-diff", "--no-textconv", .. revisions, "--"]);
            var fields = Encoding.UTF8.GetString(output).Split('\0');
            if (fields[^1].Length != 0) throw new InvalidDataException();
            var files = new List<FileChange>();
            int index = 0;
            string Next()
            {
                if (index >= fields.Length - 1 || fields[index].Length == 0) throw new InvalidDataException();
                return fields[index++];
            }
            while (index < fields.Length - 1)
            {
                token.ThrowIfCancellationRequested();
                var action = Next()[0];
                var original = action is 'R' or 'C' ? Next() : null;
                files.Add(new(Next(), $"{action}.", original));
            }
            return files;
        }, token);

    private static bool IsId(string value) => value.Length is 40 or 64 && value.All(char.IsAsciiHexDigit);

    private Task<byte[]> RunAsync(string directory, CancellationToken token, params string[] arguments) =>
        RunLimitedAsync(directory, token, 16 * 1024 * 1024, arguments);

    private async Task<byte[]> RunLimitedAsync(string directory, CancellationToken token, int limit, string[] arguments)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new FileNotFoundException("Git executable unavailable.");

        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new IOException("Cannot start Git.");
        process.StandardInput.Close();
        void Stop()
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) when (process.HasExited) { }
        }

        using var registration = token.Register(Stop);
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var output = new MemoryStream();
        var buffer = new byte[65536];
        int size;
        while ((size = await process.StandardOutput.BaseStream.ReadAsync(buffer)) > 0)
        {
            if (output.Length + size > limit)
            {
                Stop();
                await process.WaitForExitAsync();
                await errors;
                throw new InvalidDataException($"Git output exceeded {limit / 1024 / 1024} MiB.");
            }
            output.Write(buffer, 0, size);
        }
        await Task.WhenAll(errors, process.WaitForExitAsync());
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new IOException("Git command failed.");
        return output.ToArray();
    }
}
