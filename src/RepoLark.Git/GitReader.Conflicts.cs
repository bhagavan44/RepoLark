using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// What is stopped part way, and the files it needs the user for.
public sealed partial class GitReader
{
    // A file longer than this is not searched for markers, and is treated as binary.
    internal const int MarkerLimit = 5 * 1024 * 1024;

    public Task<ConflictState?> ConflictsAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var (operation, found) = await OperationAsync(root, token);
            var unmerged = await StagesAsync(root, token, "-u");
            if (operation == GitOperation.None && unmerged.Count == 0) return null;
            // With only the list of commits left, what Git remembers as resolved is already committed.
            var queued = operation == GitOperation.CherryPick && !File.Exists(found["CHERRY_PICK_HEAD"])
                || operation == GitOperation.Revert && !File.Exists(found["REVERT_HEAD"]);
            // Git remembers what a resolved file was, also after it is committed.
            var resolved = (queued ? [] : await StagesAsync(root, token, "--resolve-undo"))
                .Where(pair => !unmerged.ContainsKey(pair.Key));
            var (mine, theirs) = operation == GitOperation.Rebase ? (3, 2) : (2, 3);
            var files = unmerged.Select(pair => (pair.Key, pair.Value, Resolved: false))
                .Concat(resolved.Select(pair => (pair.Key, pair.Value, Resolved: true)))
                .OrderBy(file => file.Key, StringComparer.Ordinal)
                .Select(file => Describe(root, file.Key, file.Resolved,
                    !file.Value.ContainsKey(mine), !file.Value.ContainsKey(theirs))).ToArray();

