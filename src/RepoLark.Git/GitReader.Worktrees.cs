using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// The working trees of a repository, and what would go with one of them.
public sealed partial class GitReader : IWorktreeReader
{
    private const string Unclear = "Git's list of worktrees cannot be read for certain.";

    public Task<IReadOnlyList<Worktree>> WorktreesAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run<IReadOnlyList<Worktree>>(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            string[] list = ["worktree", "list", "--porcelain"];
            const int limit = 16 * 1024 * 1024;
            var (code, output, error) = await ExecuteAsync(root, token, limit, [.. list, "-z"]);
            var separator = '\0';
            if (code == 129)
            {
                // Git before 2.36 separates by lines only, so a path can look like more than one.
                (code, output, error) = await ExecuteAsync(root, token, limit, list);
                separator = '\n';
            }
            if (code != 0) throw new GitException("Git command failed.", error) { ExitCode = code };
            var trees = ParseWorktrees(Encoding.UTF8.GetString(output), separator);
            var top = Encoding.UTF8.GetString(await RunAsync(root, token, "rev-parse", "--show-toplevel"));
            var here = Local(top.EndsWith('\n') ? top[..^1] : top);
            // Git before 2.31 does not say which are locked, so its own files are asked.
            var locks = separator == '\n' ? await LocksAsync(root, token) : null;
            return trees.Select(tree => tree with
            {
                IsCurrent = !tree.IsBare && SamePath(tree.Path, here),
                IsLocked = tree.IsLocked || locks?.ContainsKey(tree.Path) == true,
                LockReason = tree.LockReason ?? locks?.GetValueOrDefault(tree.Path),
                IsMissing = !tree.IsBare && (tree.IsMissing || !Path.Exists(Path.Combine(tree.Path, ".git")))
            }).ToArray();
        }, token);

    // Each entry has the path, then either "bare" or the commit and what is checked out, then "locked" and "prunable".
    // Anything else, such as a line that belongs to a path, means that no path in the list can be trusted.
    internal static IReadOnlyList<Worktree> ParseWorktrees(string output, char separator)
    {
        if (output.Length == 0 || !output.EndsWith($"{separator}{separator}", StringComparison.Ordinal)) throw new InvalidDataException(Unclear);
        var lines = output[..^1].Split(separator);
        var trees = new List<Worktree>();
        var at = 0;
        string? Take(string name)
        {
            var line = separator == '\n' ? lines[at].TrimEnd('\r') : lines[at];
            if (line != name && !line.StartsWith(name + " ", StringComparison.Ordinal)) return null;
            at++;
            return line.Length > name.Length ? line[(name.Length + 1)..] : "";
        }
        while (at < lines.Length)
        {
            if (Take("worktree") is not { Length: > 0 } path || path.Contains('\uFFFD')) throw new InvalidDataException(Unclear);
            path = Local(path);
            if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException(Unclear);
            var tree = new Worktree(path) { IsMain = trees.Count == 0 };
            if (Take("bare") == "") tree = tree with { IsBare = true };
            else
            {
                if (Take("HEAD") is not { } head || !IsId(head)) throw new InvalidDataException(Unclear);
                tree = tree with { Head = head.Any(c => c != '0') ? head : null, Branch = Take("branch") };
                if (tree.Branch == null && Take("detached") != "") throw new InvalidDataException(Unclear);
            }
            if (Take("locked") is { } reason) tree = tree with { IsLocked = true, LockReason = reason.Length == 0 ? null : reason };
            if (Take("prunable") != null) tree = tree with { IsMissing = true };
            if (lines[at++].TrimEnd('\r').Length != 0) throw new InvalidDataException(Unclear);
            trees.Add(tree);
        }
        return trees;
    }

    // Git writes "/" on every system, and on macOS follows the links to /var and /tmp.
    private static string Local(string path) => OperatingSystem.IsWindows() && Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : MacPaths.Short(path);

    internal static bool SamePath(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private async Task<Dictionary<string, string?>> LocksAsync(string root, CancellationToken token)
    {
        var locks = new Dictionary<string, string?>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var common = await ValueAsync(root, token, "rev-parse", "--git-common-dir") ?? throw new InvalidDataException(Unclear);
        var folder = Path.Combine(Path.GetFullPath(common, root), "worktrees");
        if (!Directory.Exists(folder)) return locks;
        foreach (var entry in Directory.GetDirectories(folder))
        {
            var (place, held) = (Path.Combine(entry, "gitdir"), Path.Combine(entry, "locked"));
            if (!File.Exists(place) || !File.Exists(held)) continue;
            var git = Path.GetFullPath(File.ReadAllText(place).TrimEnd('\r', '\n'), entry);
            locks[MacPaths.Short(Path.GetDirectoryName(git)!)] = File.ReadAllText(held).Trim() is { Length: > 0 } reason ? reason : null;
        }
        return locks;
    }

    internal Task<WorktreeRemoval> PreviewRemovalAsync(Repository trustedRoot, Repository folder, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var trees = await WorktreesAsync(trustedRoot, token);
            var found = trees.Where(tree => SamePath(tree.Path, folder.RootPath)).ToArray();
            if (found.Length == 0) throw new RefusedException("Git does not list this worktree any more. Refresh to update the list.");
            var tree = found[0];
            var removal = new WorktreeRemoval(tree);
            var blocked = found.Length > 1 ? "Git lists this folder more than once, so RepoLark cannot tell which entry is meant."
                : tree.IsMain ? "This is the repository's main worktree. Git cannot remove it."
                : tree.IsTemporary ? "RepoLark made this for a merge and removes it by itself."
                : tree.IsCurrent ? "This is the worktree you are in. Open another worktree of this repository, and remove it from there."
                : tree.IsLocked ? $"This worktree is locked{(tree.LockReason is { } reason ? $": {reason}" : "")}. Unlock it with Git first if it can go."
                : tree.IsMissing ? "There is no worktree at this path now. If its folder is gone, clear missing entries instead."
                : trees.FirstOrDefault(other => other != tree && !other.IsBare && other.Path.StartsWith(
                    Path.TrimEndingDirectorySeparator(tree.Path) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) is { } inner
                    ? $"The worktree {inner.Path} is inside this one and would go with it."
                : null;
            if (blocked != null) return removal with { Blocked = blocked };
            try
            {
                var place = ValidateRoot(folder);
                if (await OccupiedAsync(place, token) is { } occupied) return removal with { Blocked = occupied };
                var status = StatusParser.Parse(await RunAsync(place, token, "--no-optional-locks", "-c", "core.fsmonitor=false", "status",
                    "--porcelain=v2", "--branch", "-z", "--untracked-files=all", "--ignore-submodules=none"), token);
                if (status.Files.Count > 0)
                {
                    var names = status.Files.Select(file => file.Path).ToArray();
                    return removal with { Blocked = $"It has changes that are in no commit: {MergeRules.Names(names)}. Commit, stash or discard them first." };
                }
                if ((await MarkedAsync(place, token)).Hidden is { } hidden) return removal with { Blocked = hidden };
                var ignored = Encoding.UTF8.GetString(await RunAsync(place, token, "ls-files", "-z", "--others", "--ignored", "--exclude-standard", "--directory"))
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).ToArray();
                if (Nested(place, ignored, token) is { } nested)
                    return removal with { Blocked = $"There is another repository in {nested}, which would go with it. Move it out first." };
                removal = removal with { Ignored = ignored };
            }
            catch (RepositoryRefusedException ex)
            {
                return removal with { Blocked = ex.Message };
            }
            return removal with { Stranded = await StrandedAsync(root, tree, token) };
        }, token);

    // Something is going on there, or it holds submodules, which Git does not remove without force.
    private async Task<string?> OccupiedAsync(string place, CancellationToken token)
    {
        var (operation, _) = await OperationAsync(place, token);
        var stages = await StagesAsync(place, token, "-s");
        if (OperationRules.Blocked(operation, stages.Values.Any(sides => sides.Keys.Any(stage => stage != 0))) is { } reason)
            return $"Something is unfinished in this worktree. {reason}";
        async Task<string> PlaceAsync(string name) => Path.GetFullPath(await ValueAsync(place, token, "rev-parse", "--git-path", name) ?? throw new InvalidDataException(), place);
        if (File.Exists(await PlaceAsync("BISECT_LOG"))) return "Something is unfinished in this worktree. Finish the bisect first.";
        if (File.Exists(await PlaceAsync("index.lock"))) return "Git is working in this worktree, or was stopped there (index.lock). Wait for it, or look into it first.";
        return Directory.Exists(await PlaceAsync("modules")) || stages.Values.Any(sides => sides.Values.Any(side => side.Mode == "160000"))
            ? "It has submodules. Git does not remove a worktree with submodules unless it is forced, which RepoLark never does." : null;
    }

    // A repository in a folder that Git ignores, which can hold work that is nowhere else. Links are not followed.
    private static string? Nested(string place, IEnumerable<string> ignored, CancellationToken token)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0 };
        var waiting = new Stack<string>(ignored.Where(path => path.EndsWith('/')).Select(path => Path.Combine(place, path[..^1])));
        while (waiting.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if (new DirectoryInfo(folder) is not { Exists: true, LinkTarget: null }) continue;
            if (Path.Exists(Path.Combine(folder, ".git")) || File.Exists(Path.Combine(folder, "HEAD")) && Directory.Exists(Path.Combine(folder, "objects")))
                return Path.GetRelativePath(place, folder);
            foreach (var inner in Directory.EnumerateDirectories(folder, "*", options)) waiting.Push(inner);
        }
        return null;
    }

    // Commits that no branch, tag, remote branch or recovery ref leads to. Other worktrees do not count, as they can move on.
    internal async Task<StrandedCommits?> StrandedAsync(string root, Worktree tree, CancellationToken token)
    {
        if (tree.Head is not { } head || tree.Branch != null) return null;
        // Gone already, so there is nothing to keep.
        if ((await ExecuteAsync(root, token, 4096, ["cat-file", "-e", head + "^{commit}"])).Code != 0) return null;
        var count = int.Parse(Encoding.ASCII.GetString(await RunAsync(root, token, "rev-list", "--count", head, "--not",
            "--branches", "--tags", "--remotes", "--glob=refs/repolark/*", "--")).Trim(), CultureInfo.InvariantCulture);
        return count == 0 ? null : new(await CommitAsync(root, head, token), count);
    }

    // Whether any tracked file is not as in the commit.
    internal async Task<bool> DiffersAsync(Repository folder, string commit, CancellationToken token) =>
        (await SidesAsync(ValidateRoot(folder), token, "diff", commit)).Count > 0;
}
