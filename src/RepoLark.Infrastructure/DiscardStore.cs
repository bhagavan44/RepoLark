using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// Copies of discarded work, one folder per discard, laid out so that a file can also be taken back by hand:
// "files" holds what was on disk, "staged" what was in the index, and record.json says where they came from.
public sealed class DiscardStore(string folder, TimeProvider? clock = null) : IDiscardStore
{
    private const string Stamp = "yyyyMMdd-HHmmss";

    public static string DefaultPath =>
        Path.Combine(Path.GetDirectoryName(JsonWorkspaceStore.DefaultPath)!, "discarded");

    public string Folder => folder;

    private DateTime Now => (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    public Task SaveAsync(Repository repository, DiscardRecord record, int keepDays) => Task.Run(() =>
    {
        var entry = Path.Combine(folder,
            $"{Now.ToString(Stamp, CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}");
        foreach (var path in record.Paths)
        {
            if (path.Content != null) Write(Path.Combine(entry, "files", path.Path), path.Content);
            if (path.IndexContent != null) Write(Path.Combine(entry, "staged", path.Path), path.IndexContent);
        }
        var about = new JsonObject
        {
            ["Repository"] = repository.RootPath,
            ["Paths"] = new JsonArray(record.Paths.Select(path => (JsonNode)new JsonObject
            {
                ["Path"] = path.Path,
                ["LinkTarget"] = path.LinkTarget
            }).ToArray())
        };
        Write(Path.Combine(entry, "record.json"),
            Encoding.UTF8.GetBytes(about.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
        Purge(keepDays);
    });

    // Removes copies older than the number of days. Only folders this store named are touched.
    public void Purge(int keepDays)
    {
        if (!Directory.Exists(folder)) return;
        var oldest = Now.AddDays(-keepDays);
        foreach (var entry in Directory.GetDirectories(folder))
        {
            var name = Path.GetFileName(entry);
            if (name.Length != Stamp.Length + 33 || !DateTime.TryParseExact(name[..Stamp.Length], Stamp,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var saved) || saved >= oldest)
                continue;
            try
            {
                Directory.Delete(entry, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Tried again next time.
            }
        }
    }

    private static void Write(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }
}
