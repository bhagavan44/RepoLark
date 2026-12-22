using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class WorkspaceStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-");

    private string File => Path.Combine(_root.FullName, "nested", "workspace.json");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task SavedTabIsReadBack()
    {
        Assert.Null(new JsonWorkspaceStore(File).Load().ActiveTab);
        await new JsonWorkspaceStore(File).SaveAsync(new() { ActiveTab = _root.FullName });
        Assert.Equal(_root.FullName, new JsonWorkspaceStore(File).Load().ActiveTab);
        Assert.Equal([File], Directory.GetFiles(Path.GetDirectoryName(File)!));
    }

    [Fact]
    public async Task LastOfSeveralSavesWins()
    {
        var store = new JsonWorkspaceStore(File);
        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => store.SaveAsync(new() { ActiveTab = $"{i}" })));
        Assert.Equal("29", store.Load().ActiveTab);
    }

    [Fact]
    public async Task RepositoriesSurviveAndUnusableEntriesAreDropped()
    {
        var kept = new SavedRepository(_root.FullName, true, new(2026, 12, 21, 9, 30, 0, TimeSpan.FromHours(5.5)));
        await new JsonWorkspaceStore(File).SaveAsync(new() { Repositories = [kept, new("relative/path", false, default)] });
        Assert.Equal([kept], new JsonWorkspaceStore(File).Load().Repositories);
        System.IO.File.WriteAllText(File, "{ \"Repositories\": [null, { \"Path\": null }] }");
        Assert.Empty(new JsonWorkspaceStore(File).Load().Repositories);
        System.IO.File.WriteAllText(File, "{ \"Repositories\": null }");
        Assert.Empty(new JsonWorkspaceStore(File).Load().Repositories);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"Repositories\": ")]
    [InlineData("{ \"Repositories\": 5 }")]
    [InlineData("null")]
    public void DamagedFileFallsBackToDefaults(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, content);
        Assert.Empty(new JsonWorkspaceStore(File).Load().Repositories);
        // "null" is valid JSON, so there is nothing to recover from it.
        if (content != "null") Assert.Equal(content, System.IO.File.ReadAllText(File + ".damaged"));
    }
}
