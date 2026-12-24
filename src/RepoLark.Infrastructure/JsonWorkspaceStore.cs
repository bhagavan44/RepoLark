using System.Text.Json;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

public sealed class JsonWorkspaceStore(string path) : IWorkspaceStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly SemaphoreSlim _writing = new(1, 1);
    private int _latest;

    // .NET maps this folder to Application Support on macOS and XDG_DATA_HOME or ~/.local/share on Linux.
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "RepoLark", "workspace.json");

    public WorkspaceState Load()
    {
        try
        {
            return Parse(File.ReadAllBytes(path));
        }
        catch (JsonException)
        {
            JsonFile.KeepDamaged(path);
            return new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    internal static WorkspaceState Parse(byte[] bytes)
    {
        var state = JsonSerializer.Deserialize<WorkspaceState>(bytes, Options) ?? new();
        return state with
        {
            Repositories = (state.Repositories ?? []).Where(r => r?.Path != null && Path.IsPathFullyQualified(r.Path)).ToArray(),
            OpenTabs = Qualified(state.OpenTabs),
            Folders = Qualified(state.Folders),
            Excluded = Qualified(state.Excluded)
        };
    }

    private static string[] Qualified(IReadOnlyList<string>? paths) =>
        (paths ?? []).Where(path => path != null && Path.IsPathFullyQualified(path)).ToArray();

    public Task SaveAsync(WorkspaceState state)
    {
        var request = Interlocked.Increment(ref _latest);
        return Task.Run(async () =>
        {
            await _writing.WaitAsync();
            try
            {
                if (request != Volatile.Read(ref _latest)) return; // A newer state is waiting to be written.
                JsonFile.Replace(path, JsonSerializer.SerializeToUtf8Bytes(state, Options));
            }
            finally
            {
                _writing.Release();
            }
        });
    }
}
