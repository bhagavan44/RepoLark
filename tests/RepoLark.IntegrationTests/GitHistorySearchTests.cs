using System.Text;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

public class GitHistorySearchTests
{
    private static GitReader Git => new(GitReader.Discover()!);

    private static string[] Lines(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static string Head(RepositoryFixture repo) => repo.Run("rev-parse", "HEAD");

    private static string Commit(RepositoryFixture repo, string message, params string[] options)
    {
        repo.Run(["commit", "-m", message, .. options]);
        return Head(repo);
    }

    private static void Write(RepositoryFixture repo, string path, string text)
    {
        var full = Path.Combine(repo.Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static string[] Ids(HistorySearchPage page) => page.Matches.Select(m => m.Commit.Id).ToArray();

    // Every page of a search, and how many there were.
    private static async Task<(List<HistoryMatch> Matches, int Pages)> AllAsync(RepositoryFixture repo, HistoryQuery query)
    {
        var found = new List<HistoryMatch>();
        var pages = 0;
        for (int? start = 0; start != null; pages++)
        {
            var page = await Git.SearchAsync(new(repo.Root), query, start.Value, TestContext.Current.CancellationToken);
            Assert.Null(page.MovedTo);
            Assert.InRange(page.Matches.Count, 0, HistoryPage.Size);
            found.AddRange(page.Matches);
            start = page.Next;
        }
        return (found, pages);
    }

    // Two files change in turn, in a history with a merge in it. The second is renamed twice.
    private static void ImportLong(RepositoryFixture repo, int count)
    {
        repo.Run("init", "--initial-branch=main", "--object-format=sha1", "--template=");
        var data = new StringBuilder();
        for (var i = 1; i <= count; i++)
        {
            var name = i % 7 == 0 ? "Zoë Ōtsuka" : "Avery Chen";
            var message = Encoding.UTF8.GetByteCount($"row {i}");
            data.Append($"commit refs/heads/main\nmark :{i}\nauthor {name} <a{i % 7}@example.invalid> {1700000000 + i * 60} +0000\n");
            data.Append($"committer Fixture <test@example.invalid> {1700000000 + i * 60} +0000\ndata {message}\nrow {i}\n");
            if (i > 1) data.Append($"from :{i - 1}\n");
            var body = string.Concat(Enumerable.Range(1, 40).Select(n => $"line {n}\n")) + $"edit {i}\n";
            var path = i % 2 == 0 ? "other.txt" : i < 151 ? "first.txt" : i < 401 ? "second.txt" : "third.txt";
            if (i == 151) data.Append("D first.txt\n");
            if (i == 401) data.Append("D second.txt\n");
            data.Append($"M 100644 inline {path}\ndata {body.Length}\n{body}\n");
        }
        repo.Import(data.ToString());
    }

    [Fact]
    public async Task FindsMatchesOnLaterPagesInGitsOrder()
    {
        using var repo = new RepositoryFixture();
        ImportLong(repo, 620);
        var head = Head(repo);
        var query = new HistoryQuery([head]);

        // The only match is far past the 200 rows that are loaded at first.
        var old = Assert.Single((await AllAsync(repo, query with { Text = "ROW 17" })).Matches,
            m => m.Commit.Subject == "row 17");
        Assert.Equal(repo.Run("rev-parse", "HEAD~603"), old.Commit.Id);

        var (all, pages) = await AllAsync(repo, query with { Text = "row" });
        Assert.Equal(4, pages);
        Assert.Equal(Lines(repo.Run("log", "--format=%H")), all.Select(m => m.Commit.Id));

        var (path, pathPages) = await AllAsync(repo, query with { Path = "other.txt" });
        Assert.Equal(2, pathPages);
        Assert.Equal(Lines(repo.Run("log", "--format=%H", "--", "other.txt")), path.Select(m => m.Commit.Id));

        var (author, _) = await AllAsync(repo, query with { Author = "zoë", Path = "other.txt" });
        Assert.Equal(44, author.Count);
        Assert.All(author, m => Assert.Equal("Zoë Ōtsuka", m.Commit.Author));
    }

    [Fact]
    public async Task FollowsAFileThroughRenamesAcrossPages()
    {
        using var repo = new RepositoryFixture();
        ImportLong(repo, 900);
        var (found, pages) = await AllAsync(repo, new([Head(repo)]) { Path = "third.txt", Follow = true });
        Assert.Equal(3, pages);
        Assert.Equal(450, found.Count);
        Assert.Equal(Lines(repo.Run("log", "--follow", "--format=%H", "--", "third.txt")), found.Select(m => m.Commit.Id));
        Assert.Equal(["third.txt", "second.txt", "first.txt"], found.Select(m => m.File!.Path).Distinct());
        Assert.Equal(["second.txt → third.txt", "first.txt → second.txt"],
            found.Where(m => m.File!.OriginalPath != null).Select(m => m.File!.DisplayPath));
        Assert.Equal("Added", found[^1].File!.Action);
    }

    [Fact]
    public async Task FollowsARenamedAndDeletedFileOnBothSidesOfAMerge()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        string[] body = [.. Enumerable.Range(1, 30).Select(n => $"line {n}")];
        void Save(string path, params (int Line, string Text)[] edits)
        {
            foreach (var (line, text) in edits) body[line] = text;
            Write(repo, path, string.Join('\n', body) + "\n");
        }

        // A second apart, so that the order does not depend on ties.
        var second = 0;
        string Next(string message, params string[] options)
        {
            repo.Date = $"2025-02-01T00:00:{++second:00}Z";
            return Commit(repo, message, options);
        }

        // Windows does not allow the colon or the star in a name.
        var (old, renamed) = OperatingSystem.IsWindows() ? ("docs/日本 (glob).txt", "docs/[x].txt")
            : ("docs/日本 :(glob)*.txt", "docs/[x]*.txt");
        Save(old);
        repo.Run("add", "-A");
        var added = Next("Add");
        repo.Run("mv", old, renamed);
        var moved = Next("Rename");
        // Would match either name as a pattern.
        Write(repo, "docs/x.txt", "decoy\n");
        repo.Run("add", "-A");
        var decoy = Next("Decoy");

        repo.Run("switch", "-c", "topic");
        Save(renamed, (0, "topic"));
        var topic = Next("Topic edit", "-a");
        repo.Run("switch", "main");
        body[0] = "line 1";
        Save(renamed, (0, "main"));
        var main = Next("Main edit", "-a");
        repo.RunExpecting(1, "merge", "--no-edit", "topic");
        Save(renamed, (0, "both"));
        var resolved = Next("Resolve by hand", "-a");

        repo.Run("switch", "-c", "side");
        Save(renamed, (20, "side"));
        var side = Next("Side edit", "-a");
        repo.Run("switch", "main");
        Write(repo, "docs/x.txt", "decoy again\n");
        Next("Unrelated", "-a");
        repo.Date = $"2025-02-01T00:00:{++second:00}Z";
        repo.Run("merge", "--no-edit", "side");
        var clean = Head(repo);
        repo.Run("rm", "--", ":(literal)" + renamed);
        var deleted = Next("Delete");

        var (found, _) = await AllAsync(repo, new([Head(repo)]) { Path = renamed, Follow = true });
        // The merge resolved by hand differs from both parents. The clean one takes the file from one of them.
        Assert.Equal([deleted, side, resolved, main, topic, moved, added], found.Select(m => m.Commit.Id));
        Assert.DoesNotContain(found, m => m.Commit.Id == clean || m.Commit.Id == decoy);
        Assert.Equal(["Deleted", "Modified", "Modified", "Modified", "Modified", "Renamed", "Added"],
            found.Select(m => m.File!.Action));
        Assert.Equal([.. Enumerable.Repeat(renamed, 6), old], found.Select(m => m.File!.Path));
        Assert.Equal(old, found[5].File!.OriginalPath);
        // Without -c, Git leaves out every merge.
        Assert.Equal(Lines(repo.Run("--literal-pathspecs", "log", "--follow", "--format=%H", "--", renamed)),
            found.Select(m => m.Commit.Id).Where(id => id != resolved));

        // Without following, the same rule for merges, and only this name.
        var (path, _) = await AllAsync(repo, new([Head(repo)]) { Path = renamed });
        Assert.Equal([deleted, side, resolved, main, topic, moved], path.Select(m => m.Commit.Id));
        Assert.All(path, m => Assert.Null(m.File));
        // The old name ends where it was renamed, which looks like a deletion.
        var (before, _) = await AllAsync(repo, new([Head(repo)]) { Path = old, Follow = true });
        Assert.Equal([moved, added], before.Select(m => m.Commit.Id));
        Assert.Equal("Deleted", before[0].File!.Action);
    }

    [Fact]
    public async Task ReadsOnPastMergesThatLeaveTheFileAlone()
    {
        using var repo = new RepositoryFixture();
        repo.Run("init", "--initial-branch=main", "--object-format=sha1", "--template=");
        var data = new StringBuilder();
        string Start(int mark, int time) => $"commit refs/heads/main\nmark :{mark}\n"
            + $"committer Fixture <test@example.invalid> {1700000000 + time * 60} +0000\ndata 1\nx\n";
        data.Append(Start(1, 0) + "M 100644 inline file.txt\ndata 1\na\n\n");
        // Each round is one commit beside the line and a clean merge of it.
        for (var i = 1; i <= 450; i++)
        {
            data.Append(Start(2 * i, 2 * i) + $"from :{2 * i - 1}\nM 100644 inline other.txt\ndata 3\n{i:000}\n\n");
            data.Append(Start(2 * i + 1, 2 * i + 1) + $"from :{2 * i - 1}\nmerge :{2 * i}\nM 100644 inline other.txt\ndata 3\n{i:000}\n\n");
        }
        repo.Import(data.ToString());
        var token = TestContext.Current.CancellationToken;
        var page = await Git.SearchAsync(new(repo.Root), new([Head(repo)]) { Path = "file.txt", Follow = true }, 0, token);
        Assert.Equal([repo.Run("rev-list", "--max-parents=0", "HEAD")], Ids(page));
        Assert.Null(page.Next);

        // The merges only bring other.txt in, so they are not listed, and pages stay full.
        foreach (var follow in new[] { false, true })
        {
            var query = new HistoryQuery([Head(repo)]) { Path = "other.txt", Follow = follow };
            Assert.Equal(200, (await Git.SearchAsync(new(repo.Root), query, 0, token)).Matches.Count);
            var (found, _) = await AllAsync(repo, query);
            Assert.Equal(Lines(repo.Run("log", "--no-merges", "--format=%H", "--full-history", "--", "other.txt")),
                found.Select(m => m.Commit.Id));
        }
    }

    [Fact]
    public async Task KeepsASideWhoseChangeDidNotSurviveTheMerge()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        repo.Run("switch", "-c", "lost");
        Write(repo, "hello world.txt", "lost\n");
        var lost = Commit(repo, "Lost edit", "-a");
        repo.Run("switch", "main");
        repo.Run("commit", "--allow-empty", "-m", "Meanwhile");
        repo.Run("merge", "-s", "ours", "--no-edit", "lost");
        var (found, _) = await AllAsync(repo, new([Head(repo)]) { Path = "hello world.txt" });
        Assert.Contains(found, m => m.Commit.Id == lost);
    }

    [Fact]
    public async Task TakesTextAuthorAndPathLiterally()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var ids = new Dictionary<string, string>();
        string[] messages = ["Grüße, 東京 🎉", "a.c [x] (y|z)* \\d+ $", "--all --exec=x", "plain abc", "-- end"];
        foreach (var message in messages) ids[message] = Commit(repo, message, "--allow-empty");
        string[] paths = ["[x]", "x", "-p", "sub/été.txt",
            .. OperatingSystem.IsWindows() ? Array.Empty<string>() : [":(glob)*", ":!x", "back\\slash"]];
        foreach (var path in paths)
        {
            Write(repo, path, path);
            repo.Run("add", "--", ":(literal)" + path);
            ids[path] = Commit(repo, "Path");
        }
        var query = new HistoryQuery([Head(repo)]);
        async Task<string[]> Find(HistoryQuery asked) => [.. (await AllAsync(repo, asked)).Matches.Select(m => m.Commit.Id)];

        foreach (var message in messages) Assert.Equal([ids[message]], await Find(query with { Text = message }));
        Assert.Equal([ids[messages[0]]], await Find(query with { Text = "東京" }));
        Assert.Equal([ids[messages[1]]], await Find(query with { Text = "A.C" }));
        Assert.Equal([ids[messages[1]]], await Find(query with { Text = "[x]" }));
        Assert.Empty(await Find(query with { Text = ".*" }));
        Assert.Empty(await Find(query with { Author = "Fix.*" }));
        Assert.Empty(await Find(query with { Author = "--all" }));
        foreach (var path in paths)
        {
            Assert.Equal([ids[path]], await Find(query with { Path = path }));
            Assert.Equal([ids[path]], await Find(query with { Path = path, Follow = true }));
        }
        Assert.Equal([ids["sub/été.txt"]], await Find(query with { Path = "sub" }));
        Assert.Empty(await Find(query with { Path = "*" }));

        var token = TestContext.Current.CancellationToken;
        Task Refused(HistoryQuery asked) =>
            Assert.ThrowsAnyAsync<Exception>(() => Git.SearchAsync(new(repo.Root), asked, 0, token));
        await Refused(new(["--all"]));
        await Refused(query with { Text = "one\ntwo" });
        await Refused(query with { Path = "../outside" });
        await Refused(query with { Path = "x", Text = "x", Follow = true });
    }

