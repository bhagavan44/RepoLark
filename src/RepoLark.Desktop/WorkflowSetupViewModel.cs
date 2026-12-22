using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// A starting point for a new workflow. The branch names are only suggestions, to be edited.
internal sealed record WorkflowTemplate(string Name, IReadOnlyList<string> Branches)
{
    public string Path => Name == "Start blank" ? "One stage to begin with" : string.Join(" → ", Branches);
    public string Automation => $"Add {Name}";

    public static IReadOnlyList<WorkflowTemplate> All { get; } =
    [
        new("Trunk", ["main"]),
        new("Two branches", ["develop", "main"]),
        new("Gitflow", ["develop", "release/*", "main"]),
        new("Environments", ["dev", "staging", "production"]),
        new("Start blank", ["main"])
    ];
}

// One stage as it is being typed, which can be something that cannot be saved yet.
internal sealed partial class StageDraft : ObservableObject
{
    public required string Id { get; init; }

    [ObservableProperty]
    public partial string Branch { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Unit))]
    public partial string Days { get; set; } = "14";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BranchName), nameof(DaysName), nameof(UpName), nameof(DownName), nameof(RemoveName))]
    public partial int Number { get; set; }

    [ObservableProperty]
    public partial bool CanMoveUp { get; set; }

    [ObservableProperty]
    public partial bool CanMoveDown { get; set; }

    [ObservableProperty]
    public partial string? Error { get; set; }

    public string Unit => Days.Trim() == "1" ? "day" : "days";
    public string BranchName => $"Branch for stage {Number}";
    public string DaysName => $"Days before stage {Number} is flagged";
    public string UpName => $"Move stage {Number} earlier";
    public string DownName => $"Move stage {Number} later";
    public string RemoveName => $"Remove stage {Number}";

    // Anything that is not a whole number fails the rules, which say what is allowed.
    public Stage ToStage() => new(Id, Branch.Trim(),
        int.TryParse(Days, NumberStyles.None, CultureInfo.CurrentCulture, out var days) ? days : -1);

    public StageDraft Copy() => new() { Id = Id, Branch = Branch, Days = Days };
}

// One workflow on the screen.
internal sealed partial class WorkflowDraft : ObservableObject
{
    private bool _quiet;

    public WorkflowDraft(Workflow workflow)
    {
        Id = workflow.Id;
        Name = workflow.Name;
        MoveBy = (int)workflow.MoveBy;
        // The first choice on screen is Conventional.
        Titles = workflow.CommitTitles == CommitTitles.Conventional ? 0 : 1;
        Release = workflow.Release.Enabled;
        TagFormat = workflow.Release.TagFormat;
        foreach (var stage in workflow.Stages)
            Add(new() { Id = stage.Id, Branch = stage.Branch, Days = stage.FlagAfterDays.ToString(CultureInfo.CurrentCulture) });
        Number();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Name) or nameof(MoveBy) or nameof(Titles) or nameof(Release) or nameof(TagFormat))
                Change();
        };
    }

    public string Id { get; }
    public ObservableCollection<StageDraft> Stages { get; } = [];

    // Something was edited.
    public event Action? Changed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string Name { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MoveHelp))]
    public partial int MoveBy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitlesHelp))]
    public partial int Titles { get; set; }

    [ObservableProperty]
    public partial bool Release { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Example))]
    public partial string TagFormat { get; set; }

    [ObservableProperty]
    public partial string? NameError { get; set; }

    [ObservableProperty]
    public partial string? TagError { get; set; }

    // Under its name in the list.
    [ObservableProperty]
    public partial string Count { get; set; } = "";

    public string Title => string.IsNullOrWhiteSpace(Name) ? "Unnamed workflow" : Name;

    public string MoveHelp => MoveBy == (int)Core.MoveBy.DirectMerge ? "RepoLark merges the branch after you confirm."
        : "Opens a pull or merge request on the repository’s host. Use a merge commit, not a squash, so the counts stay exact.";

    public string TitlesHelp => Titles == 0 ? "Adds the type picker and suggests the next version."
        : "Hides the type picker. You choose each version.";

    public string Example => "Example: " + TagFormat.Replace("{major}", "2").Replace("{minor}", "4").Replace("{patch}", "0");

    public Workflow ToWorkflow() => new(Id, Name.Trim(), Stages.Select(stage => stage.ToStage()).ToArray())
    {
        // A control reports no selection while it is being built.
        MoveBy = (Core.MoveBy)Math.Max(0, MoveBy),
        CommitTitles = Titles == 1 ? CommitTitles.Any : CommitTitles.Conventional,
        Release = new(Release, TagFormat.Trim())
    };

    public WorkflowDraft Copy()
    {
        var copy = new WorkflowDraft(ToWorkflow()) { _quiet = true };
        copy.Name = Name;
        copy.TagFormat = TagFormat;
        copy.Stages.Clear();
        foreach (var stage in Stages) copy.Add(stage.Copy());
        copy.Number();
        copy._quiet = false;
        return copy;
    }

    public void AddStage(StageDraft stage, int at = -1)
    {
        Add(stage, at);
        Number();
        Change();
    }

    public void RemoveStage(StageDraft stage)
    {
        Stages.Remove(stage);
        Number();
        Change();
    }

    public void MoveStage(StageDraft stage, int by)
    {
        var from = Stages.IndexOf(stage);
        var to = from + by;
        if (from < 0 || to < 0 || to >= Stages.Count) return;
        Stages.Move(from, to);
        Number();
        Change();
    }

    private void Add(StageDraft stage, int at = -1)
    {
        stage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(StageDraft.Branch) or nameof(StageDraft.Days)) Change();
        };
        Stages.Insert(at < 0 ? Stages.Count : Math.Min(at, Stages.Count), stage);
    }

    private void Number()
    {
        for (var i = 0; i < Stages.Count; i++)
            (Stages[i].Number, Stages[i].CanMoveUp, Stages[i].CanMoveDown) = (i + 1, i > 0, i < Stages.Count - 1);
    }

    private void Change()
    {
        if (!_quiet) Changed?.Invoke();
    }
}

