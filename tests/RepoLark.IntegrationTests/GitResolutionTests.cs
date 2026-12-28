using System.Text;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Resolving a conflicted text file by lines, with Git itself.
public sealed class GitResolutionTests : IClassFixture<GitRepositoryTemplate>, IDisposable
{
    private readonly RepositoryFixture _repo = new();
    private static GitWriter Writer => new(GitReader.Discover()!);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public GitResolutionTests(GitRepositoryTemplate template) => template.Initialize(_repo.Root, Prepare);

    private void Prepare()
    {
        _repo.Initialize();
        _repo.Run("config", "user.name", "Fixture");
        _repo.Run("config", "user.email", "test@example.invalid");
        // Git for Windows turns this on for the whole system, which the app's Git reads and the fixture's does not.
        _repo.Run("config", "core.autocrlf", "false");
    }

    public void Dispose() => _repo.Dispose();

    private Repository Root => new(_repo.Root);
    private string At(string path) => Path.Combine(_repo.Root, path);
    private byte[] Bytes(string path) => File.ReadAllBytes(At(path));
    private string Read(string path) => new UTF8Encoding(false).GetString(Bytes(path));
    private void Write(string path, string text) => File.WriteAllBytes(At(path), Encoding.UTF8.GetBytes(text));
    private string Staged(string path) => Encoding.UTF8.GetString(Output("cat-file", "blob", $":{path}"));

    // Byte for byte, unlike what the fixture returns.
    private byte[] Output(params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = _repo.Root, RedirectStandardOutput = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        using var output = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        return output.ToArray();
    }

    private async Task<ResolutionDraft> Open(string path = "notes.txt") => new(await Writer.OpenConflictAsync(Root, path, Token));
    private Task<SavedConflictText> Save(ResolutionDraft draft) => Writer.SaveConflictAsync(Root, draft.File, draft.Text(), Token);
    private async Task Refused(string expected, string path = "notes.txt")
    {
        byte[] Now() => File.Exists(At(path)) && File.ResolveLinkTarget(At(path), false) == null ? Bytes(path) : [];
        var before = Now();
        Assert.Contains(expected, (await Assert.ThrowsAsync<RefusedException>(() => Open(path))).Message);
        Assert.Equal(before, Now());
    }

    private static int[] Conflicts(ResolutionDraft draft) =>
        draft.Parts.Index().Where(part => part.Item.Part.Conflict).Select(part => part.Index).ToArray();

    private void Commit(string message, string path, string? text)
    {
        if (text == null) _repo.Run("rm", "--quiet", "--", path);
        else
        {
            Write(path, text);
            _repo.Run("add", "--", path);
        }
        _repo.Run("commit", "--quiet", "-m", message);
    }

    // The user is on main, and main and dev have each changed the same file.
    private void Diverge(string? before, string? mine, string? theirs, string path = "notes.txt")
    {
        if (before != null) Commit("Before", path, before);
        _repo.Run("switch", "--quiet", "-c", "dev");
        Commit("Theirs", path, theirs);
        _repo.Run("switch", "--quiet", "main");
        Commit("Mine", path, mine);
    }

    private void Merge() => _repo.RunExpecting(1, "merge", "dev");

