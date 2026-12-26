using System.Text;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitLineAuthorTests
{
    private static GitReader Git => new(GitReader.Discover()!);

    private static string Head(RepositoryFixture repo) => repo.Run("rev-parse", "HEAD");

    private static string Save(RepositoryFixture repo, string path, string text, string message, string author = "Avery Chen")
    {
        var full = Path.Combine(repo.Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        repo.Run("--literal-pathspecs", "add", "--", path);
        return Commit(repo, message, author);
    }

    private static string Commit(RepositoryFixture repo, string message, string author)
    {
        repo.Run("commit", "-m", message, $"--author={author} <someone@example.invalid>");
        return Head(repo);
    }

    private static Task<LineAuthors> ReadAsync(RepositoryFixture repo, string commit, string path) =>
        Git.LineAuthorsAsync(new(repo.Root), commit, path, TestContext.Current.CancellationToken);

    private static string Lines(params string[] lines) => string.Join('\n', lines) + "\n";

    private sealed record Line(string Id, int Original, int Number, string Author, long Time, bool Boundary, string Text);

    // What "git blame" itself says, with everything repeated for each line. The fixture trims the end of the last one.
    private static Line[] Blame(RepositoryFixture repo, string commit, string path)
    {
        var said = new List<Line>();
        var headers = new List<string>();
        foreach (var line in repo.Run("blame", "--line-porcelain", commit, "--", path).Split('\n'))
        {
            if (!line.StartsWith('\t'))
            {
                headers.Add(line);
                continue;
            }
            var place = headers[0].Split(' ');
            string Value(string name) => headers.Single(h => h.StartsWith(name + " ", StringComparison.Ordinal))[(name.Length + 1)..];
            said.Add(new(place[0], int.Parse(place[1]), int.Parse(place[2]), Value("author"), long.Parse(Value("author-time")),
                headers.Contains("boundary"), line[1..].TrimEnd('\r')));
            headers.Clear();
        }
        return [.. said];
    }

    private static Line[] Flatten(LineAuthors read) => read.Ranges.SelectMany(range => Enumerable.Range(0, range.Count)
        .Select(i => new Line(range.Commit.Id, range.OriginalStart + i, range.Start + i, range.Commit.Author,
            range.Commit.When!.Value.ToUnixTimeSeconds(), range.Boundary, read.Lines[range.Start + i - 1]))).ToArray();

    private static async Task<LineAuthors> SameAsGitAsync(RepositoryFixture repo, string commit, string path)
    {
        var read = await ReadAsync(repo, commit, path);
        Assert.Null(read.Unavailable);
        Assert.Equal(Blame(repo, commit, path), Flatten(read));
        Assert.Equal(read.Lines.Count, read.Ranges.Sum(range => range.Count));
        return read;
    }

    [Fact]
    public async Task MatchesGitAfterEditsARenameAndRepeatedAuthors()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        string[] body = [.. Enumerable.Range(1, 30).Select(n => $"line {n}")];
        var added = Save(repo, "src/old name.txt", Lines(body), "Add");
        repo.Date = "2025-01-02T03:04:05+0530";
        (body[4], body[5], body[6]) = ("five", "six\twith a tab", "");
        var edited = Save(repo, "src/old name.txt", Lines(body), "Edit three lines", "Zoë Ōtsuka 日本");
        repo.Run("mv", "src/old name.txt", "src/日本 \"new\".txt".Replace("\"", OperatingSystem.IsWindows() ? "" : "\""));
        var path = repo.Run("-c", "core.quotePath=false", "ls-files", "-z", "src").TrimEnd('\0');
        var moved = Commit(repo, "Rename", "Bo");
        repo.Date = "2025-01-03T00:00:00Z";
        body[20] = "twenty-one";
        var last = Save(repo, path, Lines([.. body, "extra", "line 1"]), "Edit again", "Avery Chen");

        var read = await SameAsGitAsync(repo, last, path);
        Assert.Equal([added, edited, added, last, added, last], read.Ranges.Select(r => r.Commit.Id));
        Assert.Equal([(1, 4), (5, 3), (8, 13), (21, 1), (22, 9), (31, 2)], read.Ranges.Select(r => (r.Start, r.Count)));
        Assert.Equal(["src/old name.txt", path], read.Ranges.Select(r => r.OriginalPath).Distinct());
        Assert.All(read.Ranges, r => Assert.False(r.Boundary || r.MayBeOlder));
        // Enough to open the commit as the history does.
        var commit = read.Ranges[1].Commit;
        Assert.Equal(("Zoë Ōtsuka 日本", "Edit three lines", "2025-01-02"), (commit.Author, commit.Subject, commit.Date));
        Assert.Equal(new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.FromHours(5.5)), commit.When);
        Assert.Equal([added], commit.Parents);
        Assert.Same(read.Ranges[0].Commit, read.Ranges[2].Commit);

        // An older commit has the file as it was, under the name it had.
        Assert.Equal([added, edited, added], (await SameAsGitAsync(repo, edited, "src/old name.txt")).Ranges.Select(r => r.Commit.Id));
        Assert.Equal(LinesUnavailable.Missing, (await ReadAsync(repo, edited, path)).Unavailable);
        Assert.Equal(LinesUnavailable.Missing, (await ReadAsync(repo, moved, "src/old name.txt")).Unavailable);
    }

    [Fact]
    public async Task MatchesGitWhenACommitKnowsTheFileUnderTwoNames()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        // One commit writes two files. Each side of a merge gives one of them the same new name.
        string[] Part(string name) => [.. Enumerable.Range(1, 12).Select(n => $"{name} {n} of a part")];
        File.WriteAllText(Path.Combine(repo.Root, "a.txt"), Lines(Part("a")));
        repo.Run("add", "a.txt");
        var first = Save(repo, "b.txt", Lines(Part("b")), "Add both");
        repo.Run("switch", "-c", "side");
        repo.Run("mv", "b.txt", "c.txt");
        Commit(repo, "Rename b", "Bo");
        repo.Run("switch", "main");
        repo.Run("mv", "a.txt", "c.txt");
        Commit(repo, "Rename a", "Bo");
        repo.Run("merge", "--no-commit", "-s", "ours", "side");
        var merged = Save(repo, "c.txt", Lines([.. Part("a"), "joined", .. Part("b")]), "Merge", "Bo");
        var read = await SameAsGitAsync(repo, merged, "c.txt");
        Assert.Equal([(first, "a.txt", 1), (merged, "c.txt", 13), (first, "b.txt", 1)],
            read.Ranges.Select(r => (r.Commit.Id, r.OriginalPath, r.OriginalStart)));
        Assert.Equal(2, read.Ranges[1].Commit.Parents.Length);
    }

    [Theory]
    [InlineData("one\r\ntwo\r\n\r\nfour\r\n")]
    [InlineData("one\ntwo\n\nno final newline")]
    [InlineData("one\r\ntwo\n\r\nno final newline")]
    [InlineData("\n\n\nx")]
    [InlineData("x")]
    public async Task KeepsEveryLineWhateverEndsIt(string text)
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        repo.Run("config", "core.autocrlf", "false");
        Save(repo, "f.txt", text, "Add");
        var read = await SameAsGitAsync(repo, Save(repo, "f.txt", "first\n" + text, "Edit"), "f.txt");
        string[] lines = ["first", .. text.Replace("\r\n", "\n").Split('\n')];
        Assert.Equal(text.EndsWith('\n') ? lines[..^1] : lines, read.Lines);
    }

    [Theory]
    [InlineData("-p")]
    [InlineData("--contents")]
    [InlineData(":(glob)*.txt")]
    [InlineData("a [x]*?.txt")]
    [InlineData("tab\tand \"quote\" \\101 \u0001 ü\nbreak.txt")]
    [InlineData(" spaces ")]
    public async Task TakesThePathLiterally(string path)
    {
        if (OperatingSystem.IsWindows() && path.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || OperatingSystem.IsWindows() && path[^1] == ' ')
            Assert.Skip("Windows does not allow this name.");
        using var repo = new RepositoryFixture();
        repo.Initialize();
        Save(repo, "a x1.txt", "decoy\n", "Decoy");
        Save(repo, path, "one\n", "Add");
        var read = await SameAsGitAsync(repo, Save(repo, path, "one\ntwo\n", "Edit"), path);
        Assert.All(read.Ranges, range => Assert.Equal(path, range.OriginalPath));
        Assert.Equal(["one", "two"], read.Lines);
        Assert.Equal(LinesUnavailable.Missing, (await ReadAsync(repo, Head(repo), "*")).Unavailable);
    }

    [Fact]
    public async Task MarksTheFirstCommitAndWhereAShallowCloneEnds()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var root = Head(repo);
        var older = Save(repo, "hello world.txt", "first\nsecond\n", "Second");
        var newer = Save(repo, "hello world.txt", "first\nsecond\nthird\n", "Third", "Zoë");
        var read = await SameAsGitAsync(repo, newer, "hello world.txt");
        Assert.Equal([(root, true, false), (older, false, false), (newer, false, false)],
            read.Ranges.Select(r => (r.Commit.Id, r.Boundary, r.MayBeOlder)));

        using var shallow = new RepositoryFixture();
        shallow.Run("clone", "--quiet", "--depth=2", "--template=", new Uri(repo.Root).AbsoluteUri, ".");
        read = await SameAsGitAsync(shallow, newer, "hello world.txt");
        Assert.Equal([(older, 2, true, true), (newer, 1, false, false)],
            read.Ranges.Select(r => (r.Commit.Id, r.Count, r.Boundary, r.MayBeOlder)));
    }

    [Fact]
    public async Task SaysWhyAFileHasNoLines()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var first = Head(repo);
        File.WriteAllBytes(Path.Combine(repo.Root, "image.bin"), [1, 10, 0, 2, 10]);
        File.WriteAllText(Path.Combine(repo.Root, "empty.txt"), "");
        File.WriteAllText(Path.Combine(repo.Root, "long.txt"), new string('\n', ILineAuthorReader.MaxLines + 1));
        File.WriteAllText(Path.Combine(repo.Root, "fits.txt"), new string('\n', ILineAuthorReader.MaxLines));
        File.WriteAllText(Path.Combine(repo.Root, "large.txt"), new string('x', ILineAuthorReader.MaxBytes + 1));
        Directory.CreateDirectory(Path.Combine(repo.Root, "folder"));
        File.WriteAllText(Path.Combine(repo.Root, "folder/inside.txt"), "x\n");
        repo.Run("add", "-A");
        File.WriteAllText(Path.Combine(repo.Root, "target"), "hello world.txt");
        var target = repo.Run("hash-object", "-w", "--", "target");
        repo.Run("update-index", "--add", "--cacheinfo", $"120000,{target},link");
        repo.Run("update-index", "--add", "--cacheinfo", $"160000,{first},module");
        var commit = Commit(repo, "Many kinds", "Bo");

        async Task<LinesUnavailable?> Reason(string path)
        {
            var read = await ReadAsync(repo, commit, path);
            Assert.Equal(path == "fits.txt" ? ILineAuthorReader.MaxLines : 0, read.Lines.Count);
            return read.Unavailable;
        }
        Assert.Equal(LinesUnavailable.Binary, await Reason("image.bin"));
        Assert.Equal(LinesUnavailable.TooLarge, await Reason("long.txt"));
        Assert.Equal(LinesUnavailable.TooLarge, await Reason("large.txt"));
        Assert.Equal(LinesUnavailable.SymbolicLink, await Reason("link"));
        Assert.Equal(LinesUnavailable.Submodule, await Reason("module"));
        Assert.Equal(LinesUnavailable.Missing, await Reason("folder"));
        Assert.Equal(LinesUnavailable.Missing, await Reason("folder/"));
        Assert.Equal(LinesUnavailable.Missing, await Reason("target"));
        Assert.Null(await Reason("empty.txt"));
        Assert.Null(await Reason("fits.txt"));

        // Only a full ID names something that cannot move.
        foreach (var name in new[] { "HEAD", "--output=x", commit[..12] })
            await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync(repo, name, "empty.txt"));
        await Assert.ThrowsAsync<GitException>(() => ReadAsync(repo, new string('1', 40), "empty.txt"));
    }

    [Fact]
    public async Task UserSettingsDoNotChangeTheAnswerButAMailmapDoes()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        Save(repo, "f.txt", "one\ntwo\n", "Add");
        var last = Save(repo, "f.txt", "one\nTWO\n", "Format", "Old Name");
        var expected = Flatten(await SameAsGitAsync(repo, last, "f.txt"));
        File.WriteAllText(Path.Combine(repo.Root, "ignored"), last + "\n");
        Directory.CreateDirectory(Path.Combine(repo.Root, ".git/info"));
        File.WriteAllText(Path.Combine(repo.Root, ".git/info/attributes"), "f.txt diff=shout\n");
        repo.Run("config", "diff.shout.textconv", "echo changed >");
        foreach (var (name, value) in new[]
                 {
                     ("blame.ignoreRevsFile", "ignored"), ("blame.showRoot", "true"), ("blame.blankBoundary", "true"),
                     ("blame.showEmail", "true"), ("blame.date", "relative"), ("blame.coloring", "highlightRecent"),
                     ("color.ui", "always"), ("i18n.logOutputEncoding", "ISO-8859-1"), ("log.showSignature", "true"), ("core.quotePath", "false")
                 })
            repo.Run("config", name, value);
        Assert.Equal(expected, Flatten(await ReadAsync(repo, last, "f.txt")));
        // Git itself refuses to go on without this file.
        repo.Run("config", "blame.ignoreRevsFile", "gone");
        Assert.Equal(expected, Flatten(await ReadAsync(repo, last, "f.txt")));

        repo.Run("config", "--unset", "blame.ignoreRevsFile");
        repo.Run("config", "--unset", "diff.shout.textconv");
        File.WriteAllText(Path.Combine(repo.Root, ".mailmap"), "New Name <new@example.invalid> Old Name <someone@example.invalid>\n");
        var read = await ReadAsync(repo, last, "f.txt");
        Assert.Equal(["Avery Chen", "New Name"], read.Ranges.Select(r => r.Commit.Author));
        Assert.Equal(["Avery Chen", "New Name"], Blame(repo, last, "f.txt").Select(line => line.Author));
    }

    [Fact]
    public async Task ChangesNothingAndLeavesUncommittedLinesOut()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var head = Save(repo, "f.txt", "one\ntwo\n", "Add");
        var file = Path.Combine(repo.Root, "f.txt");
        File.WriteAllText(file, "one\nstaged\n");
        repo.Run("add", "f.txt");
        File.WriteAllText(file, "one\nstaged\nunstaged\n");
        // Stale times would tempt Git to refresh the index.
        File.SetLastWriteTimeUtc(Path.Combine(repo.Root, "hello world.txt"), new(2030, 1, 1));

        Dictionary<string, string> Snapshot() => Directory.EnumerateFiles(repo.Root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => $"{File.GetLastWriteTimeUtc(path):O} {Convert.ToHexString(File.ReadAllBytes(path))}");
        var before = Snapshot();
        Assert.Equal(["one", "two"], (await ReadAsync(repo, head, "f.txt")).Lines);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task StopsWhenCanceled()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        using var stop = new CancellationTokenSource();
        var reading = Git.LineAuthorsAsync(new(repo.Root), Head(repo), "hello world.txt", stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(4096)]
    public void ReadsThePiecesAsTheyArrive(int size)
    {
        var (a, b) = (new string('a', 40), new string('b', 64));
        var output = Encoding.UTF8.GetBytes($"{a} 1 1 2\nauthor Zoë\nboundary\nfilename \"\\303\\274 \\\"x\\\"\\t\"\n\tone\n{a} 2 2\n\t\ttwo\r\n{b} 9 3 1\nauthor \nfilename f\n\tauthor me\n");
        var parser = new BlameParser();
        foreach (var piece in output.Chunk(size)) parser.Read(piece);
        parser.Finish();
        Assert.Equal(["one", "\ttwo", "author me"], parser.Lines);
        Assert.Equal([new(a, 1, 2, "ü \"x\"\t", 1), new(b, 3, 1, "f", 9)], parser.Groups);
        Assert.Equal(("Zoë", true, "", false), (parser.Commits[a].Author, parser.Commits[a].Boundary, parser.Commits[b].Author, parser.Commits[b].Boundary));
    }

    [Theory]
    [InlineData("nonsense\n")]
    [InlineData("{0} 1 1 1\nauthor x\n\tno name\n")]
    [InlineData("{0} 1 1 2\nauthor x\nfilename f\n\tone\n")]
    [InlineData("{0} 1 2 1\nauthor x\nfilename f\n\tone\n")]
    [InlineData("{0} 1 1 1\nauthor x\nfilename \"\\\n\tone\n")]
    [InlineData("{0} 1 1 1\nauthor x\nfilename f\n\tcut")]
    public void RefusesOutputItDoesNotUnderstand(string output)
    {
        var parser = new BlameParser();
        parser.Read(Encoding.UTF8.GetBytes(output.Replace("{0}", new string('a', 40))));
        Assert.Throws<InvalidDataException>(parser.Finish);
    }
}
