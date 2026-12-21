using System.Text.Json;
using System.Text.Json.Serialization;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

public sealed class JsonWorkspaceStore(string path) : IWorkspaceStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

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
            var state = JsonSerializer.Deserialize<WorkspaceState>(File.ReadAllBytes(path), Options) ?? new();
            return state with
            {
                Repositories = (state.Repositories ?? []).Where(r => r?.Path != null && Path.IsPathFullyQualified(r.Path)).ToArray(),
                OpenTabs = (state.OpenTabs ?? []).Where(path => path != null && Path.IsPathFullyQualified(path)).ToArray()
            };
        }
        catch (JsonException)
        {
            KeepDamagedFile();
            return new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    // The next save replaces the file, so leave a copy the user can recover their list from.
    private void KeepDamagedFile()
    {
        try
        {
            File.Copy(path, path + ".damaged", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public Task SaveAsync(WorkspaceState state)
    {
        var request = Interlocked.Increment(ref _latest);
        return Task.Run(async () =>
        {
            await _writing.WaitAsync();
            try
            {
                if (request != Volatile.Read(ref _latest)) return; // A newer state is waiting to be written.
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // Replace the file in one move, so a crash cannot leave half of it behind.
                var pending = path + ".tmp";
                await File.WriteAllBytesAsync(pending, JsonSerializer.SerializeToUtf8Bytes(state, Options));
                File.Move(pending, path, overwrite: true);
            }
            finally
            {
                _writing.Release();
            }
        });
    }
}
