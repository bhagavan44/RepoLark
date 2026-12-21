using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class WorkspaceStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-");

    private string File => Path.Combine(_root.FullName, "nested", "workspace.json");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task SavedThemeIsReadBack()
    {
        Assert.Equal(ThemePreference.System, new JsonWorkspaceStore(File).Load().Theme);
        await new JsonWorkspaceStore(File).SaveAsync(new() { Theme = ThemePreference.Dark });
        Assert.Equal(ThemePreference.Dark, new JsonWorkspaceStore(File).Load().Theme);
        Assert.Equal([File], Directory.GetFiles(Path.GetDirectoryName(File)!));
    }

    [Fact]
    public async Task LastOfSeveralSavesWins()
    {
        var store = new JsonWorkspaceStore(File);
        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => store.SaveAsync(new() { Theme = (ThemePreference)(i % 3) })));
        Assert.Equal(ThemePreference.Dark, store.Load().Theme);
    }

    [Fact]
    public async Task RepositoriesSurviveAndUnusableEntriesAreDropped()
    {
        var kept = new SavedRepository(_root.FullName, true, new(2026, 12, 21, 9, 30, 0, TimeSpan.FromHours(5.5)));
        await new JsonWorkspaceStore(File).SaveAsync(new() { Repositories = [kept, new("relative/path", false, default)] });
        Assert.Equal([kept], new JsonWorkspaceStore(File).Load().Repositories);
        System.IO.File.WriteAllText(File, "{ \"Theme\": \"Dark\", \"Repositories\": [null, { \"Path\": null }] }");
        var state = new JsonWorkspaceStore(File).Load();
        Assert.Equal(ThemePreference.Dark, state.Theme);
        Assert.Empty(state.Repositories);
        System.IO.File.WriteAllText(File, "{ \"Repositories\": null }");
        Assert.Empty(new JsonWorkspaceStore(File).Load().Repositories);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"Theme\": ")]
    [InlineData("{ \"Theme\": \"Sepia\" }")]
    [InlineData("null")]
    public void DamagedFileFallsBackToDefaults(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, content);
        var state = new JsonWorkspaceStore(File).Load();
        Assert.Equal(ThemePreference.System, state.Theme);
        Assert.Empty(state.Repositories);
        // "null" is valid JSON, so there is nothing to recover from it.
        if (content != "null") Assert.Equal(content, System.IO.File.ReadAllText(File + ".damaged"));
    }
}