internal enum NoteKind { Quiet, Warning, Match }

// One repository beside the workflow being edited.
internal sealed partial class AssignRow(RepositoryItem item) : ObservableObject
{
    public RepositoryItem Item { get; } = item;
    public string Name => Item.Name;
    public string Path => Item.Path;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Automation))]
    public partial string Note { get; set; } = "";

    [ObservableProperty]
    public partial bool IsWarning { get; set; }

    [ObservableProperty]
    public partial bool IsMatch { get; set; }

    public string Automation => Note.Length == 0 ? Name : $"{Name}, {Note}";
}

// The Workflows screen. A change is saved as soon as the workflow it is in can be used.
internal sealed partial class WorkflowSetupViewModel : ObservableObject
{
    private const string Saved = "Changes are saved as you make them";

    private readonly AppState _state;
    // Remote branch names by repository, read while the screen is open. Null means they could not be read.
    private readonly Dictionary<RepositoryItem, IReadOnlyList<string>?> _branches = [];
    private Action? _undo;

    public WorkflowSetupViewModel(AppState state)
    {
        _state = state;
        state.SettingsChanged += ShowRepositories;
    }

    public Func<RepositoryItem, Task<IReadOnlyList<string>?>> ReadBranches { get; set; } =
        _ => Task.FromResult<IReadOnlyList<string>?>(null);
    public Func<Task<string?>> PickExport { get; set; } = () => Task.FromResult<string?>(null);
    public Func<Task<string?>> PickImport { get; set; } = () => Task.FromResult<string?>(null);

