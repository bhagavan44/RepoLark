using System.Text;
using System.Text.Json;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

public sealed partial class OperationLog
{
    private const string Mark = ".running";

    // Fails while another run holds it. The system lets go of it when that run ends in any way.
    private FileStream Hold(string run, FileMode mode) => new(Path.Combine(_folder, run + Mark), mode, FileAccess.ReadWrite,
        FileShare.None, 1, FileOptions.DeleteOnClose);

    private bool IsOver(string run)
    {
        try
        {
            Hold(run, FileMode.Open).Dispose();
            return true;
        }
        catch (FileNotFoundException)
        {
            return true; // It closed in order, or it was an earlier version.
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            return false;
        }
    }

    // Gives what earlier runs left open its last line, and returns the kinds that had begun. Nothing is done again.
    private IReadOnlyList<OperationKind> CloseInterrupted(out bool others)
    {
        others = false;
        if (!Directory.Exists(_folder)) return [];
        var open = new Dictionary<(string Run, long Operation), (int Repository, OperationKind Kind, bool Began)>();
        for (var age = _files - 1; age >= 0; age--)
        {
            if (!File.Exists(Name(age))) continue;
            using var file = new FileStream(Name(age), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var lines = new StreamReader(file, Encoding.UTF8);
            while (lines.ReadLine() is { } line)
            {
                if (Entry(line) is not { } entry) continue;
                if (entry.State is nameof(OperationState.Queued) or nameof(OperationState.Running))
                    open[(entry.Run, entry.Operation)] = (entry.Repository, entry.Kind, entry.State == nameof(OperationState.Running));
                else open.Remove((entry.Run, entry.Operation));
            }
        }
        var over = open.Keys.Select(key => key.Run).Distinct().Where(IsOver).ToHashSet();
        // The others that crashed had nothing under way.
        foreach (var mark in Directory.GetFiles(_folder, "*" + Mark))
            if (Path.GetFileNameWithoutExtension(mark) is var run && IsRun(run) && !IsOver(run)) others = true;
        var found = open.Where(pair => over.Contains(pair.Key.Run)).ToArray();
        foreach (var ((run, operation), (repository, kind, _)) in found)
            Append(Line(run, operation, repository, kind, nameof(Interrupted)));
        return found.Where(pair => pair.Value.Began).Select(pair => pair.Value.Kind).ToArray();
    }

    private static bool IsRun(string? name) => name is { Length: 8 } && name.All(char.IsAsciiHexDigitLower);

    // Null for a line that is not whole, or not one that RepoLark writes.
    private static (string Run, long Operation, int Repository, OperationKind Kind, string State)? Entry(string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line);
            var entry = json.RootElement;
            var run = entry.GetProperty("run").GetString();
            // It becomes the name of a file.
            return !IsRun(run) ? null : (run!, entry.GetProperty("operation").GetInt64(),
                entry.GetProperty("repository").GetInt32(), Enum.Parse<OperationKind>(entry.GetProperty("kind").GetString()!),
                entry.GetProperty("state").GetString()!);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or ArgumentException or OverflowException)
        {
            return null;
        }
    }
}
