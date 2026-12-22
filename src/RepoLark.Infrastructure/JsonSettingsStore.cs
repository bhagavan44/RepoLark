using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// settings.json. Each value is read by itself, and keys this version does not know are written back.
// legacyPath is workspace.json, which held these settings before settings.json existed.
public sealed class JsonSettingsStore(string path, string? legacyPath = null) : ISettingsStore
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly SemaphoreSlim _writing = new(1, 1);
    private int _latest;

    public static string DefaultPath =>
        Path.Combine(Path.GetDirectoryName(JsonWorkspaceStore.DefaultPath)!, "settings.json");

    public AppSettings Load()
    {
        if (File.Exists(path)) return Parse(Read(path));
        if (legacyPath == null || !File.Exists(legacyPath)) return new();
        // The workspace store reports a damaged workspace.json itself.
        var settings = Parse(Read(legacyPath, keepDamaged: false));
        try
        {
            // Written now, because the next workspace save drops these values from the old file.
            Write(path, settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return settings;
    }

    public Task SaveAsync(AppSettings settings)
    {
        var request = Interlocked.Increment(ref _latest);
        return Task.Run(async () =>
        {
            await _writing.WaitAsync();
            try
            {
                if (request != Volatile.Read(ref _latest)) return; // Newer settings are waiting to be written.
                Write(path, settings);
            }
            finally
            {
                _writing.Release();
            }
        });
    }

    // A copy to take to another computer. It holds only the values listed in Set, so nothing about
    // trust, identities or commands to run can leave with it.
    public static Task ExportAsync(string file, AppSettings settings) => Task.Run(() =>
    {
        var copy = new JsonObject();
        Set(copy, settings);
        JsonFile.Replace(file, Encoding.UTF8.GetBytes(copy.ToJsonString(Indented)));
    });

    // Reads the file again at each save, so what another version or a text editor added stays.
    private static void Write(string file, AppSettings settings)
    {
        var values = File.Exists(file) ? Read(file) : new();
        Set(values, settings);
        JsonFile.Replace(file, Encoding.UTF8.GetBytes(values.ToJsonString(Indented)));
    }

    // An unreadable file gives no values. A file that is not a JSON object is copied aside first.
    private static JsonObject Read(string file, bool keepDamaged = true)
    {
        try
        {
            // ReadAllText copes with the byte order mark some editors add.
            if (JsonNode.Parse(File.ReadAllText(file), documentOptions: new() { AllowDuplicateProperties = false })
                is JsonObject values) return values;
        }
        catch (JsonException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new();
        }
        if (keepDamaged) JsonFile.KeepDamaged(file);
        return new();
    }

    private static AppSettings Parse(JsonObject values)
    {
        var defaults = new AppSettings();
        return new()
        {
            Theme = Choice(values, nameof(AppSettings.Theme), defaults.Theme),
            FilesAsTree = Flag(values, nameof(AppSettings.FilesAsTree), defaults.FilesAsTree)
        };
    }

    private static void Set(JsonObject values, AppSettings settings)
    {
        values[nameof(AppSettings.Theme)] = settings.Theme.ToString();
        values[nameof(AppSettings.FilesAsTree)] = settings.FilesAsTree;
    }

    // Names only: Enum.TryParse would also accept numbers.
    private static T Choice<T>(JsonObject values, string key, T fallback) where T : struct, Enum =>
        values[key] is JsonValue value && value.TryGetValue(out string? name) && Enum.GetNames<T>().Contains(name)
            ? Enum.Parse<T>(name)
            : fallback;

    private static bool Flag(JsonObject values, string key, bool fallback) =>
        values[key] is JsonValue value && value.TryGetValue(out bool flag) ? flag : fallback;
}
