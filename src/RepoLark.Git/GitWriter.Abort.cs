using RepoLark.Core;

namespace RepoLark.Git;

// What an abort would throw away. Git restores what the stopped command changed, and takes anything staged since for
// part of it.
public sealed partial class GitWriter
{
    public async Task<AbortPreview> PreviewAbortAsync(Repository trustedRoot, CancellationToken token)
    {
        var state = await StateAsync(trustedRoot, token);
        var operation = state.Operation;
        if (operation is not (GitOperation.Merge or GitOperation.Rebase or GitOperation.CherryPick or GitOperation.Revert))
            throw new RefusedException("There is nothing to abort here.");
        var reader = new GitReader(Executable);
        var root = Root(trustedRoot);
        var (_, paths) = await reader.OperationAsync(root, token);
        var unmerged = await reader.StagesAsync(root, token, "-u");
        var edited = new List<string>();
        foreach (var file in state.Files.Where(file => !file.Resolved))
            if (await EditedAsync(trustedRoot, file.Path, unmerged.GetValueOrDefault(file.Path) ?? [], token)) edited.Add(file.Path);

        return new(operation, await BlockedAsync(), state.Files.Where(file => file.Resolved).Select(file => file.Path).ToArray(), edited);

        async Task<string?> BlockedAsync()
        {
            var status = await reader.ReadAsync(trustedRoot, token);
            // Git leaves other unstaged changes alone, but not on top of staged ones. A rebase puts every file back.
            var loose = status.Files.Where(file => file.Unstaged && file.IndexEntry?.StartsWith(Submodule, StringComparison.Ordinal) != true
                && (operation == GitOperation.Rebase || file.Staged)).Select(file => file.Path).ToArray();
            if (loose.Length > 0)
                return $"Aborting would lose your unstaged edits in {MergeRules.Names(loose)}. "
                    + (loose.All(path => state.Files.Any(file => file.Path == path && file.Resolved))
                        ? $"Select Undo choice for {(loose.Length == 1 ? "it" : "them")} first, to see what is lost."
                        : "Keep a copy of them elsewhere and put the files back first, or finish instead.");

            var staged = await reader.RawAsync(root, token, "diff-index", "--cached", "HEAD");
            var (own, handled) = await ExpectedAsync(reader, root, operation, paths, token);
            handled.UnionWith(state.Files.Select(file => file.Path));
            var added = staged.Where(pair => !handled.Contains(pair.Key)
                && (!own.TryGetValue(pair.Key, out var expected) || expected != null && expected != pair.Value))
                .Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray();
            if (added.Length > 0)
                return $"Aborting would lose what was staged separately in {MergeRules.Names(added)}. "
                    + "Unstage it with git restore --staged first, or finish instead.";

            // What the abort brings back can meet a file made since.
            static string? Line(string path) => File.Exists(path) ? File.ReadLines(path).FirstOrDefault()?.Trim() : null;
            var orig = operation == GitOperation.Rebase
                ? Line(Path.Combine(paths[Directory.Exists(paths["rebase-merge"]) ? "rebase-merge" : "rebase-apply"], "orig-head"))
                : Line(Path.Combine(Path.GetDirectoryName(paths["sequencer/todo"])!, "head"));
            var returning = orig != null && IsCommitId(orig) ? await reader.RawAsync(root, token, "diff-index", "--cached", orig) : staged;
            return GitReader.InTheWay(root, returning.Where(pair => pair.Value.Action == 'D').Select(pair => pair.Key),
                returning.Where(pair => pair.Value.Action == 'A').Select(pair => pair.Key), token) is { Length: > 0 } inTheWay
                ? $"Aborting would write over {MergeRules.Names(inTheWay)}, which Git does not track now. Move "
                    + $"{(inTheWay.Length == 1 ? "it" : "them")} first." : null;
        }
    }

    // What the stopped command staged itself, by path, and the files it left to be resolved. A null value means that it
    // did touch the file, but nobody can say what it staged.
    private static async Task<(Dictionary<string, GitReader.RawChange?> Own, HashSet<string> Conflicts)> ExpectedAsync(GitReader reader,
        string root, GitOperation operation, Dictionary<string, string> paths, CancellationToken token)
    {
        var own = new Dictionary<string, GitReader.RawChange?>(StringComparer.Ordinal);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        var file = operation switch
        {
            GitOperation.Merge => paths["MERGE_HEAD"],
            GitOperation.CherryPick => paths["CHERRY_PICK_HEAD"],
            GitOperation.Revert => paths["REVERT_HEAD"],
            _ => Path.Combine(Path.GetDirectoryName(paths["MERGE_HEAD"])!, "REBASE_HEAD")
        };
        // Between two commits of a list, nothing is staged by Git.
        var heads = File.Exists(file) ? File.ReadAllLines(file).Select(line => line.Trim()).Where(IsCommitId).ToArray() : [];
        foreach (var id in heads)
        {
            string head = (await reader.HeadAsync(root, token)).Id;
            // A merge brings in all since the branches parted. The others bring in one commit, or take it out.
            (string? From, string To)[] sides = operation == GitOperation.Merge
                ? [(await reader.PartedAsync(root, head, id, token), id)]
                : (await reader.CommitAsync(root, id, token)).Parents
                    .Select(parent => operation == GitOperation.Revert ? ((string?)id, parent) : (parent, id)).ToArray();
            if (heads.Length == 1 && sides is [var (from, to)]
                && await reader.TryMergeAsync(root, operation == GitOperation.Merge ? null : from, head, to, token) is { } merged)
            {
                foreach (var (path, change) in await reader.RawAsync(root, token, "diff-tree", "-r", head, merged.Tree)) own[path] = change;
                conflicts.UnionWith(merged.Conflicts);
                continue;
            }
            // The first commit of a repository brings in all its files.
            if (operation == GitOperation.Rebase && sides.Length == 0)
                foreach (var path in await reader.TrackedAsync(root, id, token)) own[path] = null;
            foreach (var side in sides.Where(side => side.From != null))
                foreach (var path in (await reader.RawAsync(root, token, "diff-tree", "-r", side.From!, side.To)).Keys) own[path] = null;
        }
        return (own, conflicts);
    }
}
