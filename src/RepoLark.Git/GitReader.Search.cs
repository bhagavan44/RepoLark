using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Searches the whole history and follows one file through it.
public sealed partial class GitReader : IHistorySearcher
{
    // Starts each commit in the output. No path has two slashes in a row.
    private const string Record = "//";

    // Settings that would change which commits are listed.
    private static readonly string[] SearchSettings =
        ["--no-pager", "--literal-pathspecs", "-c", "log.follow=false", "-c", "log.mailmap=false", "-c", "log.showRoot=true",
         "log", "--no-color", "--no-show-signature", "--no-notes", "--encoding=UTF-8", "-z",
         $"--format={Record}%x00%H%x00%P%x00%an%x00%as%x00%aI%x00%s"];

    public Task<HistorySearchPage> SearchAsync(Repository trustedRoot, HistoryQuery query, int start, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            ArgumentOutOfRangeException.ThrowIfNegative(start);
            Check(query);
            var head = Encoding.ASCII.GetString(await RunAsync(root, token, "rev-parse", "--verify", "HEAD")).Trim();
            if (!query.Tips.Contains(head)) return new HistorySearchPage([], null) { MovedTo = head };

            var ends = await ShallowEndsAsync(root, token);
            var (found, next) = await PageAsync(root, query, start, token);
            // A commit named by its ID comes first. It can turn up again where its message matches.
            if (start == 0 && query is { Follow: false, Text: { } id }) found.InsertRange(0, await NamedAsync(root, query, id, token));
            return new HistorySearchPage(ends.Count == 0 ? found
                : found.Select(match => match with { AtBoundary = ends.Contains(match.Commit.Id) }).ToArray(), next)
            {
                Shallow = ends.Count > 0
            };
        }, token);

    // Git lists merges that did not change the path itself, so those go here, and more is read when that leaves too
    // few. Next counts what Git listed.
    private async Task<(List<HistoryMatch> Found, int? Next)> PageAsync(string root, HistoryQuery query, int start, CancellationToken token)
    {
        for (var limit = HistoryPage.Size + 1; ; limit *= 2)
        {
            // Git applies --skip before it follows a file, which would count commits that do not touch it and miss
            // renames. So each page is read from the tips again, and what came before it is dropped.
            var read = await FindAsync(root, token, query.Follow
                ? [$"--max-count={start + limit}", .. Changes, "--name-status", "-M", "--follow", .. query.Tips, "--", query.Path!]
                : [$"--skip={start}", $"--max-count={limit}", .. query.Text is { } text ? new[] { $"--grep={text}" } : [], .. Filters(query)]);
            if (query.Follow) read.RemoveRange(0, Math.Min(start, read.Count));
            var kept = Enumerable.Range(0, read.Count).Where(i => query.Path == null || read[i].Changed.Length > 0)
                .Take(HistoryPage.Size + 1).ToArray();
            if (kept.Length <= HistoryPage.Size && read.Count >= limit) continue;
            return (kept.Take(HistoryPage.Size)
                    .Select(i => new HistoryMatch(read[i].Commit, query.Follow ? Change(read[i].Changed) : null)).ToList(),
                kept.Length > HistoryPage.Size ? start + kept[HistoryPage.Size] : null);
        }
    }

    // For a merge, only what differs from every parent.
    private static readonly string[] Changes = ["-c", "--no-ext-diff", "--no-textconv"];

    // The text goes to Git inside an option's value and the path after "--", so neither can be read as an option.
    // A line break would split the text into several patterns.
    private static void Check(HistoryQuery query)
    {
        if (query.Tips.Count == 0 || !query.Tips.All(IsId)) throw new InvalidDataException();
        if (new[] { query.Text, query.Author }.Any(value => value != null && (value.Length == 0 || value.AsSpan().IndexOfAny('\0', '\r', '\n') >= 0))
            || query.Path != null && (query.Path.Length == 0 || query.Path.Contains('\0')))
            throw new InvalidDataException();
        if (query.Follow && (query.Path == null || query.Text != null || query.Author != null || query.From != null || query.To != null))
            throw new ArgumentException("Only a path can be followed.", nameof(query));
    }

    // Everything but the text, ending with the tips and the path. Nothing may follow it.
    private static string[] Filters(HistoryQuery query, string? from = null) =>
    [
        "--fixed-strings", "--regexp-ignore-case",
        .. query.Author is { } author ? new[] { $"--author={author}" } : [],
        .. query.From is { } after ? new[] { $"--max-age={Math.Max(0, after.ToUnixTimeSeconds())}" } : [],
        .. query.To is { } before ? new[] { $"--min-age={Math.Max(0, before.ToUnixTimeSeconds())}" } : [],
        // Without --full-history Git leaves out a side branch whose changes did not survive the merge.
        .. query.Path != null ? [.. Changes, "--name-only", "--full-history"] : new[] { "--no-patch" },
        .. from == null ? query.Tips : [from], "--", .. query.Path is { } path ? new[] { path } : []
    ];

    // The commits whose ID starts with the text, when they are part of the history and pass the other filters.
    private async Task<List<HistoryMatch>> NamedAsync(string root, HistoryQuery query, string prefix, CancellationToken token)
    {
        var found = new List<HistoryMatch>();
        if (prefix.Length is < 4 or > 64 || !prefix.All(char.IsAsciiHexDigit)) return found;
        var output = await RunAsync(root, token, "rev-parse", $"--disambiguate={prefix.ToLowerInvariant()}");
        var ids = Encoding.ASCII.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(id => id.Trim());
        foreach (var id in ids.Take(20)) // Four characters can name many objects in a large repository.
        {
            if (!IsId(id)) throw new InvalidDataException();
            var (type, _, _) = await ExecuteAsync(root, token, 1024, ["cat-file", "-e", $"{id}^{{commit}}"]);
            if (type != 0) continue;
            var reachable = false;
            foreach (var tip in query.Tips)
                if (reachable |= await SameAsync(root, token, "merge-base", "--is-ancestor", id, tip)) break;
            if (!reachable) continue;
            // Git goes on to an ancestor when the commit itself does not pass.
            found.AddRange((await FindAsync(root, token, ["--max-count=1", .. Filters(query, id)]))
                .Where(read => read.Commit.Id == id && (query.Path == null || read.Changed.Length > 0)).Select(read => new HistoryMatch(read.Commit)));
        }
        return found;
    }

    // Where a shallow clone was cut off. Empty in a complete one.
    private async Task<HashSet<string>> ShallowEndsAsync(string root, CancellationToken token)
    {
        var answer = await RunAsync(root, token, "rev-parse", "--is-shallow-repository", "--git-path", "shallow");
        var lines = Encoding.UTF8.GetString(answer).TrimEnd('\r', '\n').Split('\n', 2);
        if (lines[0].Trim() != "true" || lines.Length != 2) return [];
        var ids = await File.ReadAllLinesAsync(Path.Combine(root, lines[1].TrimEnd('\r')), token);
        return ids.Select(id => id.Trim()).Where(IsId).ToHashSet(StringComparer.Ordinal);
    }

    // Each commit with what Git said after it: names, or a status and its names.
    private async Task<List<(Commit Commit, string[] Changed)>> FindAsync(string root, CancellationToken token, string[] arguments,
        byte[]? input = null)
    {
        var fields = Encoding.UTF8.GetString(await RunLimitedAsync(root, token, 16 * 1024 * 1024,
            [.. SearchSettings, .. arguments], input: input)).Split('\0');
        if (fields[^1] != "") throw new InvalidDataException();
        var found = new List<(Commit, string[])>();
        for (var i = 0; i < fields.Length - 1;)
        {
            token.ThrowIfCancellationRequested();
            if (fields[i] != Record || i + 7 > fields.Length - 1) throw new InvalidDataException();
            var parents = fields[i + 2].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!IsId(fields[i + 1]) || !parents.All(IsId)) throw new InvalidDataException();
            var commit = new Commit(fields[i + 1], parents, fields[i + 3], fields[i + 4], fields[i + 6]) { When = ParseTime(fields[i + 5]) };
            i += 7;
            // Git separates the names from the commit with a line break, or for a merge with an empty field.
            var changed = new List<string>();
            for (; i < fields.Length - 1 && fields[i] != Record; i++)
            {
                var field = changed.Count == 0 && fields[i].StartsWith('\n') ? fields[i][1..] : fields[i];
                if (field.Length > 0) changed.Add(field);
            }
            found.Add((commit, [.. changed]));
        }
        return found;
    }

    // A status and the name, with the old name between them for a rename or copy. A merge has a letter for each
    // parent and one name.
    private static FileChange Change(string[] changed) => changed switch
    {
        [var status, var path] when status.All(char.IsAsciiLetterUpper) => new(path, $"{(status.Length == 1 ? status[0] : 'M')}."),
        [['R' or 'C', ..] status, var original, var path] => new(path, $"{status[0]}.", original),
        _ => throw new InvalidDataException()
    };
}
