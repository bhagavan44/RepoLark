using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitReader : IBranchComparer
{
    public Task<BranchComparison> CompareAsync(Repository trustedRoot, string ours, string theirs, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            if (!IsId(ours) || !IsId(theirs)) throw new InvalidDataException();
            var counts = Encoding.ASCII.GetString(await RunAsync(root, token,
                "rev-list", "--left-right", "--count", $"{ours}...{theirs}", "--")).Trim().Split('\t');
            if (counts.Length != 2) throw new InvalidDataException();
            var ahead = int.Parse(counts[0], CultureInfo.InvariantCulture);
            var behind = int.Parse(counts[1], CultureInfo.InvariantCulture);

            // It exits with 1, and says nothing, when there is none.
            var (code, output, error) = await ExecuteAsync(root, token, 4096, ["merge-base", ours, theirs]);
            if (code is not (0 or 1)) throw new GitException("Git command failed.", error) { ExitCode = code };
            var parted = Encoding.ASCII.GetString(output).Trim();
            if (parted.Length > 0 && !IsId(parted)) throw new InvalidDataException();

            async Task<IReadOnlyList<Commit>> Only(int count, string from, string to) => count == 0 ? []
                : await LogAsync(root, token, $"--max-count={BranchComparison.Limit}", $"{from}..{to}");
            return new BranchComparison(ours, theirs)
            {
                Ahead = ahead,
                Behind = behind,
                OnlyOurs = await Only(ahead, theirs, ours),
                OnlyTheirs = await Only(behind, ours, theirs),
                Base = parted.Length == 0 ? null : (await LogAsync(root, token, "--max-count=1", parted)).Single(),
                Files = behind == 0 || parted.Length == 0 ? [] : await ChangedAsync(root, parted, theirs, token)
            };
        }, token);

    // Names only, without looking for renames, so that a partial clone has everything this needs.
    private async Task<IReadOnlyList<FileChange>?> ChangedAsync(string root, string from, string to, CancellationToken token)
    {
        try
        {
            var fields = Encoding.UTF8.GetString(await RunAsync(root, token, "diff-tree", "-r", "--no-commit-id",
                "--name-status", "-z", "--no-renames", "--no-ext-diff", "--no-textconv", from, to, "--")).Split('\0');
            if (fields[^1].Length != 0 || fields.Length % 2 == 0) throw new InvalidDataException();
            var files = new FileChange[fields.Length / 2];
            for (var i = 0; i < files.Length; i++) files[i] = new(fields[2 * i + 1], $"{fields[2 * i][0]}.");
            return files;
        }
        catch (Exception ex) when (ex is GitException or InvalidDataException && !token.IsCancellationRequested)
        {
            // Too many to list, or trees that were never downloaded. The commits still say what is coming.
            return null;
        }
    }
}
