namespace RepoLark.Core.Tests;

public class ConflictTextTests
{
    private static ConflictText File(IReadOnlyList<MergePart> parts, GitOperation operation = GitOperation.Merge, string end = "\n",
        bool withBase = false) => new("notes.txt", operation, parts, new(7, withBase, "HEAD", "1234567", "dev")) { Stages = "", Disk = [], NewLine = end };

    private static ResolutionDraft Draft(string marked, GitOperation operation = GitOperation.Merge, string end = "\n", bool withBase = false) =>
        new(File(MergeText.Parse(marked, 7)!, operation, end, withBase));

    private const string Two = "a\n<<<<<<< HEAD\nmine\n=======\ntheirs\n>>>>>>> dev\nb\n<<<<<<< HEAD\nm1\nm2\n=======\n>>>>>>> dev\nc\n";

    [Fact]
    public void WithoutAChoiceTheTextIsWhatGitWrote()
    {
        Assert.Equal(Two, Draft(Two).Text());
        Assert.Equal((2, 2, false), (Draft(Two).Conflicts, Draft(Two).Left, Draft(Two).Changed));
        var based = Two.Replace("=======\ntheirs", "||||||| 1234567\nold\n=======\ntheirs").Replace("m2\n", "m2\n||||||| 1234567\n");
        Assert.Equal(based, Draft(based, withBase: true).Text());
        var crlf = Two.Replace("\n", "\r\n");
        Assert.Equal(crlf, Draft(crlf, end: "\r\n").Text());
    }

    [Theory]
    [InlineData(LineChoice.Mine, "a\nmine\nb\nm1\nm2\nc\n")]
    [InlineData(LineChoice.Theirs, "a\ntheirs\nb\nc\n")]
    [InlineData(LineChoice.MineFirst, "a\nmine\ntheirs\nb\nm1\nm2\nc\n")]
    [InlineData(LineChoice.TheirsFirst, "a\ntheirs\nmine\nb\nm1\nm2\nc\n")]
    public void EachChoicePutsItsLinesInPlace(LineChoice choice, string expected)
    {
        var draft = Draft(Two);
        draft.Choose(1, choice);
        Assert.Equal((1, true), (draft.Left, draft.Changed));
        Assert.StartsWith(expected[..expected.IndexOf('b')], draft.Text());
        Assert.Contains("<<<<<<< HEAD\nm1\n", draft.Text());
        draft.Choose(3, choice);
        Assert.Equal((0, expected), (draft.Left, draft.Text()));
        draft.Choose(1, LineChoice.None);
        draft.Choose(3, LineChoice.None);
        Assert.Equal((false, Two), (draft.Changed, draft.Text()));
    }

    [Fact]
    public void InARebaseMineIsTheSideGitCallsTheirs()
    {
        var draft = Draft(Two, GitOperation.Rebase);
        draft.Choose(1, LineChoice.Mine);
        draft.Choose(3, LineChoice.TheirsFirst);
        Assert.Equal("a\ntheirs\nb\nm1\nm2\nc\n", draft.Text());
    }

    [Theory]
    [InlineData("<<<<<<< HEAD\na\n")]
    [InlineData("<<<<<<< HEAD\na\n=======\nb\n")]
    [InlineData("a\n=======\nb\n>>>>>>> dev\n")]
    [InlineData("<<<<<<< HEAD\na\n<<<<<<< HEAD\n=======\nb\n>>>>>>> dev\n")]
    [InlineData("<<<<<<< HEAD\na\n=======\nb\n=======\nc\n>>>>>>> dev\n")]
    public void MarkersThatDoNotPairUpAreNotRead(string text) => Assert.Null(MergeText.Parse(text, 7));

    [Fact]
    public void AMarkerHasOneLengthAndTextCanLookLikeAShorterOne()
    {
        Assert.False(MergeText.IsMarker("<<<<<<<< x\n", '<', 7));
        Assert.False(MergeText.IsMarker("<<<<<<<x\n", '<', 7));
        Assert.True(MergeText.IsMarker("=======\r\n", '=', 7));
        Assert.Equal(11, MergeText.UnusedMarkerSize(["a\n", "==========\n"], ["<<<<<<< x\n"]));
        Assert.Equal(7, MergeText.UnusedMarkerSize(["a\n"], []));
    }

    [Fact]
    public void AMissingLastLineEndingComesBackOnlyWithTheSideThatLacksIt()
    {
        var parts = MergeText.Unended(MergeText.Parse("a\n<<<<<<< HEAD\nmine\n=======\ntheirs\n>>>>>>> dev\n", 7)!,
            ["a\n", "mine"], [], ["a\n", "theirs\n"]);
        string Text(LineChoice choice)
        {
            var draft = new ResolutionDraft(File(parts));
            draft.Choose(1, choice);
            return draft.Text();
        }
        Assert.Equal("a\nmine", Text(LineChoice.Mine));
        Assert.Equal("a\ntheirs\n", Text(LineChoice.Theirs));
        Assert.Equal("a\nmine\ntheirs\n", Text(LineChoice.MineFirst));
        Assert.Equal("a\ntheirs\nmine", Text(LineChoice.TheirsFirst));
        Assert.Equal("a\n<<<<<<< HEAD\nmine\n=======\ntheirs\n>>>>>>> dev\n", Text(LineChoice.None));
    }

