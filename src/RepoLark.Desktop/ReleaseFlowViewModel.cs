using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal sealed record HeadCell(string Text);

// The repository, and whether a later stage has commits that its first one lacks.
internal sealed partial class NameCell(RepositoryItem item) : ObservableObject
{
    public RepositoryItem Item { get; } = item;
    public string Name => Item.Name;
    public string Path => Item.Path;
    // Such as "1 commit not on dev".
    public string? Flag { get; init; }
    public string? FlagName { get; init; }
    // Why missing commits could not be checked.
    public string? Unchecked { get; init; }
    public string? UncheckedDetail { get; init; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

// A stage's place in one repository: a count that can be selected, or a few words saying why there is none.
internal sealed partial class CountCell(RepositoryItem item, int column) : ObservableObject
{
    public RepositoryItem Item { get; } = item;
    public int Column { get; } = column;
    public string? Label { get; init; }
    public string? Age { get; init; }
    public bool IsLate { get; init; }
    public string Text { get; init; } = "";
    public string Description { get; init; } = "";
    public bool HasCount => Label != null;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

internal sealed record LastCell(string Version, string When);

internal sealed record ErrorCell(string Message, string? Detail)
{
    public string? First => Detail?.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0);
}

internal sealed record PathStep(string Name, bool Arrow);

internal sealed record WorkflowTab(string Id, string Name, int Count)
{
    public override string ToString() => $"{Name}, {Count}";
}

internal sealed record ReleaseRow(RepositoryItem Item, int Columns, IReadOnlyList<object> Cells)
{
    public string? Remote { get; init; }
    public string FetchName => Remote == null ? $"No remote available for {Item.Name}" : $"Fetch {Remote} for {Item.Name}";
    public bool Fetching { get; init; }
    public string FetchLabel => Fetching ? "Fetching…" : "Fetch";
}

internal sealed record ReleaseGroup(string Id, string Name, IReadOnlyList<PathStep> Path, int Columns,
    IReadOnlyList<HeadCell> Header, IReadOnlyList<ReleaseRow> Rows)
{
    // Narrower than this and the counts no longer fit, so the table scrolls sideways.
    public double MinWidth => 360 + Columns * 130;
    public string EditName => $"Edit {Name}";
}

// Kept for the life of the page, so that the list showing them keeps its selection.
internal sealed partial class BoardFilter(string label) : ObservableObject
{
    public string Label { get; } = label;

    [ObservableProperty]
    public partial int Count { get; set; }

    // Read aloud for the chip.
    public override string ToString() => $"{Label}, {Count}";
}

// Id is set on a commit that can be marked as not needed.
internal sealed record PendingRow(string Subject, string Byline, string? Id = null)
{
    public string SkipName => $"Not needed: {Subject}";
}

// What the side panel says about one count, and what can be done about it.
internal sealed partial class ReleaseDetails : ObservableObject
{
    public required RepositoryItem Item { get; init; }
    public required int Column { get; init; }
    public required string Title { get; init; }
    public required string From { get; init; }
    public required string To { get; init; }
    // Every commit waiting, of which Commits lists the newest.
    public int Count { get; init; }
    public IReadOnlyList<PendingRow> Commits { get; init; } = [];
    public string? More { get; init; }
    public string? Hint { get; init; }
    // The label of the main action, or null when there is none to offer.
    public string? Action { get; init; }
    // The page the action opens. Null for a direct merge, which Ready describes.
    public Uri? Link { get; init; }
    public StageMerge? Ready { get; init; }
    public string CopyText { get; init; } = "";
    public bool CanCopy { get; init; }
    // The commits listed can be picked onto a new branch from here, which is the first stage's commit.
    public string? PickOnto { get; init; }
    public bool CanPick => PickOnto != null;
    public string PickText => $"Creates it from {To}, switches {Item.Name} to it and applies "
        + (Commits.Count == 1 ? "the commit" : $"the {Commits.Count:N0} commits") + ". Nothing is pushed.";

    // Set while the name of the new branch is asked for.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAction), nameof(ShowsPick))]
    public partial bool IsPicking { get; set; }

    [ObservableProperty]
    public partial string? BranchName { get; set; }

    [ObservableProperty]
    public partial string? NameProblem { get; set; }

    // The commit just marked as not needed, while that can be undone.
    [ObservableProperty]
    public partial string? Skipped { get; set; }

    // Set while a direct merge waits for a yes.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking), nameof(ShowsAction), nameof(ShowsPick))]
    public partial string? Question { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial string? Problem { get; set; }

    [ObservableProperty]
    public partial string? ProblemDetail { get; set; }

    public StageMerge? Asked { get; set; }
    public bool IsAsking => Question != null;
    public bool ShowsAction => Action != null && Question == null && !IsPicking;
    public bool ShowsPick => CanPick && Question == null && !IsPicking;
}

// The Release flow page: what waits at each stage of each repository's workflow.
internal sealed partial class ReleaseFlowViewModel(AppState state) : ObservableObject
{
    private const int ParallelReads = 4;
    private const int ParallelFetches = 4;

    // The selected column of a repository's missing commits, which is not one of its stages.
    private const int MissingColumn = -1;

    // What the last comparison of a repository found, or why there is nothing.
    private sealed record Reading(Workflow Workflow, ReleaseState? State, string? Error, string? Detail)
    {
        // Null until checked, and when the Git in use cannot check.
        public MissingCheck? Missing { get; init; }
        public string? MissingError { get; init; }
        public string? MissingDetail { get; init; }
        // The Git in use is too old to check.
        public bool CannotCheck { get; init; }
    }

    private readonly Dictionary<string, Reading> _read = [];
    private CancellationTokenSource? _load;
    private (string Path, int Column)? _selected;

    // Null until Git is found.
    public Func<IReleaseReader?> Reader { get; set; } = () => null;
    public Func<IRemoteSync?> Sync { get; set; } = () => null;
    public Func<Uri, Task<bool>> OpenLink { get; set; } = _ => Task.FromResult(false);
    public Func<string, Task> CopyToClipboard { get; set; } = _ => Task.CompletedTask;
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;
    // A repository whose branches a merge moved.
    public Action<RepositoryItem> Moved { get; set; } = _ => { };
    // A repository whose remote was fetched.
    public Action<RepositoryItem> Fetched { get; set; } = _ => { };
    // Opens the repository and puts the commits on a new branch: the ids oldest first, the name and the start.
    public Func<RepositoryItem, IReadOnlyList<string>, string, string, Task> CherryPick { get; set; }
        = (_, _, _, _) => Task.CompletedTask;
    // Ends a merge when the window closes.
    public CancellationToken Lifetime { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ReleaseGroup> Groups { get; private set; } = [];

    // The workflow above its table. It stays when a filter leaves no row.
    [ObservableProperty]
    public partial ReleaseGroup? Heading { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<WorkflowTab> Tabs { get; private set; } = [];

    [ObservableProperty]
    public partial WorkflowTab? SelectedTab { get; set; }

    partial void OnSelectedTabChanged(WorkflowTab? value)
    {
        if (value == null) return;
        _selected = null;
        FetchProblem = null;
        if (FilterIndex == 0) Show();
        else FilterIndex = 0;
    }

    // The repositories being fetched.
    private readonly HashSet<RepositoryItem> _fetching = [];
    // Set while every repository is fetched, to stop that.
    private CancellationTokenSource? _stopAll;

    [ObservableProperty]
    public partial string? FetchProblem { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FetchAllText))]
    public partial bool IsFetchingAll { get; private set; }

    // It starts a fetch once the comparison is done, and stops one that runs.
    [ObservableProperty]
    public partial bool CanFetchAll { get; private set; }

    public string FetchAllText => IsFetchingAll ? "Stop" : "Fetch all";

    partial void OnIsFetchingAllChanged(bool value) => UpdateFetchAll();

    private void UpdateFetchAll() => CanFetchAll = IsFetchingAll || IsIdle && _load == null && Sync() != null
        && Shown().Any(pair => Of(pair.Item, pair.Workflow)?.State?.Remote != null);

    public async Task FetchAsync(RepositoryItem item)
    {
        if (!IsIdle || !state.IsTrusted(item) || Sync() is not { } sync
            || state.WorkflowOf(item) is not { } workflow || workflow.Id != SelectedTab?.Id
            || Of(item, workflow)?.State?.Remote is not { } remote) return;
        FetchProblem = null;
        _fetching.Add(item);
        IsIdle = false;
        Status = $"Fetching {item.Name} from {remote}…";
        Show();
        try
        {
            await FetchRemoteAsync(item, remote, sync, interactive: true, Lifetime);
            await LoadAsync(item);
        }
        catch (OperationCanceledException)
        {
            FetchProblem = $"Fetch canceled for {item.Name}.";
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            FetchProblem = $"{item.Name}: {ex.Message}";
        }
        finally
        {
            _fetching.Remove(item);
            IsIdle = true;
            Status = FetchProblem == null ? $"Fetched {item.Name} from {remote}." : Compared();
            Show();
        }
    }

    // Fetches every repository of the open workflow, filtered out or not, each from the remote it is compared
    // with, or stops doing so. As when the list fetches several, no sign-in window is shown.
    public async Task FetchAllAsync()
    {
        if (_stopAll != null)
        {
            _stopAll.Cancel();
            return;
        }
        if (!IsIdle || Sync() is not { } sync) return;
        var wanted = Shown().Where(pair => state.IsTrusted(pair.Item))
            .Select(pair => (pair.Item, Of(pair.Item, pair.Workflow)?.State?.Remote))
            .Where(pair => pair.Remote != null).ToArray();
        if (wanted.Length == 0) return;
        // Linked worktrees share what a fetch brings in, so each remote is asked once for all of them.
        var paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var shared = wanted.GroupBy(pair => pair.Item.Target?.CommonDirectory ?? pair.Item.Path, paths)
            .SelectMany(worktrees => worktrees.GroupBy(pair => pair.Remote!, pair => pair.Item))
            .ToArray();

        using var stop = _stopAll = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        var done = 0;
        var problems = new List<string>();
        FetchProblem = null;
        _fetching.UnionWith(wanted.Select(pair => pair.Item));
        IsIdle = false;
        IsFetchingAll = true;
        Progress();
        Show();
        try
        {
            using var slots = new SemaphoreSlim(ParallelFetches);
            await Task.WhenAll(shared.Select(async group =>
            {
                var items = group.ToArray();
                try
                {
                    await slots.WaitAsync(stop.Token);
                    try
                    {
                        await FetchRemoteAsync(items[0], group.Key, sync, interactive: false, stop.Token);
                    }
                    finally
                    {
                        slots.Release();
                    }
                    foreach (var other in items.Skip(1))
                    {
                        (other.SignInNeeded, other.FetchedAt) = (false, items[0].FetchedAt);
                        state.Fetches.Note(other, group.Key);
                    }
                    done += items.Length;
                }
                catch (OperationCanceledException)
                {
                    // Canceled by itself in the activity list. A stop is said once, below.
                    if (!stop.IsCancellationRequested) problems.Add($"Fetch canceled for {items[0].Name}.");
                }
                catch (Exception ex) when (IsFailure(ex))
                {
                    problems.Add($"{items[0].Name}: {ex.Message}");
                }
                _fetching.ExceptWith(items);
                Progress();
                Show();
            }));
            if (stop.IsCancellationRequested && done < wanted.Length) problems.Add("Fetch stopped.");
            FetchProblem = problems.Count == 0 ? null : string.Join('\n', problems);
            _stopAll = null;
            IsFetchingAll = false;
            if (done > 0) await LoadAsync();
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
            // The window is closing.
        }
        finally
        {
            _stopAll = null;
            _fetching.Clear();
            IsFetchingAll = false;
            IsIdle = true;
            Status = done == wanted.Length ? $"Fetched {Plural(done, "repository", "repositories")}."
                : $"Fetched {done:N0} of {Plural(wanted.Length, "repository", "repositories")}.";
            Show();
        }

        void Progress() => Status =
            $"Fetching {Plural(wanted.Length, "repository", "repositories")}… {done:N0} fetched";
    }

    public IReadOnlyList<BoardFilter> Filters { get; } = [new("All"), new("Past limit"), new("Missing commits")];

    // 0 is every repository, 1 those past a limit, 2 those with missing commits.
    [ObservableProperty]
    public partial int FilterIndex { get; set; }

    [ObservableProperty]
    public partial string? EmptyText { get; private set; }

    // The repositories that follow no workflow.
    [ObservableProperty]
    public partial string? LooseTitle { get; private set; }

    [ObservableProperty]
    public partial string LooseNames { get; private set; } = "";

    [ObservableProperty]
    public partial ReleaseDetails? Details { get; private set; }

    // For the status bar.
    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    // False while fetching or merging.
    [ObservableProperty]
    public partial bool IsIdle { get; private set; } = true;

    partial void OnIsIdleChanged(bool value) => UpdateFetchAll();

    partial void OnFilterIndexChanged(int value)
    {
        if (value >= 0) Show();
    }

    private IEnumerable<(RepositoryItem Item, Workflow Workflow)> Followers() => state.Repositories
        .Select(item => (Item: item, Workflow: state.WorkflowOf(item)!))
        .Where(pair => pair.Workflow != null);

    // Those of the open tab.
    private IEnumerable<(RepositoryItem Item, Workflow Workflow)> Shown() =>
        Followers().Where(pair => pair.Workflow.Id == SelectedTab?.Id);

    // After a row fetch, compare only that repository and its linked worktrees. If a full
    // comparison was still running, replace it so no pending repositories are left unread.
    public async Task LoadAsync(RepositoryItem? fetched = null)
    {
        if (_load != null)
        {
            _load.Cancel();
            fetched = null;
        }
        using var load = _load = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        try
        {
            await CompareAsync(fetched, load.Token);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested && !Lifetime.IsCancellationRequested)
        {
            // A newer comparison has taken over.
        }
        finally
        {
            if (_load == load) _load = null;
            UpdateFetchAll();
        }
    }

    private async Task CompareAsync(RepositoryItem? fetched, CancellationToken token)
    {
        var counts = Followers().CountBy(pair => pair.Workflow.Id).ToDictionary();
        var tabs = state.Workflows.Where(w => counts.ContainsKey(w.Id))
            .Select(w => new WorkflowTab(w.Id, w.Name, counts[w.Id])).ToArray();
        if (!Tabs.SequenceEqual(tabs))
        {
            var id = SelectedTab?.Id;
            Tabs = tabs;
            SelectedTab = tabs.FirstOrDefault(tab => tab.Id == id) ?? tabs.FirstOrDefault();
        }
        Show();
        if (Reader() is not { } reader) return;
        var all = Followers().Where(pair => fetched == null || pair.Item == fetched
                || fetched.Target is { } target && pair.Item.Target?.CommonDirectory == target.CommonDirectory)
            .Where(pair => state.IsTrusted(pair.Item)).ToArray();
        if (_fetching.Count == 0 || fetched != null)
            Status = all.Length == 0 ? "" : $"Comparing {Plural(all.Length, "repository", "repositories")}…";
        using var slots = new SemaphoreSlim(ParallelReads);
        await Task.WhenAll(all.Select(async pair =>
        {
            await slots.WaitAsync(token);
            try
            {
                await ReadAsync(reader, pair.Item, pair.Workflow, token, () =>
                {
                    if (!token.IsCancellationRequested) Show();
                });
                if (!token.IsCancellationRequested) Show();
            }
            finally
            {
                slots.Release();
            }
        }));
        if (!token.IsCancellationRequested && _fetching.Count == 0) Status = Compared();
    }

    // The counts come first, and counted shows them. Looking for missing commits tries them one at a time.
    private async Task ReadAsync(IReleaseReader reader, RepositoryItem item, Workflow workflow, CancellationToken token,
        Action? counted = null)
    {
        ReleaseState found;
        try
        {
            found = await reader.ReleaseStateAsync(item.Repository, workflow, token);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            _read[item.Path] = new(workflow, null, "Cannot compare this repository.", DetailOf(ex));
            return;
        }
        // What was missing last time stays up until this time's answer is in.
        var reading = new Reading(workflow, found, null, null) { Missing = Of(item, workflow)?.Missing };
        _read[item.Path] = reading;
        if (workflow.Stages.Count < 2 || found.Remote == null) return;
        counted?.Invoke();
        try
        {
            var missing = await reader.MissingCommitsAsync(item.Repository, found, token);
            _read[item.Path] = reading with { Missing = missing, CannotCheck = missing == null };
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            _read[item.Path] = reading with
            {
                Missing = null, MissingError = "Cannot check for missing commits.", MissingDetail = DetailOf(ex)
            };
        }
    }

    private static string DetailOf(Exception ex) =>
        (ex as GitException)?.Detail is { Length: > 0 } detail ? detail : ex.Message;

    // The missing commits that the user still wants to see.
    private MissingCommit[] Gone(RepositoryItem item, Reading? reading) =>
        reading?.Missing?.Commits.Where(missing => !state.IsNotNeeded(item, missing.Commit.Id)).ToArray() ?? [];

    private static bool IsFailure(Exception ex) =>
        ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException or GitException;

    // RepoLark knows of the fetches it ran since it started, and no others.
    private string Compared()
    {
        var all = Followers().Select(pair => pair.Item).ToArray();
        if (all.Length == 0) return "";
        var fetched = all.All(item => item.FetchedAt != null)
            ? RelativeTime.Format(all.Min(item => item.FetchedAt), Now()) : null;
        return fetched == null ? "Compared as of each repository's last fetch"
            : $"Compared with origin {char.ToLower(fetched[0])}{fetched[1..]}";
    }

    // What was read for this repository, if it was read for the workflow as it is now.
    private Reading? Of(RepositoryItem item, Workflow workflow) =>
        _read.TryGetValue(item.Path, out var reading) && reading.Workflow.Equals(workflow) ? reading : null;

    private void Show()
    {
        var followers = Shown().ToArray();
        var (late, lacking, cannotCheck) = (0, 0, false);
        var groups = new List<ReleaseGroup>();
        ReleaseGroup? heading = null;
        if (state.Workflows.FirstOrDefault(w => w.Id == SelectedTab?.Id) is { } workflow)
        {
            var rows = new List<ReleaseRow>();
            foreach (var (item, _) in followers.OrderBy(pair => pair.Item.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var reading = Of(item, workflow);
                var row = Row(item, workflow, reading) with
                {
                    Fetching = _fetching.Contains(item),
                    Remote = Sync() != null ? reading?.State?.Remote : null
                };
                var isLate = row.Cells.OfType<CountCell>().Any(cell => cell.IsLate);
                if (isLate) late++;
                var isLacking = ((NameCell)row.Cells[0]).Flag != null;
                if (isLacking) lacking++;
                cannotCheck |= reading?.CannotCheck == true;
                if (FilterIndex switch { 1 => isLate, 2 => isLacking, _ => true }) rows.Add(row);
            }
            var group = Group(workflow, rows);
            if (followers.Length > 0) heading = group;
            if (rows.Count > 0) groups.Add(group);
        }
        Groups = groups;
        Heading = heading;

        (Filters[0].Count, Filters[1].Count, Filters[2].Count) = (followers.Length, late, lacking);
        EmptyText = groups.Count > 0 ? null
            : followers.Length == 0 ? "No repository follows a workflow yet."
            : FilterIndex == 1 ? "No repository is past a limit."
            : cannotCheck ? "Missing commits are not checked with this Git. Settings > Git says which version is needed."
            : "No repository is missing commits.";
        var loose = state.Repositories.Where(item => state.WorkflowOf(item) == null).Select(item => item.Name)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        LooseTitle = loose.Length == 0 ? null
            : $"{Plural(loose.Length, "repository", "repositories")} without a workflow.";
        LooseNames = string.Join(", ", loose.Take(8)) + (loose.Length > 8 ? $" and {loose.Length - 8:N0} more" : "");
        UpdateFetchAll();
        // A merge in hand keeps its panel.
        if (IsIdle) ShowDetails();
    }

    private static int ColumnCount(Workflow workflow) =>
        workflow.Release.Enabled ? workflow.Stages.Count : workflow.Stages.Count - 1;

    private static ReleaseGroup Group(Workflow workflow, IReadOnlyList<ReleaseRow> rows)
    {
        var columns = ColumnCount(workflow);
        var path = workflow.Stages.Select(stage => stage.Branch)
            .Concat(workflow.Release.Enabled ? ["release"] : [])
            .Select((name, i) => new PathStep(name, i > 0)).ToArray();
        var header = new List<HeadCell> { new("Repository") };
        header.AddRange(workflow.Stages.Take(columns).Select((stage, i) =>
            new HeadCell(i == workflow.Stages.Count - 1 ? $"Unreleased on {stage.Branch}" : $"Waiting on {stage.Branch}")));
        if (workflow.Release.Enabled) header.Add(new("Last release"));
        return new(workflow.Id, workflow.Name, path, columns, header, rows);
    }

    private ReleaseRow Row(RepositoryItem item, Workflow workflow, Reading? reading)
    {
        var columns = ColumnCount(workflow);
        var found = reading?.State;
        var cells = new List<object> { Named(item, workflow, reading) };
        if (reading?.Error is { } error) return Wide(new(error, reading.Detail));
        if (found != null && found.Remote == null) return Wide(new("No remote to compare with.", null));
        for (var i = 0; i < columns; i++) cells.Add(Cell(item, workflow, found, i));
        if (workflow.Release.Enabled)
        {
            var last = found?.Unreleased?.Last;
            cells.Add(last != null ? new LastCell(last.Name, RelativeTime.Format(last.Date, Now()) ?? "")
                : new LastCell("", found?.Unreleased != null ? "No release yet" : ""));
        }
        return new(item, columns, cells);

        // A message in place of the counts.
        ReleaseRow Wide(ErrorCell cell) => new(item, 0, [cells[0], cell]);
    }

    private NameCell Named(RepositoryItem item, Workflow workflow, Reading? reading)
    {
        var gone = Gone(item, reading);
        var first = reading?.State?.Stages.FirstOrDefault(stage => stage.Branch != null)?.Branch;
        var flag = gone.Length == 0 || first == null ? null
            : $"{Plural(gone.Length, "commit", "commits")} not on {first}";
        return new(item)
        {
            Flag = flag, FlagName = flag == null ? null : $"{item.Name}: {flag}",
            Unchecked = reading?.MissingError, UncheckedDetail = reading?.MissingDetail,
            IsSelected = _selected == (item.Path, MissingColumn)
        };
    }

    private CountCell Cell(RepositoryItem item, Workflow workflow, ReleaseState? found, int column)
    {
        CountCell Say(string text) => new(item, column)
            { Text = text, Description = $"{item.Name}, {workflow.Stages[column].Branch}: {text}" };
        if (found == null) return Say("Reading…");
        var stage = found.Stages[column];
        var last = column == workflow.Stages.Count - 1;
        var changes = last ? found.Unreleased?.Changes : stage.Changes;
        if (changes == null) return Say("No branch");
        if (changes.Count == 0) return Say(last ? "All released" : "Nothing");

        // The next stage is named as the workflow has it; the panel gives the branch it means here.
        var label = last ? $"{changes.Count:N0} unreleased"
            : $"{changes.Count:N0} for {found.Stages.Skip(column + 1).First(s => s.Branch != null).Stage.Branch}";
        var days = changes.Days(Now()) ?? 0;
        var isLate = changes.PastLimit(workflow.Stages[column].FlagAfterDays, Now());
        var age = isLate ? $"Waiting {Plural(days, "day", "days")}" : days == 0 ? "Today" : Plural(days, "day", "days");
        return new(item, column)
        {
            Label = label, Age = age, IsLate = isLate,
            Description = $"{item.Name}, {workflow.Stages[column].Branch}: {label}, {age}",
            IsSelected = _selected == (item.Path, column)
        };
    }

    public void Select(CountCell cell)
    {
        if (cell.HasCount) Select(cell.Item, cell.Column);
    }

    public void SelectMissing(NameCell cell)
    {
        if (cell.Flag != null) Select(cell.Item, MissingColumn);
    }

    private void Select(RepositoryItem item, int column)
    {
        if (!IsIdle) return;
        _selected = (item.Path, column);
        foreach (var cell in Groups.SelectMany(g => g.Rows).SelectMany(r => r.Cells))
        {
            if (cell is CountCell count) count.IsSelected = count.Item == item && count.Column == column;
            else if (cell is NameCell name) name.IsSelected = name.Item == item && column == MissingColumn;
        }
        Details = null;
        ShowDetails();
    }

    // Builds the side panel for the selected count. What it was asking or saying stays with it.
    private void ShowDetails(string? message = null)
    {
        var before = Details;
        Details = _selected is var (path, column)
            && Followers().FirstOrDefault(pair => pair.Item.Path == path && pair.Workflow.Id == SelectedTab?.Id) is ({ } item, { } workflow)
            && Of(item, workflow) is { State: { } found } reading && column < ColumnCount(workflow)
                ? column == MissingColumn
                    ? DescribeMissing(item, workflow, reading, message ?? before?.Message)
                    : Describe(item, workflow, found, column, message ?? before?.Message)
                : null;
        if (before == null || Details == null || before.Item != Details.Item || before.Column != Details.Column) return;
        if (before.Asked != null && before.Asked == Details.Ready)
            (Details.Asked, Details.Question) = (before.Asked, before.Question);
        if (before.IsPicking && Details.CanPick)
            (Details.BranchName, Details.IsPicking, Details.NameProblem) = (before.BranchName, true, before.NameProblem);
        if (message == null) Details.Skipped = before.Skipped;
        if (message == null) (Details.Problem, Details.ProblemDetail) = (before.Problem, before.ProblemDetail);
    }

    private ReleaseDetails? Describe(RepositoryItem item, Workflow workflow, ReleaseState found, int column,
        string? message)
    {
        var stage = found.Stages[column];
        var last = column == workflow.Stages.Count - 1;
        var changes = last ? found.Unreleased?.Changes : stage.Changes;
        if (changes == null || stage.Branch is not { } from) return null;
        if (changes.Count == 0)
            return message == null ? null : new()
            {
                Item = item, Column = column, Title = $"{item.Name}: nothing waiting", From = from,
                To = stage.Next ?? "release", Message = message
            };

        var web = found.Web;
        var type = web == null ? null : HostLinks.TypeOf(web, state.Settings.Hosts);
        var days = changes.Days(Now()) ?? 0;
        var limit = workflow.Stages[column].FlagAfterDays;
        var waited = changes.PastLimit(limit, Now())
            ? $"The oldest has waited {Plural(days, "day", "days")}. This stage is flagged after {limit:N0}." : null;
        string to;
        string? hint = waited, action = null;
        Uri? link = null;
        StageMerge? ready = null;
        if (last)
        {
            var version = found.Unreleased!.Suggested(workflow.CommitTitles);
            var tag = version == null ? null : TagFormat.Write(workflow.Release.TagFormat, version);
            to = tag ?? "new release";
            if (web != null && type is { } host) link = HostLinks.Release(web, host, tag, from);
            hint = tag != null
                ? $"{tag} is suggested because the list " + found.Unreleased.Bump switch
                {
                    VersionBump.Major => "has a breaking change.",
                    VersionBump.Minor => "includes a feat commit.",
                    _ => "has no feat commits."
                }
                : "You choose the version, because this workflow allows any commit title.";
            if (link != null)
            {
                action = tag == null ? "Draft release" : $"Draft release {tag}";
                if (type == HostType.GitLab) hint += $" On GitLab, check that the tag is made from {from}.";
            }
        }
        else
        {
            to = stage.Next!;
            if (workflow.MoveBy == MoveBy.DirectMerge)
            {
                action = $"Merge into {to}";
                if (stage is { Tip: { } tip, NextTip: { } nextTip }) ready = new(found.Remote!, from, tip, to, nextTip);
            }
            else if (web != null && type is { } host
                && (link = HostLinks.ReviewRequest(web, host, from, to)) != null)
                action = $"Create {HostLinks.RequestName(host)}";
        }
        if (action == null)
            hint = string.Join(' ', new[] { hint, WhyNoLink(web, type, last) }.Where(text => text != null));

        var commits = changes.Commits
            .Select(commit => new PendingRow(commit.Subject, $"{commit.Author} · {commit.ShortId}")).ToArray();
        var more = changes.Count > commits.Length ? $"and {changes.Count - commits.Length:N0} more" : null;
        var copy = changes.Commits.Select(commit => $"- {commit.Subject} ({commit.ShortId})");
        return new()
        {
            Item = item, Column = column, From = from, To = to,
            Title = $"{item.Name}: {Plural(changes.Count, "commit", "commits")} waiting", Count = changes.Count,
            Commits = commits, More = more, Hint = hint, Action = action, Link = link, Ready = ready, Message = message,
            CopyText = string.Join('\n', more == null ? copy : copy.Append(more)), CanCopy = true
        };
    }

    // The commits of the earliest stage that has any the first stage lacks, and the ways to bring them back.
    private ReleaseDetails? DescribeMissing(RepositoryItem item, Workflow workflow, Reading reading, string? message)
    {
        var found = reading.State!;
        var first = found.Stages.FirstOrDefault(stage => stage.Branch != null);
        if (first is not { Branch: { } to, Tip: { } toTip }) return null;
        var gone = Gone(item, reading);
        if (gone.Length == 0)
            return message == null ? null : new()
            {
                Item = item, Column = MissingColumn, Title = $"{item.Name}: nothing missing", To = to,
                From = found.Stages.Last(stage => stage.Branch != null).Branch!, Message = message
            };

        var at = gone.Min(missing => missing.Stage);
        if (found.Stages[at] is not { Branch: { } from, Tip: { } fromTip }) return null;
        var here = gone.Where(missing => missing.Stage == at).Select(missing => missing.Commit).ToArray();
        var one = here.Length == 1;
        var more = new List<string>();
        if (gone.Length > here.Length)
        {
            var rest = gone.Length - here.Length;
            var stages = gone.Select(missing => missing.Stage).Where(stage => stage != at).Distinct().ToArray();
            var where = stages is [var only] ? found.Stages[only].Branch : "later stages";
            more.Add($"{rest:N0} more {(rest == 1 ? "is" : "are")} on {where}.");
        }
        if (!reading.Missing!.Complete)
            more.Add($"Only the newest {MissingCheck.Checked:N0} commits on each stage were checked.");

        var web = found.Web;
        var type = web == null ? null : HostLinks.TypeOf(web, state.Settings.Hosts);
        var hint = (one ? "This change was" : "These changes were")
            + $" made on {from} and never reached {to}, so a later release could undo {(one ? "it" : "them")}. "
            + $"Merge {from} into {to} to keep {(one ? "it" : "them")}.";
        string? action = null;
        Uri? link = null;
        StageMerge? ready = null;
        if (workflow.MoveBy == MoveBy.DirectMerge)
        {
            action = $"Merge into {to}";
            ready = new(found.Remote!, from, fromTip, to, toTip);
        }
        else if (web != null && type is { } host && (link = HostLinks.ReviewRequest(web, host, from, to)) != null)
            action = $"Create {HostLinks.RequestName(host)}";
        if (action == null) hint += " " + WhyNoLink(web, type, false);

        return new()
        {
            Item = item, Column = MissingColumn, From = from, To = to,
            Title = $"{item.Name}: {Plural(here.Length, "commit", "commits")} not on {to}", Count = here.Length,
            Commits = here.Select(commit => new PendingRow(commit.Subject, $"{commit.Author} · {commit.ShortId}", commit.Id))
                .ToArray(),
            More = more.Count == 0 ? null : string.Join(' ', more), Hint = hint, Action = action, Link = link,
            Ready = ready, Message = message, PickOnto = toTip, CanCopy = action == null,
            CopyText = string.Join('\n', here.Select(commit => $"- {commit.Subject} ({commit.ShortId})"))
        };
    }

    private static string WhyNoLink(WebRemote? web, HostType? type, bool release) =>
        web == null ? "The remote is not a web address, so copy the list."
        : type == null ? "RepoLark has no link for this host, so copy the list. Settings > Hosts says what kind of server it is."
        : release && type is not (HostType.GitHub or HostType.GitLab)
            ? $"{RemoteHost.Name(type.Value)} has no new-release page, so copy the list."
            : "RepoLark cannot make a link from this address, so copy the list.";

    [RelayCommand]
    private async Task CopyAsync()
    {
        if (Details is not { } details) return;
        await CopyToClipboard(details.CopyText);
        details.Message = $"Copied {Plural(details.Commits.Count, "commit", "commits")}.";
    }

    [RelayCommand]
    private void NotNeeded(PendingRow row)
    {
        if (!IsIdle || Details is not { } details || row.Id is not { } id) return;
        state.SetNotNeeded(details.Item, id, true);
        Show();
        ShowDetails($"Marked {id[..7]} as not needed on {details.To}.");
        if (Details != null) Details.Skipped = id;
    }

    [RelayCommand]
    private void UndoNotNeeded()
    {
        if (!IsIdle || Details is not { Skipped: { } id } details) return;
        state.SetNotNeeded(details.Item, id, false);
        details.Message = null;
        details.Skipped = null;
        Show();
    }

    [RelayCommand]
    private void StartPick()
    {
        if (!IsIdle || Details is not { CanPick: true } details) return;
        (details.Message, details.Problem, details.ProblemDetail, details.Skipped) = (null, null, null, null);
        (details.Asked, details.Question, details.NameProblem) = (null, null, null);
        // The oldest commit names the branch.
        details.BranchName = $"cherry-pick/{details.Commits[^1].Id![..7]}";
        details.IsPicking = true;
    }

    [RelayCommand]
    private void CancelPick()
    {
        if (Details is { } details) details.IsPicking = false;
    }

    [RelayCommand]
    private async Task PickAsync()
    {
        if (!IsIdle || Details is not { IsPicking: true, PickOnto: { } start } details || !state.IsTrusted(details.Item)
            || state.WorkflowOf(details.Item) is not { } workflow) return;
        var name = details.BranchName?.Trim() ?? "";
        // A branch of a stage's name would put the commits straight on a stage.
        details.NameProblem = !WorkflowRules.IsBranchName(name) || BranchPattern.IsPattern(name)
            ? "Git does not allow a branch with that name."
            : workflow.Stages.Any(stage => BranchPattern.Matches(stage.Branch, name))
                ? $"{name} is a stage. Pick a new branch name." : null;
        if (details.NameProblem != null) return;
        details.IsPicking = false;
        await CherryPick(details.Item, details.Commits.Select(commit => commit.Id!).Reverse().ToArray(), name, start);
    }

    [RelayCommand]
    private async Task ActAsync()
    {
        if (!IsIdle || Details is not { Action: not null } details || !state.IsTrusted(details.Item)) return;
        (details.Message, details.Problem, details.ProblemDetail) = (null, null, null);
        details.Skipped = null;
        if (details.Link is { } link)
        {
            if (!await OpenLink(link)) details.Problem = "Cannot open the browser.";
            return;
        }
        await PrepareMergeAsync(details);
    }

    // Release comparisons can use a different remote from the checked-out branch's upstream.
    private async Task FetchRemoteAsync(RepositoryItem item, string remote, IRemoteSync sync, bool interactive,
        CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var run = state.Activity.Start(OperationKind.Fetch, item.Name, item.Path, stop.Cancel);
        try
        {
            using (await state.Operations.WriteAsync(item, () => state.IsTrusted(item), Lifetime, stop.Token))
            {
                run.Begin();
                await sync.FetchRemoteAsync(item.Repository, remote, state.Settings.PruneOnFetch, interactive, null,
                    stop.Token);
                run.Succeed();
            }
            item.SignInNeeded = false;
            item.FetchedAt = Now();
            state.Fetches.Note(item, remote);
            Fetched(item);
        }
        catch (OperationCanceledException)
        {
            run.Stop();
            throw;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (ex is SyncException { Kind: SyncFailure.SignIn }) item.SignInNeeded = true;
            run.Fail(ex);
            throw;
        }
    }

    // Fetches first, so that the question names what is on the remote now.
    private async Task PrepareMergeAsync(ReleaseDetails details)
    {
        if (details.Ready is not { } merge || Sync() is not { } sync || Reader() is not { } reader
            || state.WorkflowOf(details.Item) is not { } workflow) return;
        var item = details.Item;
        IsIdle = false;
        details.Message = $"Fetching {merge.Remote}…";
        try
        {
            await FetchRemoteAsync(item, merge.Remote, sync, interactive: true, Lifetime);
            await ReadAsync(reader, item, workflow, Lifetime);
        }
        catch (OperationCanceledException)
        {
            details.Message = "Canceled. Nothing was merged.";
            return;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            Fail(details, ex);
            return;
        }
        finally
        {
            IsIdle = true;
        }
        details.Message = null;
        Show();
        if (Details is not { Ready: { } now } shown || shown.Item != item || shown.Column != details.Column) return;
        shown.Asked = now;
        var listed = shown.Count == 1 ? "commit" : $"{shown.Count:N0} commits";
        shown.Question = $"Merge {now.Source} into {now.Target} and push? " + (shown.Column == MissingColumn
            ? $"Everything on {now.Source} that {now.Target} lacks will move, including the {listed} listed above. "
            : $"The {listed} listed above will move, with any merge commits. ") + $"{now.Source} is kept.";
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (!IsIdle || Details is not { Asked: { } merge } details || !state.IsTrusted(details.Item)
            || Sync() is not { } sync || Reader() is not { } reader
            || state.WorkflowOf(details.Item) is not { } workflow) return;
        var item = details.Item;
        (details.Asked, details.Question) = (null, null);
        IsIdle = false;
        details.Message = $"Merging {merge.Source} into {merge.Target}…";
        Status = details.Message;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        using var run = state.Activity.Start(OperationKind.MergeStage, item.Name, item.Path, stop.Cancel);
        try
        {
            run.Begin();
            var done = await sync.MergeStageAsync(item.Repository, merge, true, null, stop.Token);
            if (done) run.Succeed();
            else run.Fail(OperationCause.Changed);
            await ReadAsync(reader, item, workflow, Lifetime);
            IsIdle = true;
            Details = null;
            Show();
            ShowDetails(done ? $"Merged {merge.Source} into {merge.Target} and pushed."
                : $"{merge.Source} or {merge.Target} changed since. Nothing was merged. Look at the list again.");
            if (done) Moved(item);
        }
        catch (OperationCanceledException)
        {
            run.Stop();
            details.Message = $"Canceled. Check {merge.Target} on {merge.Remote} before trying again. The merge may have been pushed.";
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            run.Fail(ex);
            Fail(details, ex);
        }
        finally
        {
            IsIdle = true;
            Status = Compared();
        }
    }

    [RelayCommand]
    private void CancelMerge()
    {
        if (Details is { } details) (details.Asked, details.Question) = (null, null);
    }

    private static void Fail(ReleaseDetails details, Exception ex)
    {
        details.Message = null;
        details.Problem = ex.Message;
        details.ProblemDetail = (ex as GitException)?.Detail;
    }

    private static string Plural(int count, string one, string many) => $"{count:N0} {(count == 1 ? one : many)}";
}
