using System.Text.Json;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

// For build/test-packages.ps1, which upgrades an installed RepoLark. "write" leaves the workspace that 1.4.0 saved, with
// settings and a commit draft for a trusted repository. "check" fails unless the upgraded app opened it and kept them.
internal static class PackageData
{
    public const string Argument = "--package-data";
    private const int Released = 3;

    public static async Task<int> RunAsync(string[] arguments)
    {
        try
        {
            switch (arguments)
            {
                case ["write", var folder, var repository]:
                    Write(folder, Locate(repository));
                    break;
                case ["check", var folder, var repository]:
                    await CheckAsync(folder, Locate(repository));
                    break;
                default:
                    throw new ArgumentException("Expected write or check, a data folder and a repository.");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static RepositoryTarget Locate(string repository) =>
        RepositoryInspector.Locate(repository) ?? throw new IOException("There is no repository.");

    private static void Write(string folder, RepositoryTarget trusted)
    {
        // It may be someone's own.
        if (Directory.Exists(folder)) throw new IOException("There is a data folder already.");
        Directory.CreateDirectory(folder);
        OldWorkspaces.Write(Released, folder, trusted);
    }

    private static async Task CheckAsync(string folder, RepositoryTarget trusted)
    {
        var database = Path.Combine(folder, "workspace.db");
        // Asked first, because opening the workspace here would upgrade it as well.
        Same(OldWorkspaces.Current, OldWorkspaces.Ask(database, "PRAGMA user_version"), "version of the workspace");
        Same(Released, OldWorkspaces.Ask(SqliteWorkspaceStore.CopyOf(database), "PRAGMA user_version"), "version of the copy");
        var store = await SqliteWorkspaceStore.OpenAsync(database);
        Same(OldWorkspaces.Settings, ((ISettingsStore)store).Load(), "settings");
        Same(OldWorkspaces.Draft, await store.ReadDraftAsync(OldWorkspaces.Key(trusted)), "draft");
        var saved = store.Load().Repositories.SingleOrDefault(r => r.Path == trusted.WorkTree);
        Same((trusted, true, "Work"), (saved?.Target, saved?.Pinned ?? false, saved?.Group), "repository");
    }

    private static void Same<T>(T expected, T actual, string what)
    {
        if (!Equals(expected, actual))
            throw new IOException($"The {what} changed: {JsonSerializer.Serialize(actual)}");
    }
}