    [Fact]
    public async Task FiltersByCommitDateAndFindsIds()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var ids = new List<string>();
        for (var day = 1; day <= 5; day++)
        {
            repo.Date = $"2025-03-0{day}T12:00:00Z";
            ids.Add(Commit(repo, $"Day {day}", "--allow-empty"));
        }
        repo.Run("switch", "--detach", "HEAD~1");
        var elsewhere = Commit(repo, "Elsewhere", "--allow-empty");
        repo.Run("switch", "main");
        var query = new HistoryQuery([Head(repo)]);
        var ranged = query with { From = DateTimeOffset.Parse("2025-03-02T12:00:00Z"), To = DateTimeOffset.Parse("2025-03-04T12:00:00Z") };
        Assert.Equal([ids[3], ids[2], ids[1]], (await AllAsync(repo, ranged)).Matches.Select(m => m.Commit.Id));

        Assert.Equal([ids[1]], (await AllAsync(repo, query with { Text = ids[1][..10].ToUpperInvariant() })).Matches.Select(m => m.Commit.Id));
        Assert.Empty((await AllAsync(repo, query with { Text = elsewhere })).Matches);
        Assert.Empty((await AllAsync(repo, ranged with { Text = ids[0] })).Matches);
        // A tree has an ID too, but is not a commit.
        Assert.Empty((await AllAsync(repo, query with { Text = repo.Run("rev-parse", "HEAD^{tree}") })).Matches);
    }

    [Fact]
    public async Task ReadsTheSameWhateverTheUsersLogSettings()
    {
        using var repo = new RepositoryFixture();
        repo.Initialize();
        var root = Head(repo);
        Write(repo, "hello world.txt", "second\n");
        var edited = Commit(repo, "Edit", "-a");
        foreach (var (name, value) in new[] { ("log.showRoot", "false"), ("log.follow", "true"), ("grep.patternType", "perl"),
                     ("diff.renames", "false"), ("log.diffMerges", "separate"), ("format.pretty", "oneline"), ("color.ui", "always") })
            repo.Run("config", name, value);
        var query = new HistoryQuery([edited]) { Path = "hello world.txt" };
        Assert.Equal([edited, root], (await AllAsync(repo, query)).Matches.Select(m => m.Commit.Id));
        Assert.Equal([edited, root], (await AllAsync(repo, query with { Follow = true })).Matches.Select(m => m.Commit.Id));
        Assert.Empty((await AllAsync(repo, query with { Text = "E.it" })).Matches);
    }

    [Fact]
    public async Task SaysWhereAShallowCloneEnds()
    {
        using var origin = new RepositoryFixture();
        origin.Initialize();
        var token = TestContext.Current.CancellationToken;
        for (var i = 0; i < 5; i++)
        {
            Write(origin, "hello world.txt", $"edit {i}\n");
            Commit(origin, $"Edit {i}", "-a");
        }
        using var clone = new RepositoryFixture();
        clone.Run("clone", "--quiet", "--depth=3", "--template=", new Uri(origin.Root).AbsoluteUri, ".");
        var expected = Lines(origin.Run("log", "-3", "--format=%H"));
        foreach (var follow in new[] { false, true })
        {
            var query = new HistoryQuery([Head(clone)]) { Path = "hello world.txt", Follow = follow };
            var page = await Git.SearchAsync(new(clone.Root), query, 0, token);
            Assert.True(page.Shallow);
            Assert.Equal(expected, Ids(page));
            Assert.Equal([false, false, true], page.Matches.Select(m => m.AtBoundary));
        }
        // Nothing was fetched to answer.
        Assert.Equal("3", clone.Run("rev-list", "--count", "--all"));
        var complete = await Git.SearchAsync(new(origin.Root), new([Head(origin)]) { Text = "Edit" }, 0, token);
        Assert.False(complete.Shallow);
        Assert.DoesNotContain(complete.Matches, m => m.AtBoundary);
    }

    [Fact]
    public async Task DoesNotReadFromTipsThatMovedAndChecksTheFolderFirst()
    {
        using var repo = new RepositoryFixture();
        ImportLong(repo, 210);
        var token = TestContext.Current.CancellationToken;
        var query = new HistoryQuery([Head(repo)]) { Text = "row" };
        var first = await Git.SearchAsync(new(repo.Root), query, 0, token);
        Assert.Equal(200, first.Next);
        repo.Run("commit", "--allow-empty", "-m", "row on top");
        var second = await Git.SearchAsync(new(repo.Root), query, 200, token);
        Assert.Equal(Head(repo), second.MovedTo);
        Assert.Empty(second.Matches);
        Assert.Null(second.Next);

        var refused = new Core.Repository(repo.Root) { Verify = () => throw new RepositoryRefusedException("Not trusted.") };
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => Git.SearchAsync(refused, query, 0, token));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Git.SearchAsync(new(repo.Root), query, 0, canceled.Token));
    }
}
