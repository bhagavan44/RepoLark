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

// An on/off switch whose value lives outside the settings file.
internal sealed partial class SwitchRow(string label, string? help, Func<bool, Task> write) : SettingRow(label, help)
{
    private bool _on;

    public bool On
    {
        get => _on;
        set
        {
            if (SetProperty(ref _on, value)) _ = write(value);
        }
    }

    // Shows what was read without writing it back.
    public void Show(bool on) => SetProperty(ref _on, on, nameof(On));
}

// An on/off setting that is kept in the settings file.
internal sealed partial class FlagRow(AppState state, string label, Func<AppSettings, bool> read,
    Func<AppSettings, bool, AppSettings> write) : SettingRow(label)
{
    public bool On
    {
        get => read(state.Settings);
        set => state.Settings = write(state.Settings, value);
    }

    public override bool IsChanged => On != read(new());

    [RelayCommand]
    private void Reset() => On = read(new());

    public override void Refresh()
    {
        OnPropertyChanged(nameof(On));
        OnPropertyChanged(nameof(IsChanged));
    }
}

// A line of text that is saved when the user leaves it or presses Enter.
internal sealed partial class InputRow(string label, Func<Task> save) : SettingRow(label)
{
    [ObservableProperty]
    public partial string Value { get; set; } = "";

    // What is saved now, so leaving an untouched box writes nothing.
    public string Saved { get; private set; } = "";

    public void Show(string value) => Value = Saved = value;

    [RelayCommand]
    private Task Commit() => Value.Trim() == Saved ? Task.CompletedTask : save();
}

// The form for a new folder identity. It appears once a folder is chosen.
internal sealed partial class IdentityFormRow(Func<IdentityFormRow, Task> add) : SettingRow("Add identity")
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    public partial string? Folder { get; set; }

    public bool IsOpen => Folder != null;

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Email { get; set; } = "";

    public Func<Task<string?>> Pick { get; set; } = () => Task.FromResult<string?>(null);

    [RelayCommand]
    private async Task Choose() => Folder = await Pick() ?? Folder;

    [RelayCommand]
    private Task Add() => add(this);

    [RelayCommand]
    private void Cancel() => (Folder, Name, Email) = (null, "", "");
}

// A host: its type, how many repositories use it, and Remove when the user added it.
internal sealed class HostRow(string address, int repositories, HostType? type, Action<HostType?> choose, Action? remove,
    Func<Task>? check)
    : SettingRow(address, repositories == 1 ? "1 repository" : $"{repositories:N0} repositories")
{
    private static readonly HostType[] Types = Enum.GetValues<HostType>();

    public IReadOnlyList<string> Options { get; } = Types.Select(RemoteHost.Name).ToArray();
    public string TypeName => $"Type of {Label}";
    public string RemoveName => $"Remove {Label}";
    public bool CanRemove => remove != null;
    // Only a host that a repository uses can be checked.
    public bool CanCheck => check != null;
    public string CheckName => $"Check sign-in to {Label}";
    public IAsyncRelayCommand Check { get; } = new AsyncRelayCommand(() => check?.Invoke() ?? Task.CompletedTask);
    public IRelayCommand Remove { get; } = new RelayCommand(() => remove?.Invoke());

    public int Selected
    {
        get => type is { } chosen ? Array.IndexOf(Types, chosen) : -1;
        set
        {
            if (value >= 0 && value != Selected) choose(Types[value]);
        }
    }
}

internal sealed partial class AddHostRow(Func<string, bool> add) : SettingRow("Add host")
{
    [ObservableProperty]
    public partial string Address { get; set; } = "";