    public IReadOnlyList<WorkflowTemplate> Templates => WorkflowTemplate.All;
    public ObservableCollection<WorkflowDraft> Drafts { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial WorkflowDraft? Selected { get; set; }

    public bool HasSelection => Selected != null;
    public bool HasWorkflows => _state.Workflows.Count > 0;

    [ObservableProperty]
    public partial IReadOnlyList<AssignRow> Repositories { get; private set; } = [];

    // For the status bar.
    [ObservableProperty]
    public partial string Status { get; private set; } = Saved;

    // The message bar.
    [ObservableProperty]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    public partial bool CanUndo { get; private set; }

    // The question about names that an imported file shares with the user's workflows.
    [ObservableProperty]
    public partial string? Question { get; private set; }

    private IReadOnlyList<Workflow> _incoming = [];

    partial void OnSelectedChanged(WorkflowDraft? value)
    {
        ShowRepositories();
        ShowStatus();
    }

    // Called each time the screen is shown.
    // Shows this workflow, as when the board's Edit link asks for it.
    public void Select(string workflow)
    {
        if (Drafts.FirstOrDefault(draft => draft.Id == workflow) is { } found) Selected = found;
    }

    public async Task OpenAsync()
    {
        Sync();
        _branches.Clear();
        ShowRepositories();
        // A few at a time, as each is a Git process.
        foreach (var batch in _state.Repositories.Where(_state.IsTrusted).ToArray().Chunk(4))
        {
            var read = await Task.WhenAll(batch.Select(ReadBranches));
            for (var i = 0; i < batch.Length; i++) _branches[batch[i]] = read[i];
            ShowRepositories();
        }
    }

    // Brings the drafts in line with what is saved. One that cannot be saved yet keeps what was typed.
    private void Sync()
    {
        foreach (var draft in Drafts.ToArray())
        {
            var saved = _state.Workflows.FirstOrDefault(workflow => workflow.Id == draft.Id);
            if (saved == null) Drafts.Remove(draft);
            else if (Problems(draft).Count == 0 && !saved.Equals(draft.ToWorkflow())) Swap(draft, New(saved));
        }
        foreach (var workflow in _state.Workflows.Where(w => Drafts.All(d => d.Id != w.Id))) Drafts.Add(New(workflow));
        Selected ??= Drafts.FirstOrDefault();
        foreach (var draft in Drafts) ShowProblems(draft);
        ShowRepositories();
        ShowStatus();
    }

    private WorkflowDraft New(Workflow workflow) => Watch(new(workflow));

    private WorkflowDraft Watch(WorkflowDraft draft)
    {
        draft.Changed += () => Commit(draft);
        return draft;
    }

    private void Swap(WorkflowDraft old, WorkflowDraft draft)
    {
        var selected = Selected == old;
        Drafts[Drafts.IndexOf(old)] = draft;
        if (selected) Selected = draft;
    }

    private List<WorkflowProblem> Problems(WorkflowDraft draft)
    {
        var workflow = draft.ToWorkflow();
        var problems = WorkflowRules.Check(workflow).ToList();
        if (_state.Workflows.Any(other => other.Id != draft.Id
                && string.Equals(other.Name, workflow.Name, StringComparison.OrdinalIgnoreCase)))
            problems.Add(new("Another workflow has this name."));
        return problems;
    }

    // Puts each problem beside what it is about.
    private void ShowProblems(WorkflowDraft draft)
    {
        var problems = Problems(draft);
        foreach (var stage in draft.Stages)
            stage.Error = problems.FirstOrDefault(p => p.StageId == stage.Id)?.Message;
        var others = problems.Where(p => p.StageId == null).Select(p => p.Message).ToArray();
        draft.TagError = others.FirstOrDefault(m => m.StartsWith("A tag format", StringComparison.Ordinal));
        draft.NameError = others.FirstOrDefault(m => m != draft.TagError);
    }

    private void Commit(WorkflowDraft draft)
    {
        ShowProblems(draft);
        if (Problems(draft).Count == 0)
        {
            var workflow = draft.ToWorkflow();
            _state.SetWorkflows(_state.Workflows.Select(saved => saved.Id == draft.Id ? workflow : saved).ToArray());
        }
        ShowRepositories();
        ShowStatus();
    }

    private void ShowStatus() => Status = Selected is { } draft && Problems(draft).Count > 0
        ? $"Changes to {draft.Title} are not saved until the problem shown is fixed"
        : Saved;

    // The counts in the list and the notes beside it.
    private void ShowRepositories()
    {
        var repositories = _state.Repositories.Where(_state.IsTrusted)
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var follows = repositories.ToDictionary(item => item, item => _state.WorkflowOf(item));
        foreach (var draft in Drafts)
        {
            var count = follows.Values.Count(workflow => workflow?.Id == draft.Id);
            draft.Count = count switch { 0 => "No repositories yet", 1 => "1 repository", _ => $"{count:N0} repositories" };
        }
        OnPropertyChanged(nameof(HasWorkflows));
        if (Selected is not { } selected)
        {
            Repositories = [];
            return;
        }

        var stages = selected.Stages.Select(stage => stage.Branch.Trim()).Where(branch => branch.Length > 0).ToArray();
        // Rows are kept while the list is the same, so the one in use keeps the keyboard focus.
        var rows = Repositories.Select(row => row.Item).SequenceEqual(repositories)
            ? Repositories : repositories.Select(item => new AssignRow(item)).ToArray();
        foreach (var row in rows)
        {
            var item = row.Item;
            var known = _branches.TryGetValue(item, out var branches);
            var missing = branches == null ? [] : stages
                .Where(stage => !branches.Any(branch => BranchPattern.Matches(stage, branch))).ToArray();
            var mine = follows[item]?.Id == selected.Id;
            var (note, kind) = follows[item] is { } other && !mine ? ($"Uses {other.Name}", NoteKind.Quiet)
                : !known ? (mine ? "Checking branches…" : "No workflow yet", NoteKind.Quiet)
                : branches == null ? ("Its branches could not be read", NoteKind.Warning)
                : mine ? missing.Length == 0 ? ("All branches found", NoteKind.Quiet) : ($"No {Either(missing)} branch", NoteKind.Warning)
                : missing.Length == 0 ? ("No workflow yet, branches match", NoteKind.Match) : ("No workflow yet", NoteKind.Quiet);
            (row.IsChecked, row.Note) = (mine, note);
            (row.IsWarning, row.IsMatch) = (kind == NoteKind.Warning, kind == NoteKind.Match);
        }
        Repositories = rows;
    }

    private static string Either(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} or {names[^1]}";

    [RelayCommand]
    private void AddTemplate(WorkflowTemplate template)
    {
        var name = template.Name == "Start blank" ? "New workflow" : template.Name;
        var free = name;
        for (var number = 2; Drafts.Any(d => string.Equals(d.Name.Trim(), free, StringComparison.OrdinalIgnoreCase)); number++)
            free = $"{name} ({number})";
        var workflow = new Workflow(Guid.NewGuid().ToString(), free,
            template.Branches.Select((branch, i) => new Stage($"s{i + 1}", branch, 14)).ToArray())
        {
            CommitTitles = CommitTitles.Any,
            Release = new(true, ReleaseSettings.DefaultTagFormat)
        };
        Dismiss();
        _state.SetWorkflows([.. _state.Workflows, workflow]);
        var draft = New(workflow);
        Drafts.Add(draft);
        Selected = draft;
    }

    [RelayCommand]
    private void AddStage()
    {
        if (Selected is not { } draft) return;
        var number = 1;
        while (draft.Stages.Any(stage => stage.Id == $"s{number}")) number++;
        draft.AddStage(new() { Id = $"s{number}" });
    }

    [RelayCommand]
    private void MoveUp(StageDraft stage) => Selected?.MoveStage(stage, -1);

    [RelayCommand]
    private void MoveDown(StageDraft stage) => Selected?.MoveStage(stage, 1);

    [RelayCommand]
    private void RemoveStage(StageDraft stage)
    {
        if (Selected is not { } draft) return;
        if (draft.Stages.Count == 1)
        {
            Say("A workflow needs at least one stage.");
            return;
        }
        var (id, at, copy) = (draft.Id, draft.Stages.IndexOf(stage), stage.Copy());
        draft.RemoveStage(stage);
        Offer(copy.Branch.Length > 0 ? $"Removed {copy.Branch}." : "Removed the stage.", () =>
        {
            if (Drafts.FirstOrDefault(d => d.Id == id) is not { } current) return;
            current.AddStage(copy, at);
            Selected = current;
        });
    }

    [RelayCommand]
    private void Delete()
    {
        if (Selected is not { } draft) return;
        var at = Drafts.IndexOf(draft);
        var saved = _state.Workflows.FirstOrDefault(workflow => workflow.Id == draft.Id);
        var assigned = _state.Repositories.Where(item => _state.WorkflowOf(item)?.Id == draft.Id).ToArray();
        foreach (var item in assigned) _state.Assign(item, null);
        _state.SetWorkflows(_state.Workflows.Where(workflow => workflow.Id != draft.Id).ToArray());
        Drafts.Remove(draft);
        Selected = Drafts.Count == 0 ? null : Drafts[Math.Min(at, Drafts.Count - 1)];
        var said = assigned.Length == 0 ? $"Deleted {draft.Title}."
            : $"Deleted {draft.Title}. Its repositories have no workflow now.";
        Offer(said, () =>
        {
            if (saved != null)
            {
                // Another workflow can have taken the name since.
                var back = WorkflowImport.Combine(_state.Workflows, [saved], [])[^1];
                if (back.Name != saved.Name) draft.Name = back.Name;
                _state.SetWorkflows([.. _state.Workflows.Take(at), back, .. _state.Workflows.Skip(at)]);
            }
            Drafts.Insert(Math.Min(at, Drafts.Count), draft);
            // Those given another workflow since keep it.
            foreach (var item in assigned.Where(item => _state.WorkflowOf(item) == null)) _state.Assign(item, draft.Id);
            Selected = draft;
            ShowRepositories();
        });
    }

    [RelayCommand]
    private void Toggle(AssignRow row)
    {
        if (Selected is not { } draft) return;
        var from = _state.WorkflowOf(row.Item);
        var add = from?.Id != draft.Id;
        Dismiss();
        _state.Assign(row.Item, add ? draft.Id : null);
        if (add && from != null)
            Offer($"Moved {row.Name} from {from.Name}.", () => _state.Assign(row.Item, from.Id));
    }

    [RelayCommand]
    private async Task Export()
    {
        if (WorkflowRules.CheckAll(_state.Workflows) is { } problem)
        {
            Say($"Fix this before exporting. {problem}");
            return;
        }
        if (await PickExport() is not { } file) return;
        try
        {
            var count = _state.Workflows.Count;
            await JsonWorkflowStore.ExportAsync(file, _state.Workflows);
            Say($"Saved {(count == 1 ? "1 workflow" : $"{count:N0} workflows")} to a file your team can import.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say("Cannot write that file. Nothing was exported.");
        }
    }

    [RelayCommand]
    private async Task Import()
    {
        if (await PickImport() is not { } file) return;
        Dismiss();
        try
        {
            _incoming = await JsonWorkflowStore.ImportAsync(file);
        }
        catch (InvalidDataException ex)
        {
            Say($"{ex.Message} Nothing was changed.");
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say("Cannot read that file. Nothing was changed.");
            return;
        }
        var clashes = WorkflowImport.Clashes(_state.Workflows, _incoming);
        if (clashes.Count == 0) Bring([]);
        else
            Question = $"You already have {string.Join(", ", clashes)}. Replace {(clashes.Count == 1 ? "it" : "them")} "
                + $"with what the file holds, or keep both?";
    }

    [RelayCommand]
    private void ReplaceExisting() => Bring(WorkflowImport.Clashes(_state.Workflows, _incoming));

    [RelayCommand]
    private void KeepBoth() => Bring([]);

    [RelayCommand]
    private void CancelImport() => (Question, _incoming) = (null, []);

    private void Bring(IReadOnlyList<string> replacing)
    {
        var before = _state.Workflows;
        var after = WorkflowImport.Combine(before, _incoming, replacing.ToArray());
        var count = _incoming.Count;
        CancelImport();
        Apply(after);
        var added = after.Where(workflow => before.All(old => old.Id != workflow.Id)).Select(w => w.Id).ToHashSet();
        var replaced = before.Where(old => !after.Contains(old)).ToArray();
        Offer($"Imported {(count == 1 ? "1 workflow" : $"{count:N0} workflows")}.", () =>
        {
            foreach (var item in _state.Repositories.Where(item => added.Contains(_state.WorkflowOf(item)?.Id ?? "")).ToArray())
                _state.Assign(item, null);
            Apply(_state.Workflows.Where(workflow => !added.Contains(workflow.Id))
                .Select(workflow => replaced.FirstOrDefault(old => old.Id == workflow.Id) ?? workflow).ToArray());
        });
    }

    // Saves a new set and shows it, dropping anything typed into the ones that changed.
    private void Apply(IReadOnlyList<Workflow> workflows)
    {
        var changed = _state.Workflows.Where(old => !workflows.Contains(old)).Select(w => w.Id).ToHashSet();
        _state.SetWorkflows(workflows);
        foreach (var draft in Drafts.Where(d => changed.Contains(d.Id)).ToArray())
        {
            if (workflows.FirstOrDefault(w => w.Id == draft.Id) is { } now) Swap(draft, New(now));
        }
        Sync();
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
}