    private static string Numbered(string end, params (int Line, string Text)[] changes)
    {
        var lines = Enumerable.Range(1, 40).Select(i => $"line {i}").ToArray();
        foreach (var (line, text) in changes) lines[line - 1] = text;
        return string.Concat(lines.Select(line => line + end));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task MixedChoicesInSeveralRegionsAreStagedByteForByte(string end)
    {
        Diverge(Numbered(end), Numbered(end, (3, "mine 3"), (10, "mine 10"), (17, "mine 17"), (24, "mine 24"), (35, "only mine")),
            Numbered(end, (3, "theirs 3"), (10, "theirs 10"), (17, "theirs 17"), (24, "theirs 24"), (30, "only theirs")));
        Merge();
        var draft = await Open();
        Assert.False(draft.File.Edited);
        Assert.Equal(Read("notes.txt"), draft.Text());
        var at = Conflicts(draft);
        Assert.Equal(4, at.Length);
        Assert.Equal([$"line 3{end}"], draft.Parts[at[0]].Part.Base);
        draft.Choose(at[0], LineChoice.Mine);
        draft.Choose(at[1], LineChoice.Theirs);
        draft.Choose(at[2], LineChoice.TheirsFirst);
        draft.Edit(at[3], "both\nof them\n");
        await Save(draft);

        // Saving is not resolving.
        Assert.StartsWith("UU", _repo.Run("status", "--porcelain", "--untracked-files=no"));
        var expected = Numbered(end, (3, "mine 3"), (10, "theirs 10"), (17, $"theirs 17{end}mine 17"), (24, $"both{end}of them"),
            (30, "only theirs"), (35, "only mine"));
        Assert.Equal(expected, Read("notes.txt"));
        await Writer.MarkResolvedAsync(Root, "notes.txt", Token);
        Assert.Equal(expected, Staged("notes.txt"));
        Assert.True(File.Exists(At(".git/MERGE_HEAD")));

        // Taking the choice back leaves what was saved, and brings the conflict back.
        await Writer.ReopenAsync(Root, "notes.txt", Token);
        Assert.Equal(expected, Read("notes.txt"));
        Assert.StartsWith("UU", _repo.Run("status", "--porcelain", "--untracked-files=no"));
        await Writer.MarkResolvedAsync(Root, "notes.txt", Token);
        Assert.True(await Writer.FinishAsync(Root, Token));
        Assert.Equal(expected, Encoding.UTF8.GetString(Output("cat-file", "blob", "HEAD:notes.txt")));
    }

    [Theory]
    [InlineData("merge", 1)]
    [InlineData("merge", 2)]
    [InlineData("diff3", 3)]
    [InlineData("zdiff3", 4)]
    public async Task OneSideEverywhereIsWhatGitGivesForItWhateverTheFiles(string style, int seed)
    {
        _repo.Run("config", "merge.conflictStyle", style);
        var random = new Random(seed);
        string[] words = ["a\n", "b\n", "}\n", "\n", "c\r\n", "d\n", "e\n", "é\n", "f\n", "\t}\n"];
        string[] Change(string[] lines) => lines.SelectMany(line => random.Next(12) switch
        {
            0 => [],
            1 => [words[random.Next(words.Length)]],
            2 => [line, words[random.Next(words.Length)]],
            _ => new[] { line }
        }).ToArray();
        string Text(string[] lines) => string.Concat(lines) + (random.Next(3) == 0 ? "no ending" : "");
        var before = Enumerable.Range(0, 60).Select(_ => words[random.Next(words.Length)]).ToArray();
        const int files = 25;
        var sides = Enumerable.Range(0, files).Select(_ => (Base: Text(before), Mine: Text(Change(before)), Theirs: Text(Change(before)))).ToArray();
        void All(string message, Func<(string Base, string Mine, string Theirs), string> side)
        {
            for (var i = 0; i < files; i++) Write($"f{i}.txt", side(sides[i]));
            _repo.Run("add", "--all");
            _repo.Run("commit", "--quiet", "-m", message);
        }
        All("Before", side => side.Base);
        _repo.Run("switch", "--quiet", "-c", "dev");
        All("Theirs", side => side.Theirs);
        _repo.Run("switch", "--quiet", "main");
        All("Mine", side => side.Mine);
        Merge();

        var taken = new List<(string Path, LineChoice Choice, string Text)>();
        foreach (var path in _repo.Run("diff", "--name-only", "--diff-filter=U").Split('\n'))
        {
            var (_, mine, theirs) = sides[int.Parse(path[1..^4])];
            var draft = await Open(path);
            Assert.False(draft.File.Edited);
            Assert.Equal(Read(path), draft.Text());
            // Every line of both files is shown once, in order.
            Assert.Equal(mine, string.Concat(draft.Parts.SelectMany(part => part.Part.Ours)));
            Assert.Equal(theirs, string.Concat(draft.Parts.SelectMany(part => part.Part.Theirs)));
            foreach (var choice in new[] { LineChoice.Mine, LineChoice.Theirs })
            {
                foreach (var index in Conflicts(draft)) draft.Choose(index, choice);
                taken.Add((path, choice, draft.Text()));
            }
        }
        Assert.True(taken.Count > files);
        // Git's own merge with that side taken wherever there is a conflict.
        foreach (var (choice, option) in new[] { (LineChoice.Mine, "ours"), (LineChoice.Theirs, "theirs") })
        {
            _repo.Run("merge", "--abort");
            _repo.Run("merge", "--no-commit", "-X", option, "dev");
            foreach (var (path, _, text) in taken.Where(file => file.Choice == choice)) Assert.Equal(Read(path), text);
        }
    }

    [Fact]
    public async Task InARebaseMineIsTheCommitBeingReplayed()
    {
        Diverge("a\nb\nc\n", "a\nmine\nc\n", "a\ntheirs\nc\n");
        _repo.RunExpecting(1, "rebase", "dev");
        var draft = await Open();
        var part = draft.Parts[Conflicts(draft)[0]].Part;
        Assert.Equal(["mine\n"], draft.File.Mine(part));
        Assert.Equal(["theirs\n"], draft.File.Other(part));
        draft.Choose(Conflicts(draft)[0], LineChoice.Mine);
        await Save(draft);
        Assert.Equal("a\nmine\nc\n", Read("notes.txt"));
    }

    [Fact]
    public async Task TwoNewFilesAreMergedWithNothingBefore()
    {
        Diverge(null, "same\nmine\n", "same\ntheirs\n");
        Merge();
        var draft = await Open();
        var at = Conflicts(draft).Single();
        Assert.Empty(draft.Parts[at].Part.Base);
        draft.Choose(at, LineChoice.MineFirst);
        await Save(draft);
        Assert.Equal("same\nmine\ntheirs\n", Read("notes.txt"));
    }

    [Theory]
    [InlineData("a\nmine", "a\ntheirs\n", LineChoice.Mine, "a\nmine")]
    [InlineData("a\nmine", "a\ntheirs\n", LineChoice.Theirs, "a\ntheirs\n")]
    [InlineData("a\nmine\n", "a\ntheirs", LineChoice.MineFirst, "a\nmine\ntheirs")]
    [InlineData("\uFEFFa\nmine\n", "\uFEFFa\ntheirs\n", LineChoice.Theirs, "\uFEFFa\ntheirs\n")]
    [InlineData("\uFEFFmine\r\nx\n", "\uFEFFtheirs\nx\n", LineChoice.Mine, "\uFEFFmine\r\nx\n")]
    public async Task TheLastLineTheByteOrderMarkAndMixedEndingsStayAsChosen(string mine, string theirs, LineChoice choice, string expected)
    {
        Diverge(mine.Replace("mine", "before"), mine, theirs);
        Merge();
        var draft = await Open();
        draft.Choose(Conflicts(draft).Single(), choice);
        await Save(draft);
        Assert.Equal(Encoding.UTF8.GetBytes(expected), Bytes("notes.txt"));
    }

    [Fact]
    public async Task AFileGitWritesWithCrlfIsSavedWithItAndStagedWithout()
    {
        File.WriteAllText(At(".gitattributes"), "*.txt text eol=crlf\n");
        _repo.Run("add", "--all");
        Diverge("a\nb\nc\n", "a\nmine\nc\n", "a\ntheirs\nc\n");
        Merge();
        var draft = await Open();
        Assert.True(draft.File.WritesCrlf);
        Assert.False(draft.File.Edited);
        draft.Edit(Conflicts(draft).Single(), "mine\nand theirs\n");
        await Save(draft);
        Assert.Equal("a\r\nmine\r\nand theirs\r\nc\r\n", Read("notes.txt"));
        await Writer.MarkResolvedAsync(Root, "notes.txt", Token);
        Assert.Equal("a\nmine\nand theirs\nc\n", Staged("notes.txt"));
    }

    [Fact]
    public async Task ASaveIsRefusedOnceTheFileOrItsSidesHaveChangedAndNothingIsLeftBehind()
    {
        Diverge("a\nb\nc\n", "a\nmine\nc\n", "a\ntheirs\nc\n");
        Merge();
        var git = Read("notes.txt");
        var draft = await Open();
        // Opening, choosing and leaving it at that touches nothing.
        draft.Choose(Conflicts(draft).Single(), LineChoice.Mine);
        Assert.Equal(git, Read("notes.txt"));

        Write("notes.txt", git + "edited elsewhere\n");
        Assert.Contains("changed on disk", (await Assert.ThrowsAsync<RefusedException>(() => Save(draft))).Message);
        Assert.Equal(git + "edited elsewhere\n", Read("notes.txt"));

        Write("notes.txt", git);
        var id = _repo.Run("rev-parse", "HEAD:hello world.txt");
        var stages = _repo.Run("ls-files", "-u").Split('\n').Select(line => line.Split('\t')[0].Split(' ')).ToArray();
        _repo.Run("update-index", "--force-remove", "notes.txt");
        var info = Path.Combine(_repo.Root, ".git", "stages");
        File.WriteAllText(info, string.Concat(stages.Select(s => $"{s[0]} {(s[2] == "3" ? id : s[1])} {s[2]}\tnotes.txt\n")));
        using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git")
               { WorkingDirectory = _repo.Root, ArgumentList = { "update-index", "--index-info" }, RedirectStandardInput = true })!)
        {
            process.StandardInput.Write(File.ReadAllText(info));
            process.StandardInput.Close();
            await process.WaitForExitAsync(Token);
        }
        Assert.Contains("not the one you opened", (await Assert.ThrowsAsync<RefusedException>(() => Save(draft))).Message);
        Assert.Equal(git, Read("notes.txt"));