    [Fact]
    public void EditingKeepsTheEndingsOfLinesThatWereNotTouched()
    {
        var draft = Draft("<<<<<<< HEAD\none\r\ntwo\nthree\r\nfour\n=======\nother\n>>>>>>> dev\n");
        draft.Choose(0, LineChoice.Mine);
        Assert.Equal("one\ntwo\nthree\nfour\n", draft.EditText(0));
        draft.Edit(0, "zero\none\nthree\nand a half\nfour\n");
        Assert.Equal("zero\r\none\r\nthree\r\nand a half\r\nfour\n", draft.Text());
        draft.Edit(0, "");
        Assert.Equal((0, ""), (draft.Left, draft.Text()));
    }

    [Fact]
    public void AnUndecidedConflictIsEditedFromBothVersions()
    {
        var draft = Draft(Two);
        Assert.Equal("mine\ntheirs\n", draft.EditText(1));
        draft.Edit(1, "mine and theirs");
        draft.Choose(3, LineChoice.Theirs);
        // Text in the middle of a file always ends its line.
        Assert.Equal("a\nmine and theirs\nb\nc\n", draft.Text());
    }

    [Fact]
    public void AByteOrderMarkStaysAtTheStart()
    {
        var draft = Draft("<<<<<<< HEAD\n\uFEFFmine\n=======\n\uFEFFtheirs\n>>>>>>> dev\n");
        draft.Choose(0, LineChoice.MineFirst);
        Assert.Equal("\uFEFFmine\ntheirs\n", draft.Text());
        Assert.Equal("mine\ntheirs\n", draft.EditText(0));
        draft.Edit(0, "both\n");
        Assert.Equal("\uFEFFboth\n", draft.Text());
    }

    [Fact]
    public void MergedLinesCanBeEditedAFewAtATime()
    {
        var draft = Draft("1\n2\n3\n4\n5\n<<<<<<< HEAD\nx\n=======\ny\n>>>>>>> dev\n");
        var part = draft.Isolate(0, 1, 2);
        Assert.Equal((1, "2\n3\n", 1), (part, draft.EditText(1), draft.Left));
        Assert.False(draft.Changed);
        draft.Edit(1, "2\nnew\n3\n");
        draft.Choose(3, LineChoice.Mine);
        Assert.Equal("1\n2\nnew\n3\n4\n5\nx\n", draft.Text());
        draft.Choose(1, LineChoice.None);
        Assert.Equal("1\n2\n3\n4\n5\nx\n", draft.Text());
    }

    [Fact]
    public void WhatATextBoxWouldChangeIsNotEdited()
    {
        Assert.NotNull(Draft("a\rb\n").CannotEdit(0));
        Assert.NotNull(Draft(new string('x', ResolutionDraft.EditLimit) + "\n").CannotEdit(0));
        Assert.Null(Draft("a\r\nb\n").CannotEdit(0));
    }

    [Fact]
    public void TheNextUndecidedConflictIsFoundInBothDirections()
    {
        var draft = Draft(Two);
        Assert.Equal(1, draft.NextOpen(-1, 1));
        Assert.Equal(3, draft.NextOpen(1, 1));
        Assert.Equal(1, draft.NextOpen(3, 1));
        Assert.Equal(3, draft.NextOpen(1, -1));
        draft.Choose(1, LineChoice.Mine);
        Assert.Equal(3, draft.NextOpen(3, 1));
        draft.Choose(3, LineChoice.Mine);
        Assert.Null(draft.NextOpen(3, 1));
    }

    [Fact]
    public void ConflictsLeftInAnEditedFileAreFoundOnlyAsGitWroteThem()
    {
        var merge = MergeText.Parse(Two, 7)!;
        IReadOnlyList<MergePart>? Match(string text) => MergeText.Match(MergeText.Parse(text, 7)!, merge, withBase: false);
        var left = Match("a\nfixed\nb\n<<<<<<< x\nm1\nm2\n=======\n>>>>>>> y\nmore\n");
        Assert.Same(merge[3], left![1]);
        Assert.Equal(["a\n", "fixed\n", "b\n"], left[0].Merged!);
        Assert.Null(Match(Two.Replace("m1", "edited")));
        Assert.Null(Match(Two + Two));
    }

    [Fact]
    public void PartsShowWhatEachFileReallyHas()
    {
        // Git took "b2" from theirs and "d2" from ours.
        var parts = MergeText.Align(MergeText.Parse("a\nb2\nc\nd2\n<<<<<<< HEAD\nx\n=======\ny\n>>>>>>> dev\ne\n", 7)!,
            ["a\n", "b\n", "c\n", "d2\n", "x\n", "e\n"], [new(1, 1, 1, 1)],
            ["a\n", "b2\n", "c\n", "d\n", "extra\n", "y\n", "e\n"], [new(3, 2, 3, 1)]);
        Assert.Equal(["a\n|a\n|a\n", "b\n|b2\n|b2\n", "c\n|c\n|c\n", "d2\n|d\nextra\n|d2\n", "x\n|y\n|", "e\n|e\n|e\n"],
            parts.Select(part => $"{string.Concat(part.Ours)}|{string.Concat(part.Theirs)}|{string.Concat(part.Merged ?? [])}"));
    }

    [Fact]
    public void ConflictsGetTheLinesFromBeforeOutOfAWiderMerge()
    {
        var narrow = MergeText.Parse("a\n<<<<<<<\nm1\n=======\nt1\n>>>>>>>\nsame\n<<<<<<<\nm2\n=======\nt2\n>>>>>>>\nz\n", 7)!;
        var wide = MergeText.Parse("a\n<<<<<<<\nm1\nsame\nm2\n|||||||\nold\n=======\nt1\nsame\nt2\n>>>>>>>\nz\n", 7)!;
        var parts = MergeText.WithBase(narrow, wide);
        Assert.Equal(["old\n"], parts[1].Base);
        Assert.Equal(["old\n"], parts[3].Base);
    }
}
