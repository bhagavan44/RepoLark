using System.Collections.ObjectModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// One line of the settings screen.
internal abstract partial class SettingRow(string label, string? help = null) : ObservableObject
{
    public string Label { get; } = label;
    public string? Help { get; } = help;
    public virtual bool IsChanged => false;
    public string ResetName => $"Reset {Label}";

    public virtual bool Matches(string query) => Contains(Label, query) || Contains(Help, query);

    public static bool Contains(string? text, string query) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

    public virtual void Refresh()
    {
    }
}

// One of a few values, as a segmented control or a drop-down.
internal sealed partial class ChoiceRow(AppState state, string label, IReadOnlyList<string> options,
    Func<AppSettings, int> read, Func<AppSettings, int, AppSettings> write) : SettingRow(label)
{
    public IReadOnlyList<string> Options { get; } = options;
    public bool IsDropDown { get; init; }
    public bool IsSegmented => !IsDropDown;

    public int Selected
    {
        get => read(state.Settings);
        // A control reports no selection while its items are being set.
        set
        {
            if (value >= 0) state.Settings = write(state.Settings, value);
        }
    }

    public override bool IsChanged => read(state.Settings) != read(new());

    // The choices are searched too: they say what the setting does.
    public override bool Matches(string query) => base.Matches(query) || Options.Any(option => Contains(option, query));

    [RelayCommand]
    private void Reset() => Selected = read(new());

    public override void Refresh()
    {
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(IsChanged));
    }
}

// A line with something to do: a trusted repository, or an action on the settings.
internal sealed class ActionRow(string label, string? help, string button, Func<Task> run) : SettingRow(label, help)
{
    public string Button { get; } = button;
    public string ButtonName => $"{Button}, {Label}";
    public IAsyncRelayCommand Run { get; } = new AsyncRelayCommand(run);
}

// A line that only says something, such as a shortcut.
internal sealed class TextRow(string label, string value = "", string? help = null) : SettingRow(label, help)
{
    public string Value { get; } = value;
}

internal sealed record SettingGroup(string Name, IReadOnlyList<SettingRow> Rows, string? Help = null);

internal sealed record SettingSection(string Name, Func<IReadOnlyList<SettingGroup>> Groups)
{
    public override string ToString() => Name;
}