    [RelayCommand]
    private void Add()
    {
        if (add(Address)) Address = "";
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
    private readonly ChoiceRow _startup;
    private readonly SettingGroup _discarding;
    private readonly SettingGroup _pushing;
    private readonly HostAccounts _accounts;
    private readonly Dictionary<string, AccountRow> _accountRows = [];
    private Action? _undo;

    public SettingsViewModel(ShellViewModel shell, bool mac, HostAccounts accounts)
    {
        _shell = shell;
        _state = shell.State;
        _accounts = accounts;
        var command = mac ? "⌘" : "Ctrl ";
        _startup = new ChoiceRow(_state, "When RepoLark opens", ["Restore my tabs", "All repositories"],
            s => (int)s.Startup, (s, i) => s with { Startup = (StartupView)i });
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
                    (s, i) => s with { TabWidth = AppSettings.TabWidths[i] }),
                new FlagRow(_state, "Wrap long lines", s => s.WrapLines, (s, v) => s with { WrapLines = v }),
                new FlagRow(_state, "Show spaces and tabs", s => s.ShowSpaces, (s, v) => s with { ShowSpaces = v }),
                new FlagRow(_state, "Hide changes that only affect spacing", s => s.HideSpacingChanges,
                    (s, v) => s with { HideSpacingChanges = v })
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
                new ActionRow("Export settings", "Leaves out trusted repositories, identities and the Git program.", "Export", ExportAsync),
                new ActionRow("Import settings", "Never adds trust.", "Import", ImportAsync),
                new ActionRow("Restore all settings", "Keeps your hosts, accounts, Git identities and trusted repositories.", "Restore", RestoreAsync)
            ])
        ];
        _discarding = new("Discarding",
        [
            new ChoiceRow(_state, "Keep discarded work for", ["1 day", "7 days", "30 days"],
                s => AppSettings.DiscardDays.ToList().IndexOf(s.KeepDiscardedDays),
                (s, i) => s with { KeepDiscardedDays = AppSettings.DiscardDays[i] }),
            new FlagRow(_state, "Also ask before discarding", s => s.AskBeforeDiscarding,
                (s, v) => s with { AskBeforeDiscarding = v })
        ], "A copy is saved on this computer before anything is discarded.");
        _pushing = new("Pushing",
        [
            new ChoiceRow(_state, "Allow replacing commits on the remote", ["Never", "Ask each time"],
                s => s.AskToReplaceCommits ? 1 : 0, (s, i) => s with { AskToReplaceCommits = i == 1 })
        ], "Never on the default branch. RepoLark lists the commits before it replaces them.");
        CreateGitRows();
        _addHost = new(AddHost);
        Sections = new[] { "General", "Appearance", "Git", "Hosts", "Safety", "Shortcuts", "About" }
            .Select(name => new SettingSection(name, () => name switch
            {
                "General" => GeneralGroups(),
                "Git" => GitGroups(),
                "Hosts" => HostGroups(),
                "Safety" => [.. Trusted(), _discarding, _pushing],
                _ => _fixed[name]
            })).ToArray();
        Section = Sections[0];
        var hosts = _state.Settings.Hosts;
        var cloneFolder = _state.Settings.CloneFolder;
        _state.Folders.CollectionChanged += (_, _) => ShowGroups();
        _state.SettingsChanged += () =>
        {
            if (!hosts.Equals(_state.Settings.Hosts))
            {
                hosts = _state.Settings.Hosts;
                ShowGroups();
            }
            foreach (var row in _fixed.Values.SelectMany(groups => groups).Append(_discarding).Append(_pushing).SelectMany(group => group.Rows)
                         .Append(_startup)) row.Refresh();
            if (cloneFolder != _state.Settings.CloneFolder)
            {
                cloneFolder = _state.Settings.CloneFolder;
                ShowGroups();
            }
            OnPropertyChanged(nameof(Preview));
        };
        _state.Repositories.CollectionChanged += (_, _) => ShowGroups();
        _accounts.Changed += ShowAccounts;
    }

    // Set by the window, which owns the file pickers. Null when the user cancels.
    public Func<Task<string?>> PickExport { get; set; } = () => Task.FromResult<string?>(null);
    public Func<Task<string?>> PickImport { get; set; } = () => Task.FromResult<string?>(null);
    public Func<Task<string?>> PickCloneFolder { get; set; } = () => Task.FromResult<string?>(null);
    // Asks for a folder, then confirms before trusting it.
    public Func<Task> AddFolder { get; set; } = () => Task.CompletedTask;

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
        .Skip(1).Select(line => new DiffRow(line, _state.Settings.TabWidth, _state.Settings.ShowSpaces)).ToArray();

    partial void OnSectionChanged(SettingSection? value)
    {
        if (value == null) return;
        Query = "";
        ShowGroups();
        if (value.Name == "Git") _ = LoadGitAsync();
    }

    partial void OnQueryChanged(string? value)
    {
        ShowGroups();
        // A search covers the Git settings too, so they have to be read.
        if (!string.IsNullOrWhiteSpace(value) && _git == null) _ = LoadGitAsync();
    }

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

    private IReadOnlyList<SettingGroup> GeneralGroups() =>
    [
        new("Repositories",
        [
            .. _state.Folders.Select(folder => new ActionRow(folder, "Trusted, with everything added to it later.",
                "Remove", () => RemoveFolder(folder))),
            new ActionRow("Add folder", null, "Add folder", () => AddFolder()),
            new ActionRow("Clone new repositories into",
                _state.Settings.CloneFolder ?? _state.Folders.FirstOrDefault() ?? "Choose each time", "Choose",
                async () =>
                {
                    if (await PickCloneFolder() is { } folder) _state.Settings = _state.Settings with { CloneFolder = folder };
                })
        ], "RepoLark lists every repository it finds inside these folders, including new ones."),
        new("Startup", [_startup])
    ];

    private Task RemoveFolder(string folder)
    {
        var gone = _shell.RemoveFolder(folder);
        Offer($"Stopped trusting {folder}", () => _state.RestoreFolder(folder, gone));
        return Task.CompletedTask;
    }

    private IReadOnlyList<SettingGroup> Trusted()
    {
        SettingRow[] folders =
        [
            .. _state.Folders.Select(folder => new ActionRow(folder, "Every repository in this folder, now and later.",
                "Stop trusting", () => RemoveFolder(folder))),
            new ActionRow("Trust a folder", null, "Choose a folder", () => AddFolder())
        ];
        SettingRow[] rows = _state.Repositories.Where(r => !r.FromFolder).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(SettingRow (item) => new ActionRow(item.Name, item.Path, "Stop trusting", () => StopTrusting(item)))
            .ToArray();
        return
        [
            new("Trusted folders", folders, "Git hooks and settings in these places can run programs on your computer."),
            new("Trusted repositories", rows.Length > 0 ? rows : [new TextRow("No repositories trusted one by one")])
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
        // Hosts, the clone folder and which workflow a repository follows are the user's own, not preferences.
        var mine = _state.Settings;
        Replace(new() { Hosts = mine.Hosts, Accounts = mine.Accounts, CloneFolder = mine.CloneFolder, Workflows = mine.Workflows },
            "Restored all settings");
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
        // An account connected or disconnected since is no part of what is undone.
        Offer(message, () => _state.Settings = before with { Accounts = _state.Settings.Accounts });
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

    [RelayCommand]
    private void OpenWorkflows() => _shell.OpenWorkflows();
}
