using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed class GitRemoteSync(string executable) : IRemoteSync
{
    // A fetch can leave a helper or a clean-up running that still holds Git's pipes.
    private static readonly TimeSpan Drain = TimeSpan.FromSeconds(2);

    // One network command or fast-forward at a time in a repository.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);

    public string Executable { get; set; } = executable;

    public Task<FetchResult> FetchAsync(Repository trustedRoot, bool prune, bool interactive, IProgress<string>? progress,
        CancellationToken token) => InRepositoryAsync(trustedRoot, token, async root =>
    {
        var (_, _, remote, _) = await UpstreamAsync(root, token);
        if (remote == null) throw new SyncException(SyncFailure.Other, "No remote to fetch from.");
        var safe = await FetchFromAsync(root, remote, prune, interactive, progress, token);
        return new FetchResult(remote, prune && !safe);
    });

    public Task FetchRemoteAsync(Repository trustedRoot, string remote, bool prune, bool interactive,
        IProgress<string>? progress, CancellationToken token) => InRepositoryAsync(trustedRoot, token, async root =>
    {
        if (!(await LinesAsync(root, token, 0, "remote")).Contains(remote))
            throw new SyncException(SyncFailure.Other, $"There is no remote called {remote}.");
        await FetchFromAsync(root, remote, prune, interactive, progress, token);
        return true;
    });

    // Says whether pruning was safe to do.
    private async Task<bool> FetchFromAsync(string root, string remote, bool prune, bool interactive,
        IProgress<string>? progress, CancellationToken token)
    {
        // Read again for every fetch, as the config can have changed since the remote was listed.
        var configured = await RemoteConfig.ReadAsync(async arguments =>
        {
            var (output, _, exit) = await StartAsync(root, Prepare(root, arguments), null, token);
            return (output, exit);
        }, remote);
        if (configured.Blocked is { } reason)
            throw new SyncException(SyncFailure.Other, $"RepoLark does not fetch from this remote. {reason}");
        // Pruning removes what a refspec writes to. A mirror writes to local branches.
        var safe = (await LinesAsync(root, token, 1, "config", "--get-all", $"remote.{remote}.fetch"))
            .All(refspec => refspec.StartsWith('^') || refspec.Split(':') is [_, var target] && target.StartsWith("refs/remotes/"));
        await NetworkAsync(root, interactive, progress, token, push: false,
            // Tags are never pruned, whatever the config says.
            "-c", "protocol.ext.allow=never", "-c", "fetch.pruneTags=false", "-c", $"remote.{remote}.pruneTags=false",
            "fetch", "--progress", "--recurse-submodules=no", prune && safe ? "--prune" : "--no-prune", "--", remote);
        return safe;
    }

    public Task<bool> MergeStageAsync(Repository trustedRoot, StageMerge merge, bool interactive,
        IProgress<string>? progress, CancellationToken token) => InRepositoryAsync(trustedRoot, token, async root =>
    {
        var (remote, source, sourceTip, target, targetTip) = merge;
        async Task<string?> TipAsync(string branch) => (await LinesAsync(root, token, 1, "rev-parse", "--verify", "--quiet",
            $"refs/remotes/{remote}/{branch}^{{commit}}")).FirstOrDefault();
        if (await TipAsync(source) != sourceTip || await TipAsync(target) != targetTip) return false;

        // A relative core.hooksPath would be looked for in the new working tree, where an untracked folder of hooks
        // does not exist, and Git would run none without saying so. These are the hooks the user's own copy runs.
        var hooks = "core.hooksPath=" + Path.GetFullPath(
            (await LinesAsync(root, token, 0, "rev-parse", "--git-path", "hooks"))[0], root);
        var folder = Path.Combine(Path.GetTempPath(), $"RepoLark-merge-{Guid.NewGuid():N}");
        try
        {
            await RunAsync(root, token, "-c", hooks, "-c", "submodule.recurse=false", "worktree", "add", "--quiet",
                "--detach", folder, targetTip);
            // Always a merge commit, as a review request would make. It names the branches, not the ids.
            var result = await StartAsync(folder, Prepare(folder,
                ["-c", hooks, "-c", "merge.autoStash=false", "-c", "submodule.recurse=false", "merge", "--quiet", "--no-ff",
                 "-m", $"Merge branch '{source}' into {target}", sourceTip]), null, token);
            if (result.Exit != 0)
            {
                var unmerged = (await LinesAsync(folder, token, 0, "diff", "--name-only", "--diff-filter=U"));
                if (unmerged.Length > 0)
                    throw new RefusedException($"{source} and {target} conflict in {string.Join(", ", unmerged.Take(5))}"
                        + $"{(unmerged.Length > 5 ? " and others" : "")}. Nothing was merged or pushed.");
                throw new GitException("The merge was stopped. Nothing was pushed.",
                    GitMessage.Sanitize($"{result.Errors}\n{Encoding.UTF8.GetString(result.Output)}".Trim())) { ExitCode = result.Exit };
            }
            // No force: the remote refuses if the target moved meanwhile. Hooks for a push run here too.
            await NetworkAsync(folder, interactive, progress, token, push: true,
                "-c", hooks, "push", "--porcelain", "--progress", "--", remote, $"HEAD:refs/heads/{target}");
            return true;
        }
        finally
        {
            await RemoveWorktreeAsync(root, folder);
        }
    });

    // The folder was made for one merge, so nothing in it is the user's.
    private async Task RemoveWorktreeAsync(string root, string folder)
    {
        Task Remove() => StartAsync(root, Prepare(root, ["worktree", "remove", "--force", folder]), null,
            CancellationToken.None);
        if (!Directory.Exists(folder)) return;
        await Remove();
        if (!Directory.Exists(folder)) return;
        // Git gave up on it, as on a file it could not delete. Take the folder away, then its record.
        Delete(folder);
        await Remove();
        if (Directory.Exists(folder))
            throw new IOException("Could not remove the temporary merge worktree.");
    }

    public Task<PullState> ReadPullStateAsync(Repository trustedRoot, CancellationToken token) =>
        InRepositoryAsync(trustedRoot, token, root => StateAsync(root, token));

    public Task<int?> FastForwardAsync(Repository trustedRoot, PullState state, bool allowUncommitted,
        CancellationToken token) =>
        InRepositoryAsync(trustedRoot, token, async root =>
        {
            var now = await StateAsync(root, token);
            if (now != state || BulkPull.Check(allowUncommitted ? now with { Dirty = false } : now) != null) return (int?)null;
            if (now.Behind == 0) return 0;
            // No token from here: stopping a merge part way would leave the working tree half changed.
            await RunAsync(root, CancellationToken.None,
                "-c", "merge.autoStash=false", "-c", "submodule.recurse=false",
                "merge", "--quiet", "--ff-only", "--no-overwrite-ignore", now.UpstreamHead!);
            return now.Behind;
        });

    public Task<bool?> IntegrateAsync(Repository trustedRoot, PullState state, bool rebase, CancellationToken token) =>
        InRepositoryAsync(trustedRoot, token, async root =>
        {
            var now = await StateAsync(root, token);
            if (now != state || now.InProgress || now is not { Branch: not null, Head: not null, UpstreamHead: not null }
                || now.Ahead == 0 || now.Behind == 0) return (bool?)null;
            // A rebase would go ahead even then, and put one history on top of the other.
            if (now.Unrelated) throw new RefusedException("The two branches share no commit, so RepoLark does not combine them.");
            if (now.Dirty) throw new RefusedException("Commit or discard your changes first.");
            // Git writes over an ignored file where a commit coming in adds one.
            var incoming = Encoding.UTF8.GetString((await RunAsync(root, token,
                    "diff", "-z", "--no-renames", "--name-only", "--diff-filter=A", now.Head, now.UpstreamHead)).Output)
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (incoming.FirstOrDefault(path => File.Exists(Path.Combine(root, path))) is { } inTheWay)
                throw new RefusedException($"{inTheWay} is in the way of a file coming in. Move it first.");
            // By name, so that the merge message says which branch was merged. The short name is used only when
            // it means the same commit, since a local branch or a tag can share it.
            var upstream = (await LinesAsync(root, token, 0, "rev-parse", "--symbolic-full-name", "@{upstream}"))[0];
            var shortName = (await LinesAsync(root, token, 0, "rev-parse", "--abbrev-ref", "@{upstream}"))[0];
            if ((await LinesAsync(root, token, 1, "rev-parse", "--verify", "--quiet", shortName + "^{commit}")).FirstOrDefault()
                == now.UpstreamHead) upstream = shortName;
            string[] command = rebase
                ? ["-c", "rebase.autoStash=false", "-c", "rebase.updateRefs=false", "-c", "submodule.recurse=false",
                    // Without this, merges among the user's own commits would be flattened.
                    "rebase", "--quiet", "--no-autosquash", "--rebase-merges", upstream]
                : ["-c", "merge.autoStash=false", "-c", "submodule.recurse=false",
                    "merge", "--quiet", "--no-edit", "--no-ff", upstream];
            // No token from here: stopping part way would leave the working tree half changed.
            var result = await StartAsync(root, Prepare(root, command), null, CancellationToken.None);
            if (result.Exit == 0) return true;
            var unmerged = (await RunAsync(root, CancellationToken.None, "ls-files", "-u", "-z")).Output.Length > 0;
            if (unmerged) return false;
            var report = GitMessage.Sanitize($"{result.Errors}\n{Encoding.UTF8.GetString(result.Output)}".Trim());
            throw new GitException("Git command failed.", report) { ExitCode = result.Exit };
        });

    public Task PushAsync(Repository trustedRoot, bool interactive, IProgress<string>? progress, CancellationToken token) =>
        InRepositoryAsync(trustedRoot, token, async root =>
        {
            var (branch, merge, remote, local) = await UpstreamAsync(root, token);
            if (branch == null || merge == null || remote == null || local)
                throw new SyncException(SyncFailure.Other, "This branch has no upstream to push to.");
            // Both sides are named, so no push setting can widen what is sent or force it.
            await NetworkAsync(root, interactive, progress, token, push: true,
                "push", "--porcelain", "--progress", "--", remote, $"{branch}:{merge}");
            return true;
        });

    public Task<bool> ReplaceAsync(Repository trustedRoot, PullState state, bool interactive, IProgress<string>? progress,
        CancellationToken token) =>
        InRepositoryAsync(trustedRoot, token, async root =>
        {
            var now = await StateAsync(root, token);
            if (now != state || now.InProgress || now is not { Head: not null, UpstreamHead: not null }
                || now.Ahead == 0 || now.Behind == 0) return false;
            var (_, merge, remote, local) = await UpstreamAsync(root, token);
            if (merge == null || remote == null || local)
                throw new SyncException(SyncFailure.Other, "This branch has no upstream to push to.");
            // The remote says which branch is its default. This computer's record of it can be missing or old.
            var heads = await NetworkAsync(root, interactive, progress, token, push: false,
                "ls-remote", "--symref", "--", remote, "HEAD");
            var target = Encoding.UTF8.GetString(heads).Split('\n').Select(line => line.TrimEnd('\r').Split('\t'))
                .FirstOrDefault(parts => parts is [var symbolic, "HEAD"] && symbolic.StartsWith("ref: ", StringComparison.Ordinal))?[0][5..];
            if (target == null)
                throw new RefusedException($"Cannot tell which branch is the default on {remote}, so nothing was replaced.");
            if (target == merge)
                throw new RefusedException(
                    $"{Short(merge)} is the default branch on {remote}. RepoLark never replaces commits there.");
            // A way back: the replaced commits stay reachable after the remote-tracking branch moves.
            await RunAsync(root, token, "update-ref", $"refs/repolark/replaced/{now.UpstreamHead}", now.UpstreamHead);
            await NetworkAsync(root, interactive, progress, token, push: true,
                "push", "--porcelain", "--progress", $"--force-with-lease={merge}:{now.UpstreamHead}", "--", remote,
                $"{now.Head}:{merge}");
            return true;
        });

    private static string Short(string reference) =>
        reference.StartsWith("refs/heads/", StringComparison.Ordinal) ? reference[11..] : reference;

    public Task PublishAsync(Repository trustedRoot, bool interactive, IProgress<string>? progress, CancellationToken token) =>
        InRepositoryAsync(trustedRoot, token, async root =>
        {
            var (branch, merge, remote, _) = await UpstreamAsync(root, token);
            if (branch == null || merge != null)
                throw new SyncException(SyncFailure.Other, "Only a branch that follows nothing can be published.");
            if (remote == null) throw new SyncException(SyncFailure.Other, "There is no remote to publish to.");
            await NetworkAsync(root, interactive, progress, token, push: true,
                "push", "--porcelain", "--progress", "--set-upstream", "--", remote, $"{branch}:{branch}");
            return true;
        });

    public Task CheckSignInAsync(Repository trustedRoot, CancellationToken token) =>
        InRepositoryAsync(trustedRoot, token, async root =>
        {
            var (_, _, remote, _) = await UpstreamAsync(root, token);
            if (remote == null) throw new SyncException(SyncFailure.Other, "No remote to check.");
            await NetworkAsync(root, interactive: true, null, token, push: false, "ls-remote", "--heads", "--", remote);
            return true;
        });

    public Task CloneAsync(string url, string folder, bool interactive, IProgress<string>? progress, CancellationToken token) =>
        Task.Run(async () =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(url);
            if (!CloneAddress.IsAllowed(url)) throw new InvalidDataException(CloneAddress.Guidance);
            if (!Path.IsPathFullyQualified(folder)) throw new InvalidDataException("Choose a folder.");
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var parent = Path.GetDirectoryName(folder);
            if (parent == null || !Directory.Exists(parent)) throw new DirectoryNotFoundException("The parent folder does not exist.");
            if (Path.Exists(folder)) throw new IOException("A file or folder with that name already exists.");

            // Cloned beside the target and moved into place, so cleaning up can only remove what this made.
            var pending = $"{folder}.repolark-{Guid.NewGuid():N}";
            try
            {
                await NetworkAsync(parent, interactive, progress, token, push: false,
                    "-c", "protocol.ext.allow=never",
                    "clone", "--progress", "--no-recurse-submodules", "--", url, pending);
                Directory.Move(pending, folder);
            }
            finally
            {
                Delete(pending);
            }
        }, token);

    private static void Delete(string folder)
    {
        if (!Directory.Exists(folder)) return;
        try
        {
            DeleteTree(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The reason the clone failed matters more than a leftover folder.
        }
    }

    // Git makes the files of its objects read-only, and Windows does not delete those.
    private static void DeleteTree(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            if (attributes.HasFlag(FileAttributes.Directory)) Directory.Delete(path);
            else File.Delete(path);
            return;
        }

        if (attributes.HasFlag(FileAttributes.Directory))
        {
            Unlock(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (var child in Directory.EnumerateFileSystemEntries(path)) DeleteTree(child);
            Directory.Delete(path);
        }
        else
        {
            Unlock(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Delete(path);
        }
    }

    private static void Unlock(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows()) File.SetAttributes(path, FileAttributes.Normal);
        else File.SetUnixFileMode(path, mode);
    }

    private Task<T> InRepositoryAsync<T>(Repository repository, CancellationToken token, Func<string, Task<T>> work) =>
        Task.Run(async () =>
        {
            repository.Verify?.Invoke();
            var root = repository.RootPath;
            if (!Path.IsPathFullyQualified(root) || !Path.Exists(Path.Combine(root, ".git")))
                throw new DirectoryNotFoundException("Select a Git working tree root.");
            var gate = _locks.GetOrAdd(root, _ => new(1, 1));
            await gate.WaitAsync(token);
            try
            {
                repository.Verify?.Invoke();
                return await work(root);
            }
            finally
            {
                gate.Release();
            }
        }, token);

    // The current branch, the branch it follows, and the remote to talk to: the upstream's, else origin,
    // else the only one. Local is true when the upstream is another local branch.
    private async Task<(string? Branch, string? Merge, string? Remote, bool Local)> UpstreamAsync(string root, CancellationToken token)
    {
        var branch = (await LinesAsync(root, token, 1, "symbolic-ref", "--quiet", "HEAD")).FirstOrDefault();
        var name = branch?.StartsWith("refs/heads/") == true ? branch[11..] : null;
        string? merge = null, configured = null;
        if (name != null)
        {
            configured = (await LinesAsync(root, token, 1, "config", "--get", $"branch.{name}.remote")).FirstOrDefault();
            merge = (await LinesAsync(root, token, 1, "config", "--get", $"branch.{name}.merge")).FirstOrDefault();
        }
        var remotes = await LinesAsync(root, token, 0, "remote");
        var remote = GitRemote.DefaultOf(remotes, configured);
        return (branch, configured == null ? null : merge, remote, configured == ".");
    }

    private async Task<PullState> StateAsync(string root, CancellationToken token)
    {
        var (branch, merge, remote, local) = await UpstreamAsync(root, token);
        var status = StatusParser.Parse((await RunAsync(root, token, "--no-optional-locks", "-c", "core.fsmonitor=false",
            "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=no")).Output, token);
        var markers = await LinesAsync(root, token, 0, "rev-parse",
            "--git-path", "MERGE_HEAD", "--git-path", "CHERRY_PICK_HEAD", "--git-path", "REVERT_HEAD",
            "--git-path", "rebase-merge", "--git-path", "rebase-apply", "--git-path", "sequencer/todo");
        var upstream = merge == null ? null
            : (await LinesAsync(root, token, 1, "rev-parse", "--verify", "--quiet", "@{upstream}^{commit}")).FirstOrDefault();
        var counts = upstream == null || status.Head == null ? ["0", "0"]
            : (await LinesAsync(root, token, 0, "rev-list", "--left-right", "--count", $"{status.Head}...{upstream}"))[0].Split('\t');
        var unrelated = counts is not ["0", _] and not [_, "0"]
            && (await LinesAsync(root, token, 1, "merge-base", status.Head!, upstream!)).Length == 0;
        return new(branch, status.Head, remote)
        {
            Unrelated = unrelated,
            HasUpstream = merge != null,
            LocalUpstream = local,
            UpstreamHead = upstream,
            Dirty = status.Files.Count > 0,
            InProgress = markers.Any(path => Path.Exists(Path.GetFullPath(path, root))),
            Ahead = int.Parse(counts[0], CultureInfo.InvariantCulture),
            Behind = int.Parse(counts[1], CultureInfo.InvariantCulture)
        };
    }

    // alsoAllowed is the exit code Git uses to say "there is none".
    private async Task<string[]> LinesAsync(string root, CancellationToken token, int alsoAllowed, params string[] arguments) =>
        Encoding.UTF8.GetString((await RunAsync(root, token, arguments, alsoAllowed)).Output)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();

    private Task<(byte[] Output, int Exit)> RunAsync(string root, CancellationToken token, params string[] arguments) =>
        RunAsync(root, token, arguments, 0);

    private async Task<(byte[] Output, int Exit)> RunAsync(string root, CancellationToken token, string[] arguments, int alsoAllowed)
    {
        var result = await StartAsync(root, Prepare(root, arguments), null, token);
        if (result.Exit != 0 && result.Exit != alsoAllowed)
            throw new GitException("Git command failed.", result.Errors) { ExitCode = result.Exit };
        return (result.Output, result.Exit);
    }

    private async Task<byte[]> NetworkAsync(string directory, bool interactive, IProgress<string>? progress, CancellationToken token,
        bool push, params string[] arguments)
    {
        // Sign-in set up through these two keeps working. Without a window, only the SSH command is kept.
        string[] keep = interactive ? ["GIT_SSH_COMMAND", "GIT_ASKPASS"] : ["GIT_SSH_COMMAND"];
        var start = Prepare(directory, interactive ? arguments
            : ["-c", "credential.interactive=false", "-c", "core.askPass=", .. arguments], keep);
        // Failures are told apart by Git's words, so ask for them in English.
        start.Environment["LC_ALL"] = "C";
        if (!interactive)
        {
            start.Environment["GCM_INTERACTIVE"] = "never";
        }
        // SSH would otherwise ask for a passphrase in the hidden console and wait for ever. With no window to
        // show, the helper is Git itself, which fails at once. The user's SSH command stays as it is.
        if (!interactive || string.IsNullOrEmpty(start.Environment.TryGetValue("SSH_ASKPASS", out var helper) ? helper : null))
            start.Environment["SSH_ASKPASS"] = Executable;
        start.Environment["SSH_ASKPASS_REQUIRE"] = "force";
        var result = await StartAsync(directory, start, progress, token);
        if (result.Exit == 0) return result.Output;
        // push --porcelain names each refused branch on a line starting with "!".
        var report = GitMessage.Sanitize(Encoding.UTF8.GetString(result.Output));
        var refused = push && report.Split('\n').Any(line => line.StartsWith('!'));
        var detail = GitMessage.Sanitize(push ? $"{report}\n{result.Errors}" : result.Errors);
        throw new SyncException(refused ? SyncFailure.Refused : Classify(detail), detail) { ExitCode = result.Exit };
    }

    private static readonly string[] SignInSigns =
    [
        "Authentication failed", "could not read Username", "could not read Password", "terminal prompts disabled",
        // What newer versions of Git say where they may not ask.
        "unable to get password from user",
        "Permission denied (publickey", "returned error: 401", "returned error: 403", "HTTP Basic: Access denied",
        "Cannot prompt because user interactivity has been disabled", "Host key verification failed"
    ];

    private static readonly string[] OfflineSigns =
    [
        "Could not resolve host", "Couldn't connect to server", "Could not connect to server", "Failed to connect",
        "Connection timed out", "Connection refused", "Network is unreachable", "Could not resolve hostname",
        "Operation timed out"
    ];

    private static SyncFailure Classify(string detail)
    {
        bool Says(string[] signs) => signs.Any(sign => detail.Contains(sign, StringComparison.OrdinalIgnoreCase));
        return Says(SignInSigns) ? SyncFailure.SignIn : Says(OfflineSigns) ? SyncFailure.Offline : SyncFailure.Other;
    }

    private ProcessStartInfo Prepare(string directory, string[] arguments, params string[] keep)
    {
        if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable))
            throw new FileNotFoundException("Git executable unavailable.");
        return GitProcess.Prepare(Executable, directory, arguments, keep);
    }

    private static async Task<(byte[] Output, string Errors, int Exit)> StartAsync(string directory, ProcessStartInfo start,
        IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException("Cannot start Git.");
        process.StandardInput.Close();
        using var registration = token.Register(() => GitProcess.Stop(process));
        var errors = GitMessage.ReadAsync(process.StandardError.BaseStream, progress == null ? null : progress.Report);
        var output = new MemoryStream();
        var reading = process.StandardOutput.BaseStream.CopyToAsync(output);
        await process.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAny(Task.WhenAll(errors, reading), Task.Delay(Drain, CancellationToken.None));
        token.ThrowIfCancellationRequested();
        return (output.ToArray(), errors.IsCompletedSuccessfully ? errors.Result : "", process.ExitCode);
    }
}
