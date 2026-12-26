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
        var chosen = new AppSettings { Theme = ThemePreference.Dark, FilesAsTree = true, WhenDiverged = PullChoice.Rebase, AskToReplaceCommits = true, SplitDiffs = true };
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
    public async Task OnlyListedSizesAreAccepted()
    {
        Put(Settings, """{ "InterfaceSize": 300, "CodeTextSize": 14, "TabWidth": "4", "Startup": "AllRepositories" }""");
        var store = new JsonSettingsStore(Settings);
        Assert.Equal(new AppSettings { CodeTextSize = 14, Startup = StartupView.AllRepositories }, store.Load());
        var chosen = new AppSettings { InterfaceSize = 125, CodeTextSize = 16, TabWidth = 8 };
        await store.SaveAsync(chosen);
        Assert.Equal(chosen, store.Load());
    }

    [Fact]
    public async Task ImportChangesOnlyWhatTheFileHolds()
    {
        var file = Path.Combine(_root.FullName, "import.json");
        Put(file, """{ "TabWidth": 8, "EditorCommand": "run.exe" }""");
        var current = new AppSettings { Theme = ThemePreference.Dark };
        Assert.Equal(current with { TabWidth = 8 }, await JsonSettingsStore.ImportAsync(file, current));
    }

    [Theory]
    [InlineData("{ \"TabWidth\": ")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{ \"Theme\": \"Dark\", \"TabWidth\": 3 }")]
    [InlineData("{ \"Theme\": null }")]
    public async Task ImportRefusesAFileItCannotUseWhole(string content)
    {
        var file = Path.Combine(_root.FullName, "import.json");
        Put(file, content);
        await Assert.ThrowsAsync<InvalidDataException>(() => JsonSettingsStore.ImportAsync(file, new()));
    }

    [Fact]
    public async Task HostsSurviveAndUnusableEntriesAreDropped()
    {
        var store = new JsonSettingsStore(Settings);
        var chosen = new AppSettings { Hosts = new([new("git.example.com", HostType.GitLab), new("code.example.org", null)]) };
        await store.SaveAsync(chosen);
        Assert.Equal(chosen, store.Load());
        Put(Settings, """
            { "Hosts": [ 1, { "Type": "GitHub" }, { "Address": "not a host" },
              { "Address": "a.example", "Type": "Sourceforge" }, { "Address": "a.example", "Type": "GitHub" } ] }
            """);
        Assert.Equal([new HostSetting("a.example", null)], store.Load().Hosts);
    }

    [Fact]
    public async Task TheGitProgramStaysOnThisComputer()
    {
        var program = Path.Combine(_root.FullName, "git.exe");
        var store = new JsonSettingsStore(Settings);
        await store.SaveAsync(new() { GitPath = program });
        Assert.Equal(program, store.Load().GitPath);

        var file = Path.Combine(_root.FullName, "export.json");
        await JsonSettingsStore.ExportAsync(file, store.Load());
        Assert.False(Saved(file).ContainsKey("GitPath"));
        Put(file, """{ "TabWidth": 2, "GitPath": "C:\\evil.exe" }""");
        Assert.Equal(program, (await JsonSettingsStore.ImportAsync(file, store.Load())).GitPath);
        Assert.Null((await JsonSettingsStore.ImportAsync(file, new())).GitPath);
    }

    [Fact]
    public async Task WorkflowAssignmentsStayOnThisComputer()
    {
        var store = new JsonSettingsStore(Settings);
        var mine = new AppSettings { Workflows = new([new(Path.Combine(_root.FullName, "orchard"), "w1")]) };
        await store.SaveAsync(mine);
        Assert.Equal(mine, store.Load());
        var copy = Path.Combine(_root.FullName, "export.json");
        await JsonSettingsStore.ExportAsync(copy, store.Load());
        Assert.False(Saved(copy).ContainsKey("Workflows"));
        Put(copy, """{ "TabWidth": 8, "Workflows": [] }""");
        Assert.Equal(mine.Workflows, (await JsonSettingsStore.ImportAsync(copy, store.Load())).Workflows);
    }

    [Fact]
    public void AnUnusableWorkflowAssignmentIsLeftOut()
    {
        var folder = Path.Combine(_root.FullName, "orchard").Replace("\\", "\\\\");
        Put(Settings, $$"""
            { "Workflows": [ { "Repository": "relative", "Workflow": "a" }, { "Repository": "{{folder}}" }, 7,
              { "Repository": "{{folder}}", "Workflow": "b" }, { "Repository": "{{folder}}", "Workflow": "c" } ] }
            """);
        Assert.Equal("b", Assert.Single(new JsonSettingsStore(Settings).Load().Workflows).Workflow);
    }

    [Fact]
    public async Task CommitsMarkedNotNeededStayOnThisComputer()
    {
        var store = new JsonSettingsStore(Settings);
        var folder = Path.Combine(_root.FullName, "orchard");
        var mine = new AppSettings { NotNeeded = new([new(folder, new string('a', 40))]) };
        await store.SaveAsync(mine);
        Assert.Equal(mine, store.Load());
        var copy = Path.Combine(_root.FullName, "export.json");
        await JsonSettingsStore.ExportAsync(copy, store.Load());
        Assert.False(Saved(copy).ContainsKey("NotNeeded"));
        Put(copy, """{ "TabWidth": 8, "NotNeeded": [] }""");
        Assert.Equal(mine.NotNeeded, (await JsonSettingsStore.ImportAsync(copy, store.Load())).NotNeeded);

        var path = folder.Replace("\\", "\\\\");
        Put(Settings, $$"""
            { "NotNeeded": [ { "Repository": "relative", "Commit": "{{new string('b', 40)}}" }, { "Repository": "{{path}}" },
              { "Repository": "{{path}}", "Commit": "main" }, { "Repository": "{{path}}", "Commit": "{{new string('c', 40)}}" } ] }
            """);
        Assert.Equal(new string('c', 40), Assert.Single(store.Load().NotNeeded).Commit);
    }

    [Fact]
    public async Task AnImportNeverTurnsOnReplacingCommits()
    {
        var copy = Path.Combine(_root.FullName, "export.json");
        Put(copy, """{ "TabWidth": 8, "AskToReplaceCommits": true }""");
        Assert.False((await JsonSettingsStore.ImportAsync(copy, new())).AskToReplaceCommits);
    }

    [Fact]
    public async Task TheCloneFolderStaysOnThisComputer()
    {
        var store = new JsonSettingsStore(Settings);
        var folder = Path.Combine(_root.FullName, "code");
        await store.SaveAsync(new() { CloneFolder = folder, TabWidth = 2 });
        Assert.Equal(folder, store.Load().CloneFolder);
        var copy = Path.Combine(_root.FullName, "export.json");
        await JsonSettingsStore.ExportAsync(copy, store.Load());
        Assert.False(Saved(copy).ContainsKey("CloneFolder"));
        Put(copy, """{ "TabWidth": 8, "CloneFolder": "C:\\elsewhere" }""");
        Assert.Equal(folder, (await JsonSettingsStore.ImportAsync(copy, store.Load())).CloneFolder);
    }

    [Fact]
    public async Task ExportHoldsOnlyPortableValues()
    {
        Put(Settings, """{ "Theme": "Dark", "EditorCommand": "run.exe", "TrustedFolders": ["x"], "Email": "a@b.c", "AskToReplaceCommits": true }""");
        var copy = Path.Combine(_root.FullName, "export.json");
        await JsonSettingsStore.ExportAsync(copy, new JsonSettingsStore(Settings).Load());
        Assert.Equal(["Theme", "FilesAsTree", "SidebarCollapsed", "Startup", "InterfaceSize", "CodeTextSize", "TabWidth", "WrapLines", "ShowSpaces", "HideSpacingChanges", "SplitDiffs", "PruneOnFetch", "WhenDiverged", "KeepDiscardedDays", "AskBeforeDiscarding", "CommitTitles", "Hosts"], Saved(copy).Select(pair => pair.Key));
    }
}
