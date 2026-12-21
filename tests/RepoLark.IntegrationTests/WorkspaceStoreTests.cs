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

    [Theory]
    [InlineData("")]
    [InlineData("{ \"Theme\": ")]
    [InlineData("{ \"Theme\": \"Sepia\" }")]
    [InlineData("null")]
    public void DamagedFileFallsBackToDefaults(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, content);
        Assert.Equal(new WorkspaceState(), new JsonWorkspaceStore(File).Load());
    }
}
