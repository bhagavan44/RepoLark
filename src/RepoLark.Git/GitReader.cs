using System.Diagnostics;
using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitReader(string executable) : IRepositoryReader
{
    // Settings can change the program. A command already running keeps the one it started with.
    public string Executable { get; set; } = executable;

    public static string? Discover() => Installed().FirstOrDefault();

    // Every Git on PATH, then in the usual install places, which an app opened from the desktop can lack on PATH.
    public static IEnumerable<string> Installed() => Installed(Environment.GetEnvironmentVariable("PATH"));

    internal static IEnumerable<string> Installed(string? searchPath)
    {
        var directories = (searchPath ?? "").Split(Path.PathSeparator);
        string[] defaults = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd"),
               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Git", "cmd"),
               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd")]
            : ["/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin", "/usr/bin"];
        foreach (var directory in directories.Concat(defaults))
        {
            var path = directory.Trim('"');
            if (!Path.IsPathFullyQualified(path)) continue;
            var candidate = Path.Combine(path, OperatingSystem.IsWindows() ? "git.exe" : "git");
            if (File.Exists(candidate)) yield return candidate;
        }
    }

    public async Task<string> VersionAsync(CancellationToken token)
    {
        var bytes = await ProbeAsync("--version", token);
        var version = Encoding.UTF8.GetString(bytes).Trim();
        if (!version.StartsWith("git version ", StringComparison.Ordinal)) throw new InvalidDataException();
        return version[12..];
    }

    // Neither probe needs a working tree. In particular the chosen executable can live in a repository.
    private async Task<byte[]> ProbeAsync(string argument, CancellationToken token)
    {
        var directory = Directory.CreateTempSubdirectory("RepoLark-probe-");
        try { return await RunAsync(directory.FullName, token, argument); }
        finally { directory.Delete(); }
    }

    internal static string? MissingCommand(string output)
    {
        var commands = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        string[] required = ["status", "rev-parse", "log", "diff", "add", "reset", "commit", "switch", "worktree"];
        return required.FirstOrDefault(name => !commands.Contains(name));
    }

    public async Task<string?> MissingCommandAsync(CancellationToken token) =>
        MissingCommand(Encoding.UTF8.GetString(await ProbeAsync("--list-cmds=builtins", token)));

    public Task<RepositoryStatus> ReadAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            // Git can work somewhere else: core.worktree moves the files, and an incomplete .git makes it use a
            // repository further up. At the top of its own working tree it answers only "true".
            var place = Encoding.UTF8.GetString(await RunAsync(root, token,
                "rev-parse", "--is-inside-work-tree", "--show-cdup"));
            if (place.TrimEnd('\r', '\n') != "true")
                throw new RepositoryRefusedException(
                    "Git would not work on the files in this folder. Check that .git is complete and core.worktree is unset.");
            if (trustedRoot.VerifyGitTarget is { } verify)
            {
                trustedRoot.Verify?.Invoke();
                var paths = Encoding.UTF8.GetString(await RunAsync(root, token, "rev-parse",
                    "--show-toplevel", "--absolute-git-dir", "--git-common-dir")).TrimEnd('\r', '\n').Split('\n');
                if (paths.Length != 3 || paths.Any(string.IsNullOrWhiteSpace))
                    throw new RepositoryRefusedException("Git reported ambiguous working tree paths.");
                string Absolute(int i) => Path.GetFullPath(paths[i].TrimEnd('\r'), root);
                verify(new(Absolute(0), Absolute(1), Absolute(2)));
                trustedRoot.Verify?.Invoke();
            }
            var output = await RunAsync(root, token, "--no-optional-locks", "-c", "core.fsmonitor=false",
                "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all");
            return StatusParser.Parse(output, token);
        }, token);

    public Task<RepositorySummary> SummaryAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run(async () =>
        {
            var status = await ReadAsync(trustedRoot, token);
            var root = trustedRoot.RootPath;
            var remotes = Encoding.UTF8.GetString(await RunAsync(root, token, "remote", "-v"));
            var last = status.Head == null ? null : ParseTime(Encoding.ASCII.GetString(await RunAsync(root, token,
                "--no-pager", "log", "-1", "--no-color", "--no-show-signature", "--no-patch", "--format=%cI", status.Head, "--")).Trim());
            return new RepositorySummary(status, FindRemoteHost(remotes, status.Upstream), last);
        }, token);

    // Each line is a name, a tab, a URL and "(fetch)" or "(push)". The upstream's remote wins, then origin, then the first.
    private static string? FindRemoteHost(string remotes, string? upstream)
    {
        var fetch = remotes.Split('\n').Select(line => line.TrimEnd('\r').Split('\t', 2))
            .Where(parts => parts.Length == 2 && parts[1].Contains(" (fetch)"))
            .Select(parts => (Name: parts[0], Url: parts[1][..parts[1].LastIndexOf(" (fetch)", StringComparison.Ordinal)])).ToArray();
        if (fetch.Length == 0) return null;
        var url = fetch.Where(r => upstream?.StartsWith(r.Name + "/", StringComparison.Ordinal) == true)
            .OrderByDescending(r => r.Name.Length).Concat(fetch.Where(r => r.Name == "origin")).Append(fetch[0]).First().Url;
        return RemoteHost.FromUrl(url);
    }

    private static DateTimeOffset? ParseTime(string value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    private static string ValidateRoot(Repository repository)
    {
        repository.Verify?.Invoke();
        var root = repository.RootPath;
        if (!Path.IsPathFullyQualified(root) || !Path.Exists(Path.Combine(root, ".git")))
            throw new DirectoryNotFoundException("Select a Git working tree root.");
        return root;
    }

    public Task<IReadOnlyList<Commit>> IncomingAsync(Repository trustedRoot, string head, string upstream,
        CancellationToken token) =>
        Task.Run<IReadOnlyList<Commit>>(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            if (!IsId(head) || !IsId(upstream)) throw new InvalidDataException();
            return await LogAsync(root, token, $"--max-count={IRepositoryReader.IncomingLimit}", $"{head}..{upstream}");
        }, token);

    private async Task<List<Commit>> LogAsync(string root, CancellationToken token, params string[] range)
    {
        var output = await RunAsync(root, token, ["--no-pager", "log", "--topo-order", "--no-color",
            "--no-show-signature", "--no-notes", "--no-patch", "--encoding=UTF-8", "-z",
            "--format=%H%x00%P%x00%an%x00%as%x00%aI%x00%s", .. range, "--"]);
        var fields = Encoding.UTF8.GetString(output).Split('\0');
        if (fields[^1] != "" || (fields.Length - 1) % 6 != 0) throw new InvalidDataException();
        var commits = new List<Commit>();
        for (int i = 0; i < fields.Length - 1; i += 6)
        {
            token.ThrowIfCancellationRequested();
            var parents = fields[i + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!IsId(fields[i]) || !parents.All(IsId)) throw new InvalidDataException();
            commits.Add(new(fields[i], parents, fields[i + 2], fields[i + 3], fields[i + 5]) { When = ParseTime(fields[i + 4]) });
        }
        return commits;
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

            var commits = await LogAsync(root, token, $"--skip={skip}", $"--max-count={HistoryPage.Size + 1}", head);
            var more = commits.Count > HistoryPage.Size;
            if (more) commits.RemoveAt(HistoryPage.Size);
            return new HistoryPage(commits, more)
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

    public Task<string> WorkingDiffAsync(Repository trustedRoot, FileChange file, bool staged, CancellationToken token,
        bool ignoreSpacing = false) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            if (file.Untracked) return await NewFileDiffAsync(root, file.Path, token);
            return Encoding.UTF8.GetString(await DiffBytesAsync(root, file, staged, ignoreSpacing, token));
        }, token);

    // The staged or unstaged diff as Git writes it. The writer applies hunks of it, so the user's diff settings
    // must not change its shape.
    internal Task<byte[]> DiffBytesAsync(string root, FileChange file, bool staged, bool ignoreSpacing,
        CancellationToken token)
    {
        string[] paths = staged && file.OriginalPath != null ? [file.OriginalPath, file.Path] : [file.Path];
        return RunLimitedAsync(root, token, 2 * 1024 * 1024,
            ["--no-optional-locks", "--literal-pathspecs", "-c", "core.fsmonitor=false", .. Plain, "diff",
             .. staged ? new[] { "--cached", "-M" } : [], .. Shape, .. ignoreSpacing ? new[] { "-w" } : [], "--", .. paths]);
    }

    private static readonly string[] Plain = ["-c", "diff.suppressBlankEmpty=false"];

    private static readonly string[] Shape =
        ["-p", "-U3", "--inter-hunk-context=0", "--src-prefix=a/", "--dst-prefix=b/", "--submodule=short",
         "--no-color", "--no-ext-diff", "--no-textconv"];

    // Git has no diff for an untracked file, so compare it with nothing. Git does the reading, which shows a
    // symlink's target rather than following it out of the repository.
    private async Task<string> NewFileDiffAsync(string root, string path, CancellationToken token)
    {
        if (path.EndsWith('/')) return ""; // A nested repository is listed as a folder.
        var output = await RunLimitedAsync(root, token, 2 * 1024 * 1024,
            ["--no-optional-locks", "-c", "core.fsmonitor=false", .. Plain, "diff", "--no-index", .. Shape, "--",
             "/dev/null", path == "-" ? "./-" : path], comparing: true);
        return Encoding.UTF8.GetString(output);
    }

    public Task<RepositoryRefs> RefsAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var output = await RunAsync(root, token, "for-each-ref", "--sort=refname",
                "--format=%(HEAD)%00%(refname)%00%(symref)%00%(objecttype) %(objectname)%00%(*objecttype) %(*objectname)", "refs/heads", "refs/remotes", "refs/tags");
            var branches = new List<string>();
            var remotes = new List<RemoteBranch>();
            var tags = new List<string>();
            var commits = new Dictionary<string, string>(StringComparer.Ordinal);
            string? current = null;
            foreach (var line in Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                token.ThrowIfCancellationRequested();
                var fields = line.TrimEnd('\r').Split('\0');
                if (fields.Length != 5) throw new InvalidDataException();
                if (fields[2].Length != 0) continue; // Skip aliases such as origin/HEAD.
                // An annotated tag names its commit in the last field.
                if (fields[3..].FirstOrDefault(f => f.StartsWith("commit ", StringComparison.Ordinal)) is { } commit)
                    commits[fields[1]] = commit["commit ".Length..];
                var parts = fields[1].Split('/', 4);
                if (parts is ["refs", "heads", ..]) branches.Add(fields[1]["refs/heads/".Length..]);
                else if (parts is ["refs", "tags", ..]) tags.Add(fields[1]["refs/tags/".Length..]);
                else if (parts is ["refs", "remotes", var remote, var name]) remotes.Add(new(remote, name));
                else throw new InvalidDataException();
                if (fields[0] == "*" && parts[1] == "heads") current = fields[1]["refs/heads/".Length..];
            }

            // Newest tags first, so releases are easy to find.
            tags.Sort((a, b) => NaturalCompare(b, a));
            return new RepositoryRefs(branches, current, remotes, tags,
                await ReadStashesAsync(root, token), await ReadSubmodulesAsync(root, token)) { Commits = commits };
        }, token);

    private async Task<string[]> ReadStashesAsync(string root, CancellationToken token)
    {
        var output = await RunAsync(root, token, "-c", "log.showSignature=false", "stash", "list", "-z",
            "--format=%gd%x00%s");
        var fields = Encoding.UTF8.GetString(output).Split('\0');
        if (fields[^1] != "" || (fields.Length - 1) % 2 != 0) throw new InvalidDataException();
        return Enumerable.Range(0, (fields.Length - 1) / 2)
            .Select(i => $"{fields[i * 2]}: {fields[i * 2 + 1]}").ToArray();
    }

    private async Task<string[]> ReadSubmodulesAsync(string root, CancellationToken token)
    {
        if (!File.Exists(Path.Combine(root, ".gitmodules"))) return [];
        try
        {
            var output = await RunAsync(root, token, "config", "--file", ".gitmodules", "-z",
                "--get-regexp", @"^submodule\..*\.path$");
            return Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(entry => entry[(entry.IndexOf('\n') + 1)..]).Order(StringComparer.Ordinal).ToArray();
        }
        catch (IOException) when (!token.IsCancellationRequested)
        {
            return []; // Git exits with 1 when the file has no submodule paths.
        }
    }

    // Sort digit runs by value so v1.10.0 follows v1.9.0.
    private static int NaturalCompare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int x = i, y = j;
                while (x < a.Length && char.IsAsciiDigit(a[x])) x++;
                while (y < b.Length && char.IsAsciiDigit(b[y])) y++;
                var left = a.AsSpan(i, x - i).TrimStart('0');
                var right = b.AsSpan(j, y - j).TrimStart('0');
                var order = left.Length != right.Length ? left.Length.CompareTo(right.Length)
                    : left.CompareTo(right, StringComparison.Ordinal);
                if (order != 0) return order;
                i = x;
                j = y;
            }
            else
            {
                if (a[i] != b[j]) return a[i].CompareTo(b[j]);
                i++;
                j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    private static string[] Revisions(Commit commit, string? baseId)
    {
        if (!IsId(commit.Id) || !commit.Parents.All(IsId)) throw new InvalidDataException();
        if (baseId != null && !IsId(baseId)) throw new InvalidDataException();
        var from = baseId ?? commit.Parents.FirstOrDefault();
        return from == null ? [commit.Id] : [from, commit.Id];
    }

    public Task<string> CommitDiffAsync(Repository trustedRoot, Commit commit, FileChange file, CancellationToken token,
        string? baseId = null, bool ignoreSpacing = false) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            string[] paths = file.OriginalPath == null ? [file.Path] : [file.OriginalPath, file.Path];
            var output = await RunLimitedAsync(root, token, 2 * 1024 * 1024,
                ["--literal-pathspecs", .. Plain, "diff-tree", "--root", "-r", "--no-commit-id", "-p", "-M",
                 "--no-color", "--no-ext-diff", "--no-textconv", .. ignoreSpacing ? new[] { "-w" } : [],
                 .. Revisions(commit, baseId), "--", .. paths]);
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
            var counts = LineCounts(await RunAsync(root, token, ["diff-tree", "--root", "-r", "--no-commit-id",
                "--numstat", "-z", "-M", "--no-ext-diff", "--no-textconv", .. revisions, "--"]));
            return files.Select(file => counts.TryGetValue(file.Path, out var count)
                ? file with { Added = count.Added, Removed = count.Removed } : file).ToArray();
        }, token);

    // "added TAB removed TAB path", or for a rename an empty path and then both names. A binary file has dashes.
    private static Dictionary<string, (int Added, int Removed)> LineCounts(byte[] output)
    {
        var fields = Encoding.UTF8.GetString(output).Split('\0');
        var counts = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        for (var i = 0; i < fields.Length - 1; i++)
        {
            var parts = fields[i].Split('\t', 3);
            if (parts.Length != 3) throw new InvalidDataException();
            var path = parts[2];
            if (path.Length == 0 && (i += 2) < fields.Length) path = fields[i];
            if (int.TryParse(parts[0], out var added) && int.TryParse(parts[1], out var removed))
                counts[path] = (added, removed);
        }
        return counts;
    }

    private static bool IsId(string value) => value.Length is 40 or 64 && value.All(char.IsAsciiHexDigit);

    private Task<byte[]> RunAsync(string directory, CancellationToken token, params string[] arguments) =>
        RunLimitedAsync(directory, token, 16 * 1024 * 1024, arguments);

    // When comparing, Git exits with 1 to say the two sides differ. A failure also exits with 1, but prints nothing.
    private async Task<byte[]> RunLimitedAsync(string directory, CancellationToken token, int limit, string[] arguments,
        bool comparing = false, byte[]? input = null)
    {
        var (code, output, error) = await ExecuteAsync(directory, token, limit, arguments, input);
        var differs = comparing && code == 1 && output.Length > 0;
        if (code != 0 && !differs) throw new GitException("Git command failed.", error);
        return output;
    }

    // For a command that answers with its exit code: 0 when two sides are the same and 1 when they differ.
    private async Task<bool> SameAsync(string directory, CancellationToken token, params string[] arguments)
    {
        var (code, _, error) = await ExecuteAsync(directory, token, 16 * 1024 * 1024, arguments);
        return code is 0 or 1 ? code == 0 : throw new GitException("Git command failed.", error);
    }

    // read, when given, takes the output as it arrives, and the answer has none.
    private async Task<(int Code, byte[] Output, string Error)> ExecuteAsync(string directory, CancellationToken token,
        int limit, string[] arguments, byte[]? input = null, Action<ReadOnlySpan<byte>>? read = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable))
            throw new FileNotFoundException("Git Executable unavailable.");

        var start = GitProcess.Prepare(Executable, directory, arguments);
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";

        using var process = Process.Start(start) ?? throw new IOException("Cannot start Git.");
        void Stop() => GitProcess.Stop(process);

        using var registration = token.Register(Stop);
        var errors = GitMessage.ReadAsync(process.StandardError.BaseStream);
        // Fed while the output is read, or a long input and a long answer would wait on each other.
        var feeding = FeedAsync(process, input);
        using var output = new MemoryStream();
        var buffer = new byte[65536];
        int size;
        long total = 0;
        while ((size = await process.StandardOutput.BaseStream.ReadAsync(buffer)) > 0)
        {
            if ((total += size) > limit)
            {
                Stop();
                await process.WaitForExitAsync();
                await Task.WhenAll(errors, feeding);
                throw new InvalidDataException($"Git output exceeded {limit / 1024 / 1024} MiB.");
            }
            if (read == null) output.Write(buffer, 0, size);
            else read(buffer.AsSpan(0, size));
        }
        await Task.WhenAll(errors, feeding, process.WaitForExitAsync());
        token.ThrowIfCancellationRequested();
        return (process.ExitCode, output.ToArray(), await errors);
    }

    private static async Task FeedAsync(Process process, byte[]? input)
    {
        try
        {
            if (input != null) await process.StandardInput.BaseStream.WriteAsync(input);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Git stopped reading, and its exit code says why.
        }
    }
}
