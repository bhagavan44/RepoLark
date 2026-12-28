using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

// What the next run of the app makes of the log that the last one left.
public sealed class InterruptedOperationTests : IDisposable
{
    private const string Dead = "0123abcd";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-interrupted-");

    public void Dispose() => _root.Delete(recursive: true);

    private string Folder => Directory.CreateDirectory(Path.Combine(_root.FullName, "logs")).FullName;
    private string Log => Path.Combine(Folder, "operations.log");
    private string[] Marks => Directory.GetFiles(Folder, "*.running");

    private static string Line(string run, int operation, string kind, string state) =>
        $$"""{"time":"2025-09-01T12:00:00.000Z","run":"{{run}}","operation":{{operation}},"repository":1,"kind":"{{kind}}","state":"{{state}}"}""" + "\n";

    // Starts, looks and ends in order.
    private async Task<OperationKind[]> StartAsync()
    {
        var log = new OperationLog(Folder);
        var found = await log.Interrupted;
        await log.CloseAsync();
        return [.. found];
    }

    private int CountState(string state)
    {
        using var reader = new StreamReader(File.Open(Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var count = 0;
        while (reader.ReadLine() is { } line)
            if (line.Contains($"\"state\":\"{state}\"")) count++;
        return count;
    }

    [Fact]
    public async Task OnlyWhatHadBegunAndHasNoOutcomeIsToldAndOnlyOnce()
    {
        File.WriteAllText(Log, Line(Dead, 1, "Commit", "Queued") + Line(Dead, 1, "Commit", "Running") + Line(Dead, 1, "Commit", "Succeeded")
            + Line(Dead, 2, "Push", "Queued") + Line(Dead, 2, "Push", "Running") + Line(Dead, 3, "Fetch", "Queued"));
        // The system does not always take the file of a run that crashed away.
        File.WriteAllText(Path.Combine(Folder, Dead + ".running"), "");
        Assert.Equal([OperationKind.Push], await StartAsync());
        Assert.Equal(2, CountState("Interrupted"));
        Assert.Empty(Marks);
        Assert.Empty(await StartAsync());
        Assert.Equal(2, CountState("Interrupted"));
    }

    [Fact]
    public async Task ARunThatIsStillGoingOnIsLeftAlone()
    {
        var feed = new OperationFeed();
        var first = new OperationLog(Folder);
        feed.Changed += first.Record;
        Assert.True(await first.Alone);
        var run = feed.Start(OperationKind.Push, "orchard", "/a", () => { });
        run.Begin();
        // The file exists as soon as the queued event is opened. Wait for the running
        // event to reach disk before a second instance tries to inspect it.
        bool Running() => File.Exists(Log) && CountState("Running") > 0;
        for (var i = 0; i < 500 && !Running(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(Running());

        var second = new OperationLog(Folder);
        Assert.Empty(await second.Interrupted);
        Assert.False(await second.Alone);
        await second.CloseAsync();
        Assert.Single(Marks);
        Assert.Equal(0, CountState("Interrupted"));

        // What ended in the last moment is written before the log closes.
        run.Succeed();
        await first.CloseAsync();
        Assert.Empty(Marks);
        Assert.Contains("Succeeded", File.ReadAllLines(Log)[^1]);
        var third = new OperationLog(Folder);
        Assert.Empty(await third.Interrupted);
        Assert.True(await third.Alone);
        await third.CloseAsync();
    }

    // The log is only a file, so a name in it is never followed out of the folder, and a broken line hides no other.
    [Fact]
    public async Task ATornOrForeignLineHurtsNothing()
    {
        var other = Path.Combine(_root.FullName, "notes.running");
        File.WriteAllText(other, "mine");
        var mine = Path.Combine(Folder, "mine.running");
        File.WriteAllText(mine, "mine");
        File.WriteAllText(Log, Line("../notes", 1, "Push", "Running") + "null\n[]\n{\"run\":5}\n" + Line(Dead, 1, "Something", "Running")
            + Line(Dead, 2, "Merge", "Running") + Line(Dead, 3, "Commit", "Running")[..40]);
        Assert.Equal([OperationKind.Merge], await StartAsync());
        Assert.Equal(["mine", "mine"], [File.ReadAllText(other), File.ReadAllText(mine)]);
        // The new line is one of its own.
        Assert.StartsWith("{\"time\"", File.ReadAllLines(Log)[^1]);
        Assert.Equal(1, CountState("Interrupted"));
        Assert.Empty(await StartAsync());
    }

    [Fact]
    public void OnlyOldFoldersThatRepoLarkMadeAreCleanedUp()
    {
        var now = DateTime.UtcNow;
        string[] own = ["repolark-merge-aB3xY9", "repolark-message-aB3xY9", "RepoLark-probe-aB3xY9", "RepoLark-merge-" + new string('a', 32)];
        string[] others = ["repolark-merge-aB3xY", "repolark-merge-notes", "my-repolark-merge-aB3xY9", "REPOLARK-MERGE-aB3xY9", "repolark-merge-aB3xY9.old",
            "RepoLark-merge-" + new string('A', 32), "RepoLark-merge-" + new string('a', 31), "RepoLark-aB3xY9", "orchard"];
        // Links to a folder of the user's, by name and from within.
        var kept = Directory.CreateDirectory(Path.Combine(_root.FullName, "kept")).FullName;
        File.WriteAllText(Path.Combine(kept, "work.txt"), "mine");
        var temporary = Directory.CreateDirectory(Path.Combine(_root.FullName, "tmp")).FullName;
        string At(string name) => Path.Combine(temporary, name);
        void Make(string name, double age)
        {
            Directory.CreateDirectory(At(name));
            File.WriteAllText(Path.Combine(At(name), "file"), "x");
            Directory.SetLastWriteTimeUtc(At(name), now.AddDays(-age));
        }
        foreach (var name in own.Concat(others)) Make(name, 2);
        Make("repolark-merge-recent", 0);
        Make("repolark-merge-Recent", 0);
        Make("repolark-merge-rEcent", 0.9);
        File.WriteAllText(At("repolark-merge-aFile1"), "a file");
        File.SetLastWriteTimeUtc(At("repolark-merge-aFile1"), now.AddDays(-2));
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(At("repolark-merge-aLink1"), kept);
            Directory.CreateSymbolicLink(Path.Combine(At(own[0]), "link"), kept);
            Directory.SetLastWriteTimeUtc(At(own[0]), now.AddDays(-2));
            Directory.SetLastWriteTimeUtc(kept, now.AddDays(-2));
        }
        var before = Directory.GetFileSystemEntries(temporary).Select(Path.GetFileName).ToArray();

        TemporaryFolders.RemoveLeftovers(temporary);

        Assert.Equal(before.Except(own).Order(), Directory.GetFileSystemEntries(temporary).Select(Path.GetFileName).Order());
        Assert.Equal("mine", File.ReadAllText(Path.Combine(kept, "work.txt")));
        TemporaryFolders.RemoveLeftovers(At("missing"));
    }
}
