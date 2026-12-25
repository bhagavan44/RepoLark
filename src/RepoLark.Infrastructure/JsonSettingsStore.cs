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

    private const long ImportLimit = 1024 * 1024;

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

    // Reads a file written by ExportAsync. The whole file is checked first, so a bad one changes nothing.
    // Values the file does not mention stay as they are.
    public static Task<AppSettings> ImportAsync(string file, AppSettings current) => Task.Run(() =>
    {
        if (new FileInfo(file).Length > ImportLimit) throw new InvalidDataException("The file is too large to hold settings.");
        JsonObject? values = null;
        try
        {
            values = JsonNode.Parse(File.ReadAllText(file), documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject;
        }
        catch (JsonException)
        {
        }
        if (values == null) throw new InvalidDataException("The file is not a JSON object.");
        var known = new JsonObject();
        Set(known, current);
        var found = values.Select(pair => pair.Key).Where(known.ContainsKey).ToArray();
        if (found.Length == 0) throw new InvalidDataException("The file holds no RepoLark settings.");
        foreach (var key in found) known[key] = values[key]?.DeepClone();
        var imported = Parse(known) with { GitPath = current.GitPath, CloneFolder = current.CloneFolder,
            AskToReplaceCommits = current.AskToReplaceCommits, Workflows = current.Workflows,
            NotNeeded = current.NotNeeded, Accounts = current.Accounts };
        var written = new JsonObject();
        Set(written, imported);
        // A value that did not survive reading is one this version cannot use.
        if (found.FirstOrDefault(key => !JsonNode.DeepEquals(written[key], known[key])) is { } bad)
            throw new InvalidDataException($"{bad} has a value RepoLark cannot use.");
        return imported;
    });

    // Reads the file again at each save, so what another version or a text editor added stays.
    private static void Write(string file, AppSettings settings)
    {
        var values = File.Exists(file) ? Read(file) : new();
        ApplyLocal(values, settings);
        JsonFile.Replace(file, Encoding.UTF8.GetBytes(values.ToJsonString(Indented)));
    }

    internal static void ApplyLocal(JsonObject values, AppSettings settings)
    {
        Set(values, settings);
        // Only here: exports and imports never carry a program to run, a folder on this computer, or leave to
        // overwrite work on a remote.
        values[nameof(AppSettings.AskToReplaceCommits)] = settings.AskToReplaceCommits;
        values[nameof(AppSettings.Workflows)] = new JsonArray(settings.Workflows.Select(assigned => (JsonNode)new JsonObject
            { ["Repository"] = assigned.Repository, ["Workflow"] = assigned.Workflow }).ToArray());
        values[nameof(AppSettings.NotNeeded)] = new JsonArray(settings.NotNeeded.Select(entry => (JsonNode)new JsonObject
            { ["Repository"] = entry.Repository, ["Commit"] = entry.Commit }).ToArray());
        values[nameof(AppSettings.Accounts)] = new JsonArray(settings.Accounts.Select(account => (JsonNode)new JsonObject
            { ["Type"] = account.Type.ToString(), ["Host"] = account.Host, ["Login"] = account.Login }).ToArray());
        values[nameof(AppSettings.GitPath)] = settings.GitPath;
        values[nameof(AppSettings.CloneFolder)] = settings.CloneFolder;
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

    internal static AppSettings Parse(JsonObject values)
    {
        var defaults = new AppSettings();
        return new()
        {
            Theme = Choice(values, nameof(AppSettings.Theme), defaults.Theme),
            FilesAsTree = Flag(values, nameof(AppSettings.FilesAsTree), defaults.FilesAsTree),
            SidebarCollapsed = Flag(values, nameof(AppSettings.SidebarCollapsed), defaults.SidebarCollapsed),
            Startup = Choice(values, nameof(AppSettings.Startup), defaults.Startup),
            InterfaceSize = Number(values, nameof(AppSettings.InterfaceSize), AppSettings.InterfaceSizes, defaults.InterfaceSize),
            CodeTextSize = Number(values, nameof(AppSettings.CodeTextSize), AppSettings.CodeTextSizes, defaults.CodeTextSize),
            TabWidth = Number(values, nameof(AppSettings.TabWidth), AppSettings.TabWidths, defaults.TabWidth),
            WrapLines = Flag(values, nameof(AppSettings.WrapLines), defaults.WrapLines),
            ShowSpaces = Flag(values, nameof(AppSettings.ShowSpaces), defaults.ShowSpaces),
            HideSpacingChanges = Flag(values, nameof(AppSettings.HideSpacingChanges), defaults.HideSpacingChanges),
            SplitDiffs = Flag(values, nameof(AppSettings.SplitDiffs), defaults.SplitDiffs),
            KeepDiscardedDays = Number(values, nameof(AppSettings.KeepDiscardedDays), AppSettings.DiscardDays, defaults.KeepDiscardedDays),
            AskBeforeDiscarding = Flag(values, nameof(AppSettings.AskBeforeDiscarding), defaults.AskBeforeDiscarding),
            CommitTitles = Choice(values, nameof(AppSettings.CommitTitles), defaults.CommitTitles),
            Hosts = Hosts(values),
            Accounts = Accounts(values),
            WhenDiverged = Choice(values, nameof(AppSettings.WhenDiverged), defaults.WhenDiverged),
            AskToReplaceCommits = Flag(values, nameof(AppSettings.AskToReplaceCommits), defaults.AskToReplaceCommits),
            PruneOnFetch = Flag(values, nameof(AppSettings.PruneOnFetch), defaults.PruneOnFetch),
            Workflows = Assignments(values),
            NotNeeded = NotNeeded(values),
            GitPath = FullPath(values, nameof(AppSettings.GitPath)),
            CloneFolder = FullPath(values, nameof(AppSettings.CloneFolder))
        };
    }

    private static string? FullPath(JsonObject values, string name) =>
        values[name] is JsonValue value && value.TryGetValue(out string? path) && Path.IsPathFullyQualified(path) ? path : null;

    private static void Set(JsonObject values, AppSettings settings)
    {
        values[nameof(AppSettings.Theme)] = settings.Theme.ToString();
        values[nameof(AppSettings.FilesAsTree)] = settings.FilesAsTree;
        values[nameof(AppSettings.SidebarCollapsed)] = settings.SidebarCollapsed;
        values[nameof(AppSettings.Startup)] = settings.Startup.ToString();
        values[nameof(AppSettings.InterfaceSize)] = settings.InterfaceSize;
        values[nameof(AppSettings.CodeTextSize)] = settings.CodeTextSize;
        values[nameof(AppSettings.TabWidth)] = settings.TabWidth;
        values[nameof(AppSettings.WrapLines)] = settings.WrapLines;
        values[nameof(AppSettings.ShowSpaces)] = settings.ShowSpaces;
        values[nameof(AppSettings.HideSpacingChanges)] = settings.HideSpacingChanges;
        values[nameof(AppSettings.SplitDiffs)] = settings.SplitDiffs;
        values[nameof(AppSettings.PruneOnFetch)] = settings.PruneOnFetch;
        values[nameof(AppSettings.WhenDiverged)] = settings.WhenDiverged.ToString();
        values[nameof(AppSettings.KeepDiscardedDays)] = settings.KeepDiscardedDays;
        values[nameof(AppSettings.AskBeforeDiscarding)] = settings.AskBeforeDiscarding;
        values[nameof(AppSettings.CommitTitles)] = settings.CommitTitles.ToString();
        values[nameof(AppSettings.Hosts)] = new JsonArray(settings.Hosts.Select(host =>
            (JsonNode)new JsonObject { ["Address"] = host.Address, ["Type"] = host.Type?.ToString() }).ToArray());
    }

    // An entry without a usable address is left out, and an unknown type is still to be chosen.
    private static HostList Hosts(JsonObject values) => new(
        (values[nameof(AppSettings.Hosts)] as JsonArray ?? []).OfType<JsonObject>()
            .Select(entry => entry["Address"] is JsonValue value && value.TryGetValue(out string? address)
                ? new HostSetting(address, entry["Type"] is JsonValue type && type.TryGetValue(out string? name)
                    && Enum.GetNames<HostType>().Contains(name) ? Enum.Parse<HostType>(name) : null)
                : null)
            .OfType<HostSetting>()
            .Where(host => RemoteHost.FromAddress(host.Address) == host.Address)
            .DistinctBy(host => host.Address));

    // An entry that is not complete is left out. A host has one account.
    private static HostAccountList Accounts(JsonObject values) => new(
        (values[nameof(AppSettings.Accounts)] as JsonArray ?? []).OfType<JsonObject>()
            .Select(entry => entry["Host"] is JsonValue host && host.TryGetValue(out string? address)
                && (RemoteHost.FromAddress(address) == address || HostedRepository.IsAzureAccount(address)) && entry["Login"] is JsonValue name && name.TryGetValue(out string? login) && login.Length > 0
                && entry["Type"] is JsonValue kind && kind.TryGetValue(out string? type) && Enum.GetNames<HostType>().Contains(type)
                    && HostedRepository.IsAzureAccount(address) == (type == nameof(HostType.AzureDevOps))
                    ? new HostAccount(Enum.Parse<HostType>(type), address, login) : null)
            .OfType<HostAccount>()
            .DistinctBy(account => account.Host));

    // An entry without a full folder path and a workflow is left out. A repository follows one workflow.
    private static WorkflowAssignments Assignments(JsonObject values) => new(
        (values[nameof(AppSettings.Workflows)] as JsonArray ?? []).OfType<JsonObject>()
            .Select(entry => FullPath(entry, "Repository") is { } repository && entry["Workflow"] is JsonValue value
                && value.TryGetValue(out string? workflow) && workflow.Length > 0
                    ? new AssignedWorkflow(repository, workflow) : null)
            .OfType<AssignedWorkflow>()
            .DistinctBy(assigned => assigned.Repository));

    // An entry without a full folder path and a commit id is left out.
    private static NotNeededCommits NotNeeded(JsonObject values) => new(
        (values[nameof(AppSettings.NotNeeded)] as JsonArray ?? []).OfType<JsonObject>()
            .Select(entry => FullPath(entry, "Repository") is { } repository && entry["Commit"] is JsonValue value
                && value.TryGetValue(out string? commit) && commit.Length is 40 or 64 && commit.All(char.IsAsciiHexDigit)
                    ? new NotNeededCommit(repository, commit) : null)
            .OfType<NotNeededCommit>()
            .Distinct());

    // Names only: Enum.TryParse would also accept numbers.
    private static T Choice<T>(JsonObject values, string key, T fallback) where T : struct, Enum =>
        values[key] is JsonValue value && value.TryGetValue(out string? name) && Enum.GetNames<T>().Contains(name)
            ? Enum.Parse<T>(name)
            : fallback;

    private static int Number(JsonObject values, string key, IReadOnlyList<int> allowed, int fallback) =>
        values[key] is JsonValue value && value.TryGetValue(out int number) && allowed.Contains(number) ? number : fallback;

    private static bool Flag(JsonObject values, string key, bool fallback) =>
        values[key] is JsonValue value && value.TryGetValue(out bool flag) ? flag : fallback;
}
