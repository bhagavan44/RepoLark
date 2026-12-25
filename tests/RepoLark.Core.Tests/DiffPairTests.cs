using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class DiffPairTests
{
    private const string Note = "\\ No newline at end of file";

    // Each row as "old number:text | new number:text", with nothing on an empty side.
    private static string[] Rows(string patch)
    {
        var lines = DiffLine.Parse(patch, TestContext.Current.CancellationToken);
        var pairs = DiffPair.From(lines, TestContext.Current.CancellationToken);
        // Every line is shown, in its order, on the sides that have it.
        Assert.Equal(Enumerable.Range(0, lines.Count),
            pairs.SelectMany(pair => new[] { pair.Old, pair.New }).OfType<int>().Distinct().Order());
        Assert.Equal(pairs.Select(pair => pair.Old).OfType<int>().Order(), pairs.Select(pair => pair.Old).OfType<int>());
        Assert.Equal(pairs.Select(pair => pair.New).OfType<int>().Order(), pairs.Select(pair => pair.New).OfType<int>());
        return pairs.Select(pair => $"{Side(pair.Old, true)} | {Side(pair.New, false)}").ToArray();

        string Side(int? index, bool old) => index is not { } i ? ""
            : (old ? lines[i].OldNumber : lines[i].NewNumber) is { } number ? $"{number}:{lines[i].Text}" : lines[i].Text;
    }

    [Fact]
    public void MoreRemovedThanAddedLeavesTheNewSideEmpty() => Assert.Equal(
        ["@@ -7,5 +9,3 @@ | @@ -7,5 +9,3 @@", "7: a | 9: a", "8:-b | 10:+x", "9:-c | ", "10:-d | ", "11: e | 11: e"],
        Rows("@@ -7,5 +9,3 @@\n a\n-b\n-c\n-d\n+x\n e\n"));

    [Fact]
    public void MoreAddedThanRemovedLeavesTheOldSideEmpty() => Assert.Equal(
        ["@@ -1 +1,3 @@ | @@ -1 +1,3 @@", "1:-a | 1:+x", " | 2:+y", " | 3:+z"],
        Rows("@@ -1 +1,3 @@\n-a\n+x\n+y\n+z\n"));

    [Fact]
    public void RunsApartFromEachOtherAreNotPaired() => Assert.Equal(
        ["@@ -1,3 +1,3 @@ | @@ -1,3 +1,3 @@", "1:-a | ", "2: b | 1: b", " | 2:+x", "3: c | 3: c",
            "@@ -30 +30,0 @@ | @@ -30 +30,0 @@", "30:-d | ", "@@ -39,0 +39 @@ | @@ -39,0 +39 @@", " | 39:+e"],
        Rows("@@ -1,3 +1,3 @@\n-a\n b\n+x\n c\n@@ -30 +30,0 @@\n-d\n@@ -39,0 +39 @@\n+e\n"));

    [Fact]
    public void ARemovalAfterAnAdditionStartsANewRun() => Assert.Equal(
        ["@@ -1,2 +1,2 @@ | @@ -1,2 +1,2 @@", "1:-a | 1:+x", "2:-b | 2:+y"],
        Rows("@@ -1,2 +1,2 @@\n-a\n+x\n-b\n+y\n"));

    [Fact]
    public void AnAddedOrDeletedFileHasOneEmptySide()
    {
        Assert.Equal(["new file mode 100644 | new file mode 100644", "--- /dev/null | --- /dev/null", "+++ b/a | +++ b/a",
            "@@ -0,0 +1,2 @@ | @@ -0,0 +1,2 @@", " | 1:+a", " | 2:+b"],
            Rows("new file mode 100644\n--- /dev/null\n+++ b/a\n@@ -0,0 +1,2 @@\n+a\n+b\n"));
        Assert.Equal(["@@ -1,2 +0,0 @@ | @@ -1,2 +0,0 @@", "1:-a | ", "2:-b | "], Rows("@@ -1,2 +0,0 @@\n-a\n-b\n"));
    }

    [Fact]
    public void TheMissingNewlineStaysOnItsOwnSide()
    {
        const string header = "@@ -1,2 +1,2 @@";
        Assert.Equal([$"{header} | {header}", "1: a | 1: a", "2:-b | 2:+b", $"{Note} | "],
            Rows($"{header}\n a\n-b\n{Note}\n+b\n"));
        Assert.Equal([$"{header} | {header}", "1: a | 1: a", "2:-b | 2:+b", $" | {Note}"],
            Rows($"{header}\n a\n-b\n+b\n{Note}\n"));
        Assert.Equal([$"{header} | {header}", "1:-a | 1:+x", $"{Note} | {Note}"],
            Rows($"{header}\n-a\n{Note}\n+x\n{Note}\n"));
        // Neither side ends in a newline.
        Assert.Equal([$"{header} | {header}", "1:-a | 1:+x", "2: b | 2: b", $"{Note} | {Note}"],
            Rows($"{header}\n-a\n+x\n b\n{Note}\n"));
    }

    [Fact]
    public void WindowsLineEndingsPairLikeAnyOther() => Assert.Equal(
        ["@@ -1,2 +1,2 @@ | @@ -1,2 +1,2 @@", "1:-a | 1:+a", "2: b | 2: b"],
        Rows("@@ -1,2 +1,2 @@\n-a\r\n+a\n b\r\n"));

    [Fact]
    public void LongLinesAreKeptWhole()
    {
        var text = new string('x', 100_000);
        Assert.Equal($"1:-{text} | 1:+{text}y", Rows($"@@ -1 +1 @@\n-{text}\n+{text}y\n")[1]);
    }

    [Theory]
    [InlineData("similarity index 100%\nrename from a\nrename to b\n", 3)]
    [InlineData("diff --git a/a b/a\nBinary files a/a and b/a differ\n", 2)]
    [InlineData("", 0)]
    public void LinesOutsideHunksBelongToBothSides(string patch, int count)
    {
        var pairs = DiffPair.From(DiffLine.Parse(patch, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.Equal(Enumerable.Range(0, count).Select(i => new DiffPair(i, i)), pairs);
    }

    [Fact]
    public void StopsWhenCanceled() => Assert.Throws<OperationCanceledException>(() =>
        DiffPair.From([new(" a", 1, 1)], new CancellationToken(canceled: true)));
}
