using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// workflows.json, and the files a team passes around, which have the same shape. They hold workflows only:
// which repository follows which is in the user's settings.
public sealed class JsonWorkflowStore(string path) : IWorkflowStore
{
    private const int Version = 1;
    private const long SizeLimit = 1024 * 1024;

    // Relaxed, so that a name is written as typed. These files are never put inside a page.
    private static readonly JsonSerializerOptions Indented =
        new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly SemaphoreSlim _writing = new(1, 1);
    private int _latest;
    // What the file held, which can include a workflow that was edited by hand into something unusable.
    private IReadOnlyList<Workflow> _loaded = [];
    // There are workflows, but they could not be read, so there is nothing yet that may take their place.
    private bool _unread;

    public static string DefaultPath =>
        Path.Combine(Path.GetDirectoryName(JsonWorkspaceStore.DefaultPath)!, "workflows.json");

    // A file that cannot be read in full is copied aside before a save can replace it. A workflow whose
    // values are wrong but readable is kept, so the setup screen can show what to fix.
    public IReadOnlyList<Workflow> Load()
    {
        if (!File.Exists(path)) return [];
        var workflows = new List<Workflow>();
        var whole = true;
        try
        {
            foreach (var (entry, number) in Entries(ReadText(path)).Select((entry, i) => (entry, i + 1)))
            {
                try
                {
                    workflows.Add(Parse(entry, number));
                }
                catch (InvalidDataException)
                {
                    whole = false;
                }
            }
        }
        catch (InvalidDataException)
        {
            whole = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _unread = true;
            return [];
        }
        _unread = false;
        if (!whole) JsonFile.KeepDamaged(path);
        return _loaded = workflows;
    }

    public Task SaveAsync(IReadOnlyList<Workflow> workflows)
    {
        if (WorkflowRules.CheckAll(workflows, _loaded) is { } problem) throw new InvalidDataException(problem);
        if (_unread) return Task.FromException(new IOException("The saved workflows could not be read, so they were left as they are."));
        var copy = workflows.ToArray();
        var request = Interlocked.Increment(ref _latest);
        return Task.Run(async () =>
        {
            await _writing.WaitAsync();
            try
            {
                if (request != Volatile.Read(ref _latest)) return; // Newer workflows are waiting to be written.
                Write(path, copy);
            }
            finally
            {
                _writing.Release();
            }
        });
    }

    // A file to give to someone else. It has no repository names, folders or anything to sign in with.
    public static Task ExportAsync(string file, IReadOnlyList<Workflow> workflows) =>
        Task.Run(() => Write(file, workflows));

    // Reads a file someone else wrote. It is data only. The whole file is checked before anything is returned,
    // and the message says what is wrong with it.
    public static Task<IReadOnlyList<Workflow>> ImportAsync(string file) => Task.Run<IReadOnlyList<Workflow>>(() =>
    {
        var workflows = Entries(ReadText(file)).Select((entry, i) => Parse(entry, i + 1)).ToArray();
        if (workflows.Length == 0) throw new InvalidDataException("The file holds no workflows.");
        return WorkflowRules.CheckAll(workflows) is { } problem ? throw new InvalidDataException(problem) : workflows;
    });

    private static string ReadText(string file)
    {
        if (new FileInfo(file).Length > SizeLimit) throw new InvalidDataException("The file is too large to hold workflows.");
        return File.ReadAllText(file);
    }

    private static JsonArray Entries(string text)
    {
        JsonObject? values = null;
        try
        {
            values = JsonNode.Parse(text, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject;
        }
        catch (JsonException)
        {
        }
        if (values == null) throw new InvalidDataException("The file is not a JSON object.");
        if (values["version"] is not JsonValue value || !value.TryGetValue(out int version))
            throw new InvalidDataException("The file has no version number, so it is not a workflow file.");
        if (version != Version)
            throw new InvalidDataException($"The file is version {version}. This RepoLark reads version {Version}.");
        return values["workflows"] as JsonArray ?? throw new InvalidDataException("The file has no list of workflows.");
    }

    private static Workflow Parse(JsonNode? node, int number)
    {
        var where = $"Workflow {number}";
        var values = node as JsonObject ?? throw new InvalidDataException($"{where} is not an object.");
        var name = Text(values, "name", where);
        where = $"{where} ({name})";
        var stages = values["stages"] as JsonArray ?? throw new InvalidDataException($"{where} has no list of stages.");
        var release = values["release"] as JsonObject ?? throw new InvalidDataException($"{where} has no release settings.");
        return new(Text(values, "id", where), name, stages.Select((stage, i) =>
        {
            var at = $"{where}, stage {i + 1}";
            var entry = stage as JsonObject ?? throw new InvalidDataException($"{at} is not an object.");
            return new Stage(Text(entry, "id", at), Text(entry, "branch", at),
                entry["flagAfterDays"] is JsonValue days && days.TryGetValue(out int count)
                    ? count : throw new InvalidDataException($"{at} needs a whole number for flagAfterDays."));
        }).ToArray())
        {
            MoveBy = Choice<MoveBy>(values, "moveBy", where),
            CommitTitles = Choice<CommitTitles>(values, "commitTitles", where),
            Release = new(release["enabled"] is JsonValue on && on.TryGetValue(out bool enabled)
                    ? enabled : throw new InvalidDataException($"{where} needs true or false for release.enabled."),
                Text(release, "tagFormat", where))
        };
    }

    private static string Text(JsonObject values, string key, string where) =>
        values[key] is JsonValue value && value.TryGetValue(out string? text)
            ? text : throw new InvalidDataException($"{where} needs text for {key}.");

    // Written as "reviewRequest" and "conventional".
    private static T Choice<T>(JsonObject values, string key, string where) where T : struct, Enum
    {
        var text = Text(values, key, where);
        foreach (var value in Enum.GetValues<T>())
            if (Word(value) == text) return value;
        throw new InvalidDataException(
            $"{where} has {text} for {key}. It can be {string.Join(" or ", Enum.GetValues<T>().Select(Word))}.");
    }

    private static string Word<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static void Write(string file, IReadOnlyList<Workflow> workflows)
    {
        var root = new JsonObject
        {
            ["version"] = Version,
            ["workflows"] = new JsonArray(workflows.Select(workflow => (JsonNode)new JsonObject
            {
                ["id"] = workflow.Id,
                ["name"] = workflow.Name,
                ["stages"] = new JsonArray(workflow.Stages.Select(stage => (JsonNode)new JsonObject
                {
                    ["id"] = stage.Id,
                    ["branch"] = stage.Branch,
                    ["flagAfterDays"] = stage.FlagAfterDays
                }).ToArray()),
                ["moveBy"] = Word(workflow.MoveBy),
                ["commitTitles"] = Word(workflow.CommitTitles),
                ["release"] = new JsonObject
                {
                    ["enabled"] = workflow.Release.Enabled,
                    ["tagFormat"] = workflow.Release.TagFormat
                }
            }).ToArray())
        };
        JsonFile.Replace(file, Encoding.UTF8.GetBytes(root.ToJsonString(Indented)));
    }
}
