using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// The stash list, what each stash holds, and what making or applying one would do.
public sealed partial class GitReader : IStashReader
{
    internal async Task<StashEntry[]> StashesAsync(string root, CancellationToken token)
    {
        var output = await RunAsync(root, token, "-c", "log.showSignature=false", "stash", "list", "-z", "--encoding=UTF-8",
            "--format=%H%x00%P%x00%cI%x00%s");
        var fields = Encoding.UTF8.GetString(output).Split('\0');
        if (fields[^1] != "" || (fields.Length - 1) % 4 != 0) throw new InvalidDataException();
        return fields[..^1].Chunk(4).Select((entry, position) =>
        {
            var parents = entry[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!IsId(entry[0]) || !parents.All(IsId)) throw new InvalidDataException();
            var stash = new StashEntry(entry[0], position, entry[3]) { When = ParseTime(entry[2]) };
            // The branch, the index and, when they were taken, the untracked files.
            return parents.Length is 2 or 3
                ? stash with { Base = parents[0], Index = parents[1], Untracked = parents.ElementAtOrDefault(2) } : stash;
        }).ToArray();
    }

    private static (string Base, string Index) Parts(StashEntry stash) =>
        IsId(stash.Id) && stash is { Base: { } from, Index: { } index } && IsId(from) && IsId(index)
            && (stash.Untracked == null || IsId(stash.Untracked)) ? (from, index)
        : throw new RefusedException("This entry was not made by git stash, so RepoLark cannot read it.");

