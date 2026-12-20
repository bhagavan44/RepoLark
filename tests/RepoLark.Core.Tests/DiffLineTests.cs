using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class DiffLineTests
{
    [Fact]
    public void NumbersContextAndEditsAcrossHunks()
    {
        var lines = DiffLine.Parse("@@ -8,2 +10,2 @@ Section\r\n context\r\n--- old\n" +
            "\\ No newline at end of file\n+++ new\n@@ -30 +32 @@\n final\n",
            TestContext.Current.CancellationToken);
        Assert.Equal([0, 5], lines.Index().Where(pair => pair.Item.IsHunkHeader).Select(pair => pair.Index));
        Assert.Equal(new DiffLine(" context", 8, 10), lines[1]);
        Assert.Equal(new DiffLine("--- old", 9), lines[2]);
        Assert.True(lines[2].Removed);
        Assert.Equal(new DiffLine("\\ No newline at end of file"), lines[3]);
        Assert.Equal(new DiffLine("+++ new", null, 11), lines[4]);
        Assert.True(lines[4].Added);
        Assert.Equal(new DiffLine(" final", 30, 32), lines[^1]);
    }

    [Fact]
    public void LeavesFileHeadersUnnumberedBetweenCreationAndDeletion()
    {
        var lines = DiffLine.Parse("@@ -0,0 +1 @@\n+first\ndiff --git a/b b/b\n--- a/b\n+++ /dev/null\n@@ -1 +0,0 @@\n-last",
            TestContext.Current.CancellationToken);
        Assert.Equal(new DiffLine("+first", null, 1), lines[1]);
        Assert.Equal(new DiffLine("--- a/b"), lines[3]);
        Assert.Equal(new DiffLine("+++ /dev/null"), lines[4]);
        Assert.Equal(new DiffLine("-last", 1), lines[^1]);
    }
}