            var (other, step, steps) = await OtherSideAsync(root, operation, found, token);
            return new ConflictState(operation, other, files) { Step = step, Steps = steps };
        }, token);

    // What is stopped part way, from this worktree's own Git directory, and where Git keeps the record of it.
    internal async Task<(GitOperation Operation, Dictionary<string, string> Paths)> OperationAsync(string root,
        CancellationToken token)
    {
        string[] names = ["rebase-merge", "rebase-apply", "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "sequencer/todo"];
        var paths = Encoding.UTF8.GetString(await RunAsync(root, token,
                ["rev-parse", .. names.SelectMany(name => new[] { "--git-path", name })]))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Path.GetFullPath(line.TrimEnd('\r'), root)).ToArray();
        var found = names.Zip(paths).ToDictionary(pair => pair.First, pair => pair.Second);
        // A rebase that replays a merge has a MERGE_HEAD too, so the rebase is looked for first.
        var operation = Directory.Exists(found["rebase-merge"]) ? GitOperation.Rebase
            : Directory.Exists(found["rebase-apply"])
                ? File.Exists(Path.Combine(found["rebase-apply"], "applying")) ? GitOperation.Other
                    : File.Exists(Path.Combine(found["rebase-apply"], "rebasing")) ? GitOperation.Rebase : GitOperation.Unknown
            : File.Exists(found["MERGE_HEAD"]) ? GitOperation.Merge
            : File.Exists(found["CHERRY_PICK_HEAD"]) ? GitOperation.CherryPick
            : File.Exists(found["REVERT_HEAD"]) ? GitOperation.Revert
            : Queued(found["sequencer/todo"]);
        return (operation, found);
    }

    // A commit made by hand in the middle of several leaves only the list of what is still to do.
    private static GitOperation Queued(string todo) => !File.Exists(todo) ? GitOperation.None
        : File.ReadLines(todo).FirstOrDefault(line => line.Length > 0 && line[0] != '#')?.Split(' ')[0] switch
        {
            "pick" or "p" => GitOperation.CherryPick,
            "revert" => GitOperation.Revert,
            _ => GitOperation.Unknown
        };

    private static ConflictFile Describe(string root, string path, bool resolved, bool mineDeleted, bool theirsDeleted)
    {
        var file = new ConflictFile(path, resolved) { MineDeleted = mineDeleted, TheirsDeleted = theirsDeleted };
        if (resolved) return file;
        var full = new FileInfo(Path.Combine(root, path));
        if (full.LinkTarget != null) return file;
        if (!full.Exists) return file with { Missing = true };
        if (full.Length > MarkerLimit) return file with { Binary = true, TooLarge = true };
        var text = File.ReadAllText(full.FullName);
        return text.Contains('\0') ? file with { Binary = true }
            : file with { Markers = Markers(text) };
    }

    // Half of a conflict can be left as well, so the start and the end are both looked for.
    private static int Markers(string text)
    {
        var lines = text.Split('\n');
        return Math.Max(lines.Count(line => line.StartsWith("<<<<<<<", StringComparison.Ordinal)),
            lines.Count(line => line.StartsWith(">>>>>>> ", StringComparison.Ordinal) || line.TrimEnd('\r') == ">>>>>>>"));
    }

    // For each path, the blob and mode Git holds for each side.
    internal async Task<Dictionary<string, Dictionary<int, (string Mode, string Id)>>> StagesAsync(string root,
        CancellationToken token, string which, string? path = null)
    {
        var output = Encoding.UTF8.GetString(await RunAsync(root, token,
            ["--literal-pathspecs", "ls-files", which, "-z", .. path == null ? [] : new[] { "--", path }]));
        var stages = new Dictionary<string, Dictionary<int, (string, string)>>(StringComparer.Ordinal);
        // Each entry is the mode, the blob, the stage, a tab and the path.
        foreach (var entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0 || entry[..tab].Split(' ') is not [var mode, var id, var stage]) continue;
            var name = entry[(tab + 1)..];
            if (!stages.TryGetValue(name, out var sides)) stages.Add(name, sides = []);
            sides[int.Parse(stage, CultureInfo.InvariantCulture)] = (mode, id);
        }
        return stages;
    }

    private async Task<(string Name, int? Step, int? Steps)> OtherSideAsync(string root, GitOperation operation,
        Dictionary<string, string> found, CancellationToken token)
    {
        static string? Line(string path) => File.Exists(path) ? File.ReadLines(path).FirstOrDefault()?.Trim() : null;
        static int? Number(string path) => int.TryParse(Line(path), CultureInfo.InvariantCulture, out var n) ? n : null;
        switch (operation)
        {
            case GitOperation.Merge:
                return (await NameAsync(root, Line(found["MERGE_HEAD"]), null, token), null, null);
            case GitOperation.Rebase:
                var merge = Directory.Exists(found["rebase-merge"]);
                var folder = found[merge ? "rebase-merge" : "rebase-apply"];
                // Git's own counters for a merge rebase include the labels and resets of --rebase-merges.
                var done = merge ? Commands(Path.Combine(folder, "done")) : 0;
                // Commits that go back on top of the ones before them, in another order.
                if (merge && File.Exists(Path.Combine(folder, "interactive")) && (File.Exists(Path.Combine(folder, "squash-onto"))
                        || Line(Path.Combine(folder, "onto")) is { } onto && IsId(onto) && Line(Path.Combine(folder, "orig-head")) is { } orig && IsId(orig)
                            && (await ExecuteAsync(root, token, 1024, ["merge-base", "--is-ancestor", onto, orig])).Code == 0))
                    return ("the earlier commits", done, done + Commands(Path.Combine(folder, "git-rebase-todo")));
                return (await NameAsync(root, Line(Path.Combine(folder, "onto")), Line(Path.Combine(folder, "head-name")), token),
                    merge ? done : Number(Path.Combine(folder, "next")),
                    merge ? done + Commands(Path.Combine(folder, "git-rebase-todo")) : Number(Path.Combine(folder, "last")));
            case GitOperation.CherryPick or GitOperation.Revert:
                var id = Line(found[operation == GitOperation.Revert ? "REVERT_HEAD" : "CHERRY_PICK_HEAD"]);
                // Without that file, only the list of commits still to do is left.
                return (id is { Length: > 8 } ? id[..8] : "the remaining commits", null, null);
            default:
                return ("the other side", null, null);
        }
    }

    // How many lines of a rebase's list make or change a commit.
    private static int Commands(string path) => !File.Exists(path) ? 0 : File.ReadLines(path)
        .Count(line => !line.StartsWith("fixup -C ", StringComparison.Ordinal) && line.Split(' ')[0] is "pick" or "p" or "merge" or "m" or "edit" or "e" or "reword" or "r"
            or "squash" or "s" or "fixup" or "f");

    // A branch at the commit, or else its short ID. A local branch is preferred to a remote one.
    private async Task<string> NameAsync(string root, string? id, string? except, CancellationToken token)
    {
        if (id is not { Length: 40 or 64 } || !id.All(char.IsAsciiHexDigit)) return "the other branch";
        var refs = Encoding.UTF8.GetString(await RunAsync(root, token,
                "for-each-ref", $"--points-at={id}", "--format=%(refname)", "refs/heads", "refs/remotes"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(name => name.Trim())
            .Where(name => name != except && !name.EndsWith("/HEAD", StringComparison.Ordinal)).ToArray();
        var local = refs.FirstOrDefault(name => name.StartsWith("refs/heads/", StringComparison.Ordinal));
        return local?["refs/heads/".Length..] ?? (refs.Length > 0 ? refs[0]["refs/remotes/".Length..] : id[..8]);
    }
}
