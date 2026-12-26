using System.Text.RegularExpressions;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

// What can be told without installing anything. build/test-packages.ps1 does the rest, on Windows and Linux.
public sealed class PackageTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-packages-");
    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task ThePackageCheckNoticesASettingOrDraftThatIsLost()
    {
        var token = TestContext.Current.CancellationToken;
        var data = Path.Combine(_root.FullName, "data");
        var repository = Path.Combine(_root.FullName, "orchard");
        foreach (var folder in new[] { "objects", "refs" }) Directory.CreateDirectory(Path.Combine(repository, ".git", folder));
        await File.WriteAllTextAsync(Path.Combine(repository, ".git", "HEAD"), "ref: refs/heads/main\n", token);
        Task<int> Run(string action) => PackageData.RunAsync([action, data, repository]);

        Assert.Equal(0, await Run("write"));
        Assert.Equal(1, await Run("write"));
        Assert.Equal(1, await Run("check")); // The app has not opened it yet.

        var store = await SqliteWorkspaceStore.OpenAsync(Path.Combine(data, "workspace.db"), token);
        Assert.Equal(0, await Run("check"));
        await ((ISettingsStore)store).SaveAsync(OldWorkspaces.Settings with { TabWidth = 8 });
        await store.FlushAsync();
        Assert.Equal(1, await Run("check"));
        await ((ISettingsStore)store).SaveAsync(OldWorkspaces.Settings);
        await store.ForgetDraftAsync(RepositoryInspector.Locate(repository)!);
        await store.FlushAsync();
        Assert.Equal(1, await Run("check"));
    }

    [Fact]
    public async Task TheInstallerKeepsItsIdentityAndStaysOutOfTheDataFolder()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "RepoLark.sln"))) root = root.Parent!;
        var token = TestContext.Current.CancellationToken;
        async Task<string> Read(string path) => (await File.ReadAllTextAsync(Path.Combine(root.FullName, path), token)).ReplaceLineEndings("\n");
        var script = await Read("build/RepoLark.iss");

        // With another, an upgrade would install a second RepoLark beside the first.
        Assert.Contains("#define Id \"D6C1E3B4-7E0B-4C55-9A54-2F6B0C8E5A17\"", script);
        Assert.Contains("\nAppVersion={#AppVersion}\n", script);
        Assert.Contains("\nPrivilegesRequired=lowest\n", script);
        Assert.Contains("\nCloseApplications=no\n", script);
        var icon = Regex.Match(await Read("src/RepoLark.Desktop/RepoLark.Desktop.csproj"), "<ApplicationIcon>(.+)</").Groups[1].Value;
        Assert.Contains($"\nSetupIconFile=..\\src\\RepoLark.Desktop\\{icon.Replace('/', '\\')}\n", script);

        // Program files are in Programs\RepoLark. Only a comment and what the user reads may name the data folder.
        var data = Path.GetFileName(Path.GetDirectoryName(SqliteWorkspaceStore.DefaultPath))!;
        Assert.All(script.Split('\n').Where(line => line.Contains($@"Local\{data}") || line.Contains($@"{{localappdata}}\{data}")),
            line => Assert.True(line.StartsWith(';') || line.StartsWith("ConfirmUninstall="), line));
        Assert.DoesNotContain("[UninstallDelete]", script);
        Assert.DoesNotContain("[InstallDelete]", script);
        Assert.DoesNotContain("DelTree", script);
    }
}
