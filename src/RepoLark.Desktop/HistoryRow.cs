using RepoLark.Core;

namespace RepoLark.Desktop;

// A branch, remote branch or tag at a commit. The description also says which of these it is.
internal sealed record RefChip(string Name, string Description);

internal sealed record HistoryRow(GraphRow Graph, IReadOnlyList<RefChip> Refs)
{
    private static readonly RefChip Head = new("HEAD", "HEAD, the commit you are on");

    public Commit Commit => Graph.Commit;

    // The table has room for HEAD and one name. A last chip counts the others and lists them in its tooltip.
    public IReadOnlyList<RefChip> Chips { get; } = Shorten(Refs);

    // One chip for all of them, where even those do not fit.
    public RefChip? Chip { get; } = Refs.Count < 2 ? Refs.FirstOrDefault()
        : new($"+{Refs.Count}", string.Join(Environment.NewLine, Refs.Select(r => r.Description)));

    public string Age => RelativeTime.Format(Commit.When, DateTimeOffset.Now) ?? Commit.Date;
    public string ExactTime => Commit.When?.LocalDateTime.ToString("f") ?? Commit.Date;

    public string Automation => string.Join(", ",
        [Commit.Subject, .. Refs.Select(r => r.Description), Commit.Author, Commit.ShortId, Age]);

    // Core joins labels such as "Branch main" and "Tag v1.0". Git does not allow spaces in a ref name.
    public static HistoryRow Create(GraphRow graph, string? head, string? branch)
    {
        var refs = graph.Commit.Labels.Split(" · ", StringSplitOptions.RemoveEmptyEntries)
            .Select(label => new RefChip(label[(label.IndexOf(' ') + 1)..], label))
            .OrderByDescending(chip => chip.Description == $"Branch {branch}").ToList();
        if (graph.Commit.Id == head) refs.Insert(0, Head);
        return new(graph, refs);
    }

    private static IReadOnlyList<RefChip> Shorten(IReadOnlyList<RefChip> refs)
    {
        var shown = refs.Count > 0 && refs[0] == Head ? 2 : 1;
        if (refs.Count <= shown) return refs;
        var rest = refs.Skip(shown).Select(r => r.Description).ToArray();
        return [.. refs.Take(shown), new($"+{rest.Length}", string.Join(Environment.NewLine, rest))];
    }
}