    public Task<IReadOnlyList<FileChange>> StashFilesAsync(Repository trustedRoot, StashEntry stash, CancellationToken token) =>
        Task.Run<IReadOnlyList<FileChange>>(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var (from, index) = Parts(stash);
            var staged = await RawAsync(root, token, "diff-tree", "-r", from, index);
            var unstaged = await RawAsync(root, token, "diff-tree", "-r", index, stash.Id);
            var untracked = stash.Untracked == null ? [] : await TrackedAsync(root, stash.Untracked, token);
            char Code(Dictionary<string, RawChange> side, string path) => side.TryGetValue(path, out var change) ? change.Action : '.';
            return staged.Keys.Union(unstaged.Keys).Select(path => new FileChange(path, $"{Code(staged, path)}{Code(unstaged, path)}"))
                .Concat(untracked.Select(path => new FileChange(path, "??")))
                .OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
        }, token);

    public async Task<(string? Staged, string? Unstaged)> StashDiffAsync(Repository trustedRoot, StashEntry stash, FileChange file,
        CancellationToken token, bool ignoreSpacing = false)
    {
        var (from, index) = Parts(stash);
        Task<string> Diff(string id, params string[] parents) =>
            CommitDiffAsync(trustedRoot, new(id, parents, "", "", ""), file, token, ignoreSpacing: ignoreSpacing);
        if (file.Untracked) return (null, stash.Untracked == null ? null : await Diff(stash.Untracked));
        return (file.Staged ? await Diff(index, from) : null, file.Unstaged ? await Diff(stash.Id, index) : null);
    }

    internal Task<StashScope> PreviewStashAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var status = await ReadAsync(trustedRoot, token);
            return new StashScope(status) { Problem = await ProblemAsync() };

            async Task<string?> ProblemAsync()
            {
                var (operation, _) = await OperationAsync(root, token);
                if (OperationRules.Blocked(operation, status.Files.Any(file => file.Conflict)) is { } reason) return reason;
                if (status.Head == null) return "There is no commit yet, and Git needs one to make a stash.";
                var named = status.Files.Where(file => file.Code == ".A").Select(file => file.Path).ToArray();
                if (named.Length > 0)
                    return $"Git cannot stash {MergeRules.Names(named)} while only the name is staged. Stage the content or unstage "
                        + $"{(named.Length == 1 ? "it" : "them")} first.";
                // The deleted file comes back, and Git would write it over whatever has its name now, also an ignored file.
                var staged = await RawAsync(root, token, "diff-index", "--cached", status.Head);
                string[] Paths(char action) => staged.Where(pair => pair.Value.Action == action).Select(pair => pair.Key).ToArray();
                return InTheWay(root, Paths('D'), Paths('A'), token) is { Length: > 0 } there
                    ? $"{MergeRules.Names(there)} {(there.Length == 1 ? "is" : "are")} still here, and a deletion staged there would "
                        + "make Git write over it. Unstage the deletion first." : null;
            }
        }, token);

    internal Task<StashPreview> PreviewApplyAsync(Repository trustedRoot, StashEntry stash, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var (from, index) = Parts(stash);
            var status = await ReadAsync(trustedRoot, token);
            var preview = new StashPreview(stash, status);
            if (status.Head is not { } head) return preview;

            // Local changes are left out of this, as one that the stash touches too blocks it anyway.
            var merged = await TryMergeAsync(root, from, head, stash.Id, token);
            var changes = merged == null ? await RawAsync(root, token, "diff-tree", "-r", from, stash.Id)
                : await RawAsync(root, token, "diff-tree", "-r", head, merged.Value.Tree);
            var untracked = stash.Untracked == null ? [] : await TrackedAsync(root, stash.Untracked, token);
            var conflicts = (merged?.Conflicts ?? []).ToHashSet(StringComparer.Ordinal);
            var files = conflicts.Select(path => new FileChange(path, "UU"))
                .Concat(changes.Where(pair => !conflicts.Contains(pair.Key)).Select(pair => new FileChange(pair.Key, $"{pair.Value.Action}.")))
                .Concat(untracked.Order(StringComparer.Ordinal).Select(path => new FileChange(path, "??"))).ToArray();

            var staged = await StagedAsync();
            var touched = changes.Keys.Concat(conflicts).Concat(staged.Files).ToHashSet(StringComparer.Ordinal);
            var edited = status.Files.Where(file => !file.Untracked).SelectMany(file => file.OriginalPath == null
                ? new[] { file.Path } : [file.Path, file.OriginalPath]).Where(touched.Contains).Distinct().ToArray();
            var added = changes.Where(pair => pair.Value.Action != 'D').Select(pair => pair.Key);
            if (merged == null)
            {
                // These are the changes in the stash, so a file can be new there and known here.
                var known = await TrackedAsync(root, head, token);
                added = added.Where(path => !known.Contains(path));
            }
            else added = added.Where(path => changes[path].Action == 'A');
            return preview with
            {
                Files = files.Take(StashPreview.Limit).ToArray(),
                FileCount = files.Length,
                Conflicts = merged?.Conflicts,
                Edited = edited,
                InTheWay = InTheWay(root, added.Except(edited).Concat(untracked),
                    changes.Where(pair => pair.Value.Action == 'D').Select(pair => pair.Key), token),
                Staged = staged.Files.Count,
                StagedProblem = staged.Problem
            };

            async Task<(IReadOnlyCollection<string> Files, string? Problem)> StagedAsync()
            {
                // What the branch has by now does not need to be staged again.
                if ((await RawAsync(root, token, "diff-tree", "-r", head, index)).Count == 0) return ([], null);
                var paths = (await RawAsync(root, token, "diff-tree", "-r", from, index)).Keys;
                if (paths.Count == 0) return ([], null);
                // Git takes the staged changes made since out of the index before it fails.
                if (status.Files.Any(file => file.Staged)) return (paths, "you have staged other changes");
                if (conflicts.Count > 0) return (paths, "the files with conflicts have to be resolved first");
                try
                {
                    var patch = await RunAsync(root, token, "diff-tree", "-r", "--binary", "--no-color", "--no-ext-diff", "--no-textconv", from, index, "--");
                    // This is how Git itself brings it back, only without writing anything.
                    var (code, _, _) = await ExecuteAsync(root, token, 1024 * 1024, ["apply", "--cached", "--check"], patch);
                    return (paths, code == 0 ? null : "lines in or beside them have changed since");
                }
                catch (InvalidDataException)
                {
                    return (paths, "they are too large to check first");
                }
            }
        }, token);
}