        _repo.Run("merge", "--abort");
        await Assert.ThrowsAsync<RefusedException>(() => Save(draft));
        Assert.Equal("a\nmine\nc\n", Read("notes.txt"));
        Assert.Equal(["hello world.txt", "notes.txt"], Directory.GetFiles(_repo.Root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task ASaveCanBeUndoneUntilTheFileChangesOrIsResolved()
    {
        Diverge("a\nb\nc\n", "a\nmine\nc\n", "a\ntheirs\nc\n");
        Merge();
        var before = Bytes("notes.txt");
        var draft = await Open();
        draft.Choose(Conflicts(draft).Single(), LineChoice.Theirs);
        var saved = await Save(draft);
        await Writer.UndoSaveConflictAsync(Root, saved, Token);
        Assert.Equal(before, Bytes("notes.txt"));

        saved = await Save(await Chosen());
        Write("notes.txt", "mine now\n");
        await Assert.ThrowsAsync<UndoRefusedException>(() => Writer.UndoSaveConflictAsync(Root, saved, Token));
        Assert.Equal("mine now\n", Read("notes.txt"));
        Write("notes.txt", "a\ntheirs\nc\n");
        await Writer.MarkResolvedAsync(Root, "notes.txt", Token);
        await Assert.ThrowsAsync<UndoRefusedException>(() => Writer.UndoSaveConflictAsync(Root, saved, Token));
        Assert.Equal("a\ntheirs\nc\n", Read("notes.txt"));

        async Task<ResolutionDraft> Chosen()
        {
            var again = await Open();
            again.Choose(Conflicts(again).Single(), LineChoice.Theirs);
            return again;
        }
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("diff3")]
    public async Task AFileSavedHalfwayOrFixedInPartIsGoneOnWith(string style)
    {
        _repo.Run("config", "merge.conflictStyle", style);
        Diverge(Numbered("\n"), Numbered("\n", (3, "mine 3"), (20, "mine 20")), Numbered("\n", (3, "theirs 3"), (20, "theirs 20")));
        Merge();
        var draft = await Open();
        draft.Choose(Conflicts(draft)[0], LineChoice.Theirs);
        await Save(draft);
        await Assert.ThrowsAsync<RefusedException>(() => Writer.MarkResolvedAsync(Root, "notes.txt", Token));
        // An edit of the merged lines stays too.
        Write("notes.txt", Read("notes.txt").Replace("line 30\n", "line 30, edited\n"));

        draft = await Open();
        Assert.Equal((true, 1), (draft.File.Edited, draft.Left));
        Assert.Equal(Read("notes.txt"), draft.Text());
        Assert.Equal(["line 20\n"], draft.Parts[Conflicts(draft)[0]].Part.Base);
        draft.Choose(Conflicts(draft)[0], LineChoice.Mine);
        await Save(draft);
        Assert.Equal(Numbered("\n", (3, "theirs 3"), (20, "mine 20"), (30, "line 30, edited")), Read("notes.txt"));
        await Refused("No conflict markers are left");
    }

    [Fact]
    public async Task AConflictBroughtBackByUndoChoiceIsOpenedAsGitWroteIt()
    {
        Diverge("a\nb\nc\n", "a\nmine\nc\n", "a\ntheirs\nc\n");
        Merge();
        await Writer.ResolveAsync(Root, "notes.txt", ConflictSide.Mine, false, Token);
        await Refused("already resolved");
        await Writer.ReopenAsync(Root, "notes.txt", Token);
        var objects = _repo.Run("count-objects");
        var draft = await Open();
        Assert.Equal((false, 1, Read("notes.txt")), (draft.File.Edited, draft.Left, draft.Text()));
        // Reading the merge again leaves nothing in the repository.
        Assert.Equal(objects, _repo.Run("count-objects"));
    }

    [Fact]
    public async Task AFileWhoseMarkersWereEditedIsLeftForTheEditor()
    {
        Diverge("a\nb\nc\n", "a\nmine\nc\n", "a\ntheirs\nc\n");
        Merge();
        var git = Read("notes.txt");
        Write("notes.txt", git.Replace("mine", "mine, edited"));
        await Refused("do not match the two sides");
        Write("notes.txt", git.Replace("=======\n", ""));
        await Refused("do not match the two sides");
        Write("notes.txt", "a\nby hand\nc\n");
        await Refused("No conflict markers are left");
        await Writer.MarkResolvedAsync(Root, "notes.txt", Token);
        Assert.Equal("a\nby hand\nc\n", Staged("notes.txt"));
    }

    [Fact]
    public async Task TextThatLooksLikeMarkersIsNotTakenForAConflict()
    {
        const string text = "<<<<<<< not one\nb\n=======\nc\n>>>>>>> not one\nd\n";
        Diverge(text, text.Replace("d\n", "mine\n"), text.Replace("d\n", "theirs\n"));
        Merge();
        var draft = await Open();
        Assert.False(draft.File.Edited);
        draft.Choose(Conflicts(draft).Single(), LineChoice.Theirs);
        await Save(draft);
        Assert.Equal(text.Replace("d\n", "theirs\n"), Read("notes.txt"));
    }

    [Fact]
    public async Task FilesWithoutLinesToChooseFromAreRefusedWithAReason()
    {
        Diverge("a\n", "a\nmine\n", null);
        Merge();
        await Refused("Only one side still has notes.txt");
        await Refused("has no conflict now", "hello world.txt");
        _repo.Run("merge", "--abort");
    }

    [Theory]
    [InlineData("*.txt filter=lfs", "Git filter")]
    [InlineData("*.txt ident", "$Id$")]
    [InlineData("*.txt working-tree-encoding=UTF-16", "encoding")]
    [InlineData("*.txt -merge", "do not merge")]
    public async Task FilesGitRewritesAreRefused(string attributes, string reason)
    {
        Diverge("a\nb\nc\n", "a\nmine\nc\n", "a\ntheirs\nc\n");
        Merge();
        File.WriteAllText(At(".gitattributes"), attributes + "\n");
        await Refused(reason);
    }

    [Fact]
    public async Task BinaryAndOtherEncodingsAreRefused()
    {
        foreach (var (name, middle) in new[] { ("bin.txt", new byte[] { 0 }), ("latin.txt", [0xE9]) })
        {
            File.WriteAllBytes(At(name), [97, 10, 98, 10]);
            _repo.Run("add", "--all");
            _repo.Run("commit", "--quiet", "-m", "Before " + name);
            _repo.Run("switch", "--quiet", "-c", "dev-" + name);
            File.WriteAllBytes(At(name), [97, 10, .. middle, 116, 10]);
            _repo.Run("commit", "--quiet", "-am", "Theirs");
            _repo.Run("switch", "--quiet", "main");
            File.WriteAllBytes(At(name), [97, 10, .. middle, 109, 10]);
            _repo.Run("commit", "--quiet", "-am", "Mine");
            _repo.RunExpecting(1, "merge", "dev-" + name);
            await Refused(name == "bin.txt" ? "not a text file" : "not valid UTF-8", name);
            _repo.Run("merge", "--abort");
        }
    }

    [Fact]
    public async Task AFileTooLargeOrMissingIsRefusedAndTheModeIsKept()
    {
        Diverge("a\nb\nc\n", "a\nmine\nc\n", "a\ntheirs\nc\n");
        Merge();
        var git = Bytes("notes.txt");
        using (var file = File.OpenWrite(At("notes.txt"))) file.SetLength(5 * 1024 * 1024 + 1);
        await Refused("too large");
        File.Delete(At("notes.txt"));
        await Refused("not on disk");
        File.WriteAllBytes(At("notes.txt"), git);
        if (OperatingSystem.IsWindows()) return;

        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead;
        File.SetUnixFileMode(At("notes.txt"), mode);
        var draft = await Open();
        draft.Choose(Conflicts(draft).Single(), LineChoice.Mine);
        await Save(draft);
        Assert.Equal(mode, File.GetUnixFileMode(At("notes.txt")));
    }

    [Fact]
    public async Task ALinkIsNeverWrittenThrough()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs links without extra rights.");
        Diverge("a\nb\nc\n", "a\nmine\nc\n", "a\ntheirs\nc\n");
        Merge();
        var draft = await Open();
        draft.Choose(Conflicts(draft).Single(), LineChoice.Mine);
        using var outside = new RepositoryFixture();
        var target = Path.Combine(outside.Root, "target.txt");
        File.WriteAllBytes(target, draft.File.Disk);
        File.Delete(At("notes.txt"));
        File.CreateSymbolicLink(At("notes.txt"), target);
        await Assert.ThrowsAsync<RefusedException>(() => Save(draft));
        await Assert.ThrowsAsync<RefusedException>(() => Open());
        Assert.Equal(draft.File.Disk, File.ReadAllBytes(target));
        Assert.Equal([target], Directory.GetFiles(outside.Root));
    }

    [Theory]
    [InlineData("120000", "is a link")]
    [InlineData("160000", "is a submodule")]
    public async Task ASubmoduleOrALinkIsRefused(string mode, string reason)
    {
        // Three commits, and as many texts for a link to hold.
        var ids = Enumerable.Range(0, 3).Select(i =>
        {
            Commit($"Commit {i}", "text", $"target {i}");
            return _repo.Run("rev-parse", mode == "160000" ? "HEAD" : "HEAD:text");
        }).ToArray();
        void Entry(string id)
        {
            _repo.Run("update-index", "--add", "--cacheinfo", $"{mode},{id},thing");
            _repo.Run("commit", "--quiet", "-m", "Thing");
            _repo.Run("reset", "--quiet", "--hard");
        }
        Entry(ids[0]);
        _repo.Run("switch", "--quiet", "-c", "dev");
        Entry(ids[1]);
        _repo.Run("switch", "--quiet", "main");
        Entry(ids[2]);
        Merge();
        await Refused(reason, "thing");
    }
}
