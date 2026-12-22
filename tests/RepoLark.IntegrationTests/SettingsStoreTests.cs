using System.Text.Json.Nodes;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-");

    private string Settings => Path.Combine(_root.FullName, "nested", "settings.json");
    private string Workspace => Path.Combine(_root.FullName, "nested", "workspace.json");

    public void Dispose() => _root.Delete(recursive: true);

    private void Put(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private JsonObject Saved(string file) => Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(file)));

    [Fact]
    public async Task SavedValuesAreReadBack()
    {
        var chosen = new AppSettings { Theme = ThemePreference.Dark, FilesAsTree = true };
        Assert.Equal(new AppSettings(), new JsonSettingsStore(Settings).Load());
        await new JsonSettingsStore(Settings).SaveAsync(chosen);
        Assert.Equal(chosen, new JsonSettingsStore(Settings).Load());
        Assert.Equal([Settings], Directory.GetFiles(Path.GetDirectoryName(Settings)!));
    }

    [Fact]
    public async Task LastOfSeveralSavesWins()
    {
        var store = new JsonSettingsStore(Settings);
        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => store.SaveAsync(new() { Theme = (ThemePreference)(i % 3) })));
        Assert.Equal(ThemePreference.Dark, store.Load().Theme);
    }

    [Fact]
    public async Task UnknownKeysAreKept()
    {
        Put(Settings, """{ "Theme": "Light", "FromLater": { "Items": [1, 2] } }""");
        var store = new JsonSettingsStore(Settings);
        await store.SaveAsync(store.Load() with { FilesAsTree = true });
        var saved = Saved(Settings);
        Assert.Equal("""{"Items":[1,2]}""", saved["FromLater"]!.ToJsonString());
        Assert.Equal("Light", (string?)saved["Theme"]);
        Assert.True((bool)saved["FilesAsTree"]!);
    }

    [Theory]
    [InlineData("\"Sepia\"")]
    [InlineData("\"1\"")]
    [InlineData("2")]
    [InlineData("null")]
    [InlineData("{}")]
    public void AnInvalidValueFallsBackAlone(string theme)
    {
        Put(Settings, $$"""{ "Theme": {{theme}}, "FilesAsTree": true }""");
        Assert.Equal(new AppSettings { FilesAsTree = true }, new JsonSettingsStore(Settings).Load());
        Put(Settings, """{ "Theme": "Dark", "FilesAsTree": "yes" }""");
        Assert.Equal(new AppSettings { Theme = ThemePreference.Dark }, new JsonSettingsStore(Settings).Load());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"Theme\": ")]
    [InlineData("[1]")]
    [InlineData("null")]
    [InlineData("{ \"Theme\": \"Dark\", \"Theme\": \"Light\" }")]
    public async Task ADamagedFileIsBackedUpBeforeItIsReplaced(string content)
    {
        Put(Settings, content);
        var store = new JsonSettingsStore(Settings);
        Assert.Equal(new AppSettings(), store.Load());
        Assert.Equal(content, File.ReadAllText(Settings + ".damaged"));
        await store.SaveAsync(new() { Theme = ThemePreference.Dark });
        Assert.Equal(ThemePreference.Dark, store.Load().Theme);
        Assert.Equal(content, File.ReadAllText(Settings + ".damaged"));
    }

    [Fact]
    public async Task OldSettingsMoveOutOfTheWorkspaceFileOnce()
    {
        var repository = new SavedRepository(_root.FullName, true, new(2026, 12, 21, 9, 30, 0, TimeSpan.Zero));
        var old = JsonNode.Parse("""{ "Theme": "Dark", "FilesAsTree": true, "Repositories": [] }""")!;
        old["Repositories"]!.AsArray().Add(new JsonObject
        {
            ["Path"] = repository.Path, ["Pinned"] = true, ["LastUsed"] = repository.LastUsed
        });
        Put(Workspace, old.ToJsonString());

        var chosen = new AppSettings { Theme = ThemePreference.Dark, FilesAsTree = true };
        Assert.Equal(chosen, new JsonSettingsStore(Settings, Workspace).Load());

        // Saving the workspace drops the old values, and the list survives.
        var workspace = new JsonWorkspaceStore(Workspace);
        await workspace.SaveAsync(workspace.Load());
        Assert.False(Saved(Workspace).ContainsKey("Theme"));
        Assert.Equal([repository], workspace.Load().Repositories);
        Assert.Equal(chosen, new JsonSettingsStore(Settings, Workspace).Load());

        // settings.json wins from now on.
        Put(Workspace, """{ "Theme": "Light" }""");
        Assert.Equal(chosen, new JsonSettingsStore(Settings, Workspace).Load());
    }

    [Fact]
    public void ADamagedWorkspaceFileMigratesNothing()
    {
        Put(Workspace, "{");
        Assert.Equal(new AppSettings(), new JsonSettingsStore(Settings, Workspace).Load());
        Assert.False(File.Exists(Workspace + ".damaged"));
    }

    [Fact]
    public async Task ExportHoldsOnlyPortableValues()
    {
        Put(Settings, """{ "Theme": "Dark", "EditorCommand": "run.exe", "TrustedFolders": ["x"], "Email": "a@b.c" }""");
        var copy = Path.Combine(_root.FullName, "export.json");
        await JsonSettingsStore.ExportAsync(copy, new JsonSettingsStore(Settings).Load());
        Assert.Equal(["Theme", "FilesAsTree"], Saved(copy).Select(pair => pair.Key));
    }
}
