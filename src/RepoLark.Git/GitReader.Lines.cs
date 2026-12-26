using System.Globalization;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Which commit last changed each line of a file.
public sealed partial class GitReader : ILineAuthorReader
{
    // As plain "git blame" would answer, apart from what a setting can change without saying so.
    private static readonly string[] BlameSettings =
    [
        "--no-pager", "--no-optional-locks",
        // Git marks the first commit unless this is on, and the parser expects the mark.
        "-c", "blame.showRoot=false",
        "blame", "--porcelain", "--encoding=UTF-8",
        // Git would show what a program made of the file, and run that program.
        "--no-textconv",
        // blame.ignoreRevsFile credits lines to a commit that did not write them, and stops Git when the file is
        // missing. Only this option clears it, and Git had the option before it had the setting.
        "--no-ignore-revs-file"
        // A mailmap stays in use, as Git always applies it here. diff.algorithm does too, as it does for diffs.
        // blame.showEmail, blame.date, blame.coloring and blame.blankBoundary do not reach this format.
    ];

    public Task<LineAuthors> LineAuthorsAsync(Repository trustedRoot, string commitId, string path, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            if (!IsId(commitId) || path.Length == 0 || path.Contains('\0')) throw new InvalidDataException();
            var (reason, empty) = await CheckFileAsync(root, commitId, path, token);
            if (reason != null || empty) return new LineAuthors([], []) { Unavailable = reason };

            var ends = await ShallowEndsAsync(root, token);
            var parser = new BlameParser();
            // Read as it arrives, so the whole answer is never held twice.
            var (code, _, error) = await ExecuteAsync(root, token, 16 * 1024 * 1024,
                [.. BlameSettings, commitId, "--", path], read: parser.Read);
            if (code != 0) throw new GitException("Git command failed.", error);
            var blamed = parser.Finish();

            // The details that open beside the lines need parents, which blame does not give.
            var ids = Encoding.ASCII.GetBytes(string.Concat(blamed.Commits.Keys.Select(id => id + "\n")));
            var commits = (await FindAsync(root, token, ["--no-walk=unsorted", "--no-patch", "--stdin"], ids))
                .ToDictionary(read => read.Commit.Id, read => read.Commit with { Author = blamed.Commits[read.Commit.Id].Author });
            if (commits.Count != blamed.Commits.Count) throw new InvalidDataException();
            return new LineAuthors(blamed.Lines, blamed.Groups.Select(group =>
                new LineRange(commits[group.Id], group.Start, group.Count, group.Path, group.OriginalStart)
                {
                    Boundary = blamed.Commits[group.Id].Boundary, MayBeOlder = ends.Contains(group.Id)
                }).ToArray());
        }, token);

    // Says whether blame has lines to work on. It would follow a binary or very large file through the whole
    // history before that came to light.
    private async Task<(LinesUnavailable? Reason, bool Empty)> CheckFileAsync(string root, string commitId, string path, CancellationToken token)
    {
        // "mode type object size TAB path"
        var listed = Encoding.UTF8.GetString(await RunAsync(root, token,
            "--literal-pathspecs", "ls-tree", "-z", "-l", "--full-tree", commitId, "--", path));
        var entry = listed.Split('\0', 2)[0].Split('\t', 2);
        // A path that ends in a slash lists what is in the folder.
        if (entry.Length != 2 || entry[1] != path) return (LinesUnavailable.Missing, false);
        var fields = entry[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 4 || !IsId(fields[2])) throw new InvalidDataException();
        switch (fields[0], fields[1])
        {
            case ("160000", _): return (LinesUnavailable.Submodule, false);
            case ("120000", _): return (LinesUnavailable.SymbolicLink, false);
            case (_, not "blob"): return (LinesUnavailable.Missing, false);
        }
        if (!long.TryParse(fields[3], CultureInfo.InvariantCulture, out var size)) throw new InvalidDataException();
        if (size == 0) return (null, true);
        if (size > ILineAuthorReader.MaxBytes) return (LinesUnavailable.TooLarge, false);
        var content = await RunLimitedAsync(root, token, ILineAuthorReader.MaxBytes, ["cat-file", "blob", fields[2]]);
        // Git looks for a zero byte in the same place to tell that a file is binary.
        if (content.AsSpan(0, Math.Min(content.Length, 8000)).Contains((byte)0)) return (LinesUnavailable.Binary, false);
        var lines = content.AsSpan().Count((byte)'\n') + (content[^1] == '\n' ? 0 : 1);
        return (lines > ILineAuthorReader.MaxLines ? LinesUnavailable.TooLarge : null, false);
    }
}