internal sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppState _state;
    private readonly ShellViewModel _shell;
    private readonly Dictionary<string, IReadOnlyList<SettingGroup>> _fixed = [];
    private Action? _undo;

    public SettingsViewModel(ShellViewModel shell, bool mac)
    {
        _shell = shell;
        _state = shell.State;
        var command = mac ? "⌘" : "Ctrl ";
        _fixed["General"] =
        [
            new("Startup",
            [
                new ChoiceRow(_state, "When RepoLark opens", ["Restore my tabs", "All repositories"],
                    s => (int)s.Startup, (s, i) => s with { Startup = (StartupView)i })
            ])
        ];
        _fixed["Appearance"] =
        [
            new("Interface",
            [
                new ChoiceRow(_state, "Theme", ["System", "Light", "Dark"],
                    s => (int)s.Theme, (s, i) => s with { Theme = (ThemePreference)i }),
                Size("Interface size", AppSettings.InterfaceSizes, "%", s => s.InterfaceSize, (s, v) => s with { InterfaceSize = v })
            ]),
            new("Code and diffs",
            [
                Size("Code text size", AppSettings.CodeTextSizes, "", s => s.CodeTextSize, (s, v) => s with { CodeTextSize = v }),
                new ChoiceRow(_state, "Tab width", AppSettings.TabWidths.Select(w => w.ToString()).ToArray(),
                    s => AppSettings.TabWidths.ToList().IndexOf(s.TabWidth),
                    (s, i) => s with { TabWidth = AppSettings.TabWidths[i] })
            ])
        ];
        _fixed["Shortcuts"] =
        [
            new("Anywhere",
            [
                new TextRow("Search repos, branches and commits", command + "K"),
                new TextRow("Open settings", command + ","),
                new TextRow("Next tab", "Ctrl Tab"),
                new TextRow("Previous tab", "Ctrl Shift Tab"),
                new TextRow("Close tab", command + "W")
            ]),
            new("In a repository",
            [
                new TextRow("Commit", command + "Enter"),
                new TextRow("Refresh", "F5")
            ])
        ];
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0];
        _fixed["About"] =
        [
            new("RepoLark", [new TextRow($"Version {version}")]),
            new("Your settings",
            [
                new ActionRow("Export settings", "Leaves out trusted repositories.", "Export", ExportAsync),
                new ActionRow("Import settings", "Never adds trust.", "Import", ImportAsync),
                new ActionRow("Restore all settings", "Keeps your trusted repositories.", "Restore", RestoreAsync)
            ])
        ];
        Sections = new[] { "General", "Appearance", "Safety", "Shortcuts", "About" }
            .Select(name => new SettingSection(name, () => name == "Safety" ? Trusted() : _fixed[name])).ToArray();
        Section = Sections[0];
        _state.SettingsChanged += () =>
        {
            foreach (var row in _fixed.Values.SelectMany(groups => groups).SelectMany(group => group.Rows)) row.Refresh();
            OnPropertyChanged(nameof(Preview));
        };
        _state.Repositories.CollectionChanged += (_, _) => ShowGroups();
    }

    // Set by the window, which owns the file pickers. Null when the user cancels.
    public Func<Task<string?>> PickExport { get; set; } = () => Task.FromResult<string?>(null);
    public Func<Task<string?>> PickImport { get; set; } = () => Task.FromResult<string?>(null);

    public IReadOnlyList<SettingSection> Sections { get; }
    public ObservableCollection<SettingGroup> Groups { get; } = [];

    [ObservableProperty]
    public partial SettingSection? Section { get; set; }

    [ObservableProperty]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    [ObservableProperty]
    public partial string? Empty { get; private set; }

    [ObservableProperty]
    public partial bool ShowsPreview { get; private set; }

    [ObservableProperty]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    public partial bool CanUndo { get; private set; }

    // A few lines of code with a tab, drawn with the chosen size and width.
    public IReadOnlyList<DiffRow> Preview => DiffLine.Parse(
            "@@ -1,4 +1,4 @@\n if (session.IsValid)\n {\n-\treturn session;\n+\treturn session.Refresh();\n }\n", default)
        .Skip(1).Select(line => new DiffRow(line, _state.Settings.TabWidth)).ToArray();

    partial void OnSectionChanged(SettingSection? value)
    {
        if (value == null) return;
        Query = "";
        ShowGroups();
    }

    partial void OnQueryChanged(string? value) => ShowGroups();

    private void ShowGroups()
    {
        if (Sections == null || Section == null) return;
        var query = Query?.Trim() ?? "";
        var found = query.Length == 0
            ? Section.Groups()
            : Sections.SelectMany(section => section.Groups().Select(group => new SettingGroup($"{section.Name}: {group.Name}",
                SettingRow.Contains(section.Name, query) || SettingRow.Contains(group.Name, query)
                    ? group.Rows : group.Rows.Where(row => row.Matches(query)).ToArray())))
                .Where(group => group.Rows.Count > 0).ToArray();
        Groups.Clear();
        foreach (var group in found) Groups.Add(group);
        Title = query.Length == 0 ? Section.Name : "Search results";
        Empty = found.Count == 0 ? $"No setting matches “{query}”." : null;
        ShowsPreview = query.Length == 0 && Section.Name == "Appearance";
    }

    private static ChoiceRow Choice(AppState state, string label, IReadOnlyList<string> options,
        Func<AppSettings, int> read, Func<AppSettings, int, AppSettings> write) => new(state, label, options, read, write) { IsDropDown = true };

    private ChoiceRow Size(string label, IReadOnlyList<int> sizes, string unit,
        Func<AppSettings, int> read, Func<AppSettings, int, AppSettings> write) =>
        Choice(_state, label, sizes.Select(size => $"{size}{unit}").ToArray(),
            s => sizes.ToList().IndexOf(read(s)), (s, i) => write(s, sizes[i]));

    private IReadOnlyList<SettingGroup> Trusted()
    {
        SettingRow[] rows = _state.Repositories.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(SettingRow (item) => new ActionRow(item.Name, item.Path, "Stop trusting", () => StopTrusting(item)))
            .ToArray();
        return
        [
            new("Trusted repositories",
                rows.Length > 0 ? rows : [new TextRow("No trusted repositories")],
                "Git hooks and settings in these places can run programs on your computer.")
        ];
    }

    private Task StopTrusting(RepositoryItem item)
    {
        var tab = _shell.Tabs.OfType<RepositoryTab>().FirstOrDefault(t => t.Item == item);
        var index = tab == null ? -1 : _shell.Tabs.IndexOf(tab);
        _shell.Forget(item);
        Offer($"Stopped trusting {item.Name}", () =>
        {
            _state.Restore(item);
            if (index > 0) _shell.Reopen(item, index);
        });
        return Task.CompletedTask;
    }

    private Task RestoreAsync()
    {
        Replace(new(), "Restored all settings");
        return Task.CompletedTask;
    }

    private async Task ExportAsync()
    {
        if (await PickExport() is not { } file) return;
        try
        {
            await JsonSettingsStore.ExportAsync(file, _state.Settings);
            Say("Saved your settings to a file");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say("Cannot write that file. Nothing was exported.");
        }
    }

    private async Task ImportAsync()
    {
        if (await PickImport() is not { } file) return;
        try
        {
            Replace(await JsonSettingsStore.ImportAsync(file, _state.Settings), "Imported settings");
        }
        catch (InvalidDataException ex)
        {
            Say($"{ex.Message} Nothing was changed.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say("Cannot read that file. Nothing was changed.");
        }
    }

    private void Replace(AppSettings settings, string message)
    {
        var before = _state.Settings;
        _state.Settings = settings;
        Offer(message, () => _state.Settings = before);
    }

    private void Say(string message)
    {
        _undo = null;
        CanUndo = false;
        Message = message;
    }

    private void Offer(string message, Action undo)
    {
        Say(message);
        _undo = undo;
        CanUndo = true;
    }

    [RelayCommand]
    private void Undo()
    {
        var undo = _undo;
        Dismiss();
        undo?.Invoke();
    }

    [RelayCommand]
    private void Dismiss()
    {
        _undo = null;
        CanUndo = false;
        Message = null;
    }

    [RelayCommand]
    private void ClearQuery() => Query = "";
}
