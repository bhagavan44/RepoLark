using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// The latest commit, what is staged on top of it and which remote branches have it.
public sealed partial class GitReader
{
    internal Task<AmendPreview> PreviewAmendAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var (operation, _) = await OperationAsync(root, token);
            if (OperationRules.Blocked(operation, (await StagesAsync(root, token, "-u")).Count > 0) is { } reason)
                throw new InterruptedException(reason);
            var bisecting = await ValueAsync(root, token, "rev-parse", "--git-path", "BISECT_LOG") ?? throw new InvalidDataException();
            if (File.Exists(Path.GetFullPath(bisecting, root))) throw new InterruptedException("Finish the bisect first.");

            var id = await ValueAsync(root, token, "rev-parse", "--quiet", "--verify", "HEAD^{commit}")
                ?? throw new RefusedException("There is no commit to amend yet.");
            var commit = await CommitAsync(root, id, token);
            // In a shallow clone, or with a replaced commit, Git shows and would write other parents than the commit has.
            var written = Encoding.UTF8.GetString(await RunAsync(root, token, "--no-replace-objects", "cat-file", "commit", id));
            var parents = written.Split('\n').TakeWhile(line => line.Length > 0)
                .Where(line => line.StartsWith("parent ", StringComparison.Ordinal)).Select(line => line["parent ".Length..]);
            if (!parents.SequenceEqual(commit.Parents))
                throw new RefusedException("This clone does not have the real parents of the latest commit, so amending would lose them.");

            var staged = await StagedAsync(root, id, token);
            var preview = new AmendPreview(await ValueAsync(root, token, "symbolic-ref", "--quiet", "HEAD"), commit, await MessageAsync(root, id, token))
            {
                Staged = Listed(staged),
                StagedKey = Key(staged),
                Remotes = await RemotesWithAsync(root, id, token)
            };
            try
            {
                var files = Listed(await StagedAsync(root, commit.Parents.FirstOrDefault() ?? await EmptyTreeAsync(root, token), token));
                return preview with { Files = files.Take(AmendPreview.Limit).ToArray(), FileCount = files.Length };
            }
            catch (Exception ex) when (ex is GitException or InvalidDataException && !token.IsCancellationRequested)
            {
                // Too many to list, or a parent that was never downloaded.
                return preview with { Files = null };
            }
        }, token);

    // What the index holds that the commit or tree does not. A file only announced with "add --intent-to-add" is not in
    // a commit either.
    private Task<Dictionary<string, RawChange>> StagedAsync(string root, string tree, CancellationToken token) =>
        RawAsync(root, token, "diff-index", "--cached", "--ita-invisible-in-index", "--ignore-submodules=none", tree);

    // What a tree holds that the commit does not, told apart in the same way as what is staged.
    internal async Task<string> StagedKeyAsync(string root, string commit, string tree, CancellationToken token) =>
        Key(await RawAsync(root, token, "diff-tree", "-r", "--ignore-submodules=none", commit, tree));

    private static string Key(Dictionary<string, RawChange> changes) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Concat(changes.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Value.Action} {pair.Value.Mode} {pair.Value.Id} {pair.Key}\0")))));

    private static FileChange[] Listed(Dictionary<string, RawChange> changes) =>
        changes.Select(pair => new FileChange(pair.Key, $"{pair.Value.Action}.")).ToArray();

    private async Task<string> EmptyTreeAsync(string root, CancellationToken token) =>
        await ValueAsync(root, token, "hash-object", "-t", "tree", "--stdin") ?? throw new InvalidDataException();

    private async Task<string> MessageAsync(string root, string commit, CancellationToken token)
    {
        var bytes = await RunAsync(root, token, "--no-pager", "log", "--max-count=1", "--no-color", "--no-show-signature", "--no-notes",
            "--no-patch", "--encoding=UTF-8", "--format=%B", commit, "--");
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimEnd('\r', '\n');
        }
        catch (DecoderFallbackException)
        {
            throw new RefusedException("The message of the latest commit is not valid text, so RepoLark cannot keep it. Amend it with Git instead.");
        }
    }

    private async Task<string[]?> RemotesWithAsync(string root, string commit, CancellationToken token)
    {
        const string remotes = "refs/remotes/";
        try
        {
            // An alias such as origin/HEAD is left out.
            return Encoding.UTF8.GetString(await RunAsync(root, token, "for-each-ref", "--format=%(refname)%00%(symref)", "--contains", commit, remotes))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\0'))
                .Where(fields => fields is [_, ""]).Select(fields => fields[0][remotes.Length..]).ToArray();
        }
        catch (GitException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }
}
