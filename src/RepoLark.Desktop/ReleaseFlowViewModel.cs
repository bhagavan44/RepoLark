using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal sealed record HeadCell(string Text);

internal sealed record NameCell(string Name, string Path);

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

internal sealed record ReleaseRow(RepositoryItem Item, int Columns, IReadOnlyList<object> Cells);

internal sealed record ReleaseGroup(string Id, string Name, IReadOnlyList<PathStep> Path, int Columns,
    IReadOnlyList<HeadCell> Header, IReadOnlyList<ReleaseRow> Rows)
{
    // Narrower than this and the counts no longer fit, so the table scrolls sideways.
    public double MinWidth => 330 + Columns * 130;
    public string EditName => $"Edit {Name}";
}

// Kept for the life of the page, so that the list showing them keeps its selection.
internal sealed partial class BoardFilter(string label) : ObservableObject
{
    public string Label { get; } = label;

    [ObservableProperty]
    public partial int Count { get; set; }
}

internal sealed record PendingRow(string Subject, string Byline);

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
    public bool CanCopy => Commits.Count > 0;

    // Set while a direct merge waits for a yes.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking), nameof(ShowsAction))]
    public partial string? Question { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial string? Problem { get; set; }

    [ObservableProperty]
    public partial string? ProblemDetail { get; set; }

    public StageMerge? Asked { get; set; }
    public bool IsAsking => Question != null;
    public bool ShowsAction => Action != null && Question == null;
}

// The Release flow page: what waits at each stage of each repository's workflow.
internal sealed partial class ReleaseFlowViewModel(AppState state) : ObservableObject
{
    private const int ParallelReads = 4;

    // What the last comparison of a repository found, or why there is nothing.
    private sealed record Reading(Workflow Workflow, ReleaseState? State, string? Error, string? Detail);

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
    // Ends a merge when the window closes.
    public CancellationToken Lifetime { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ReleaseGroup> Groups { get; private set; } = [];

    public IReadOnlyList<BoardFilter> Filters { get; } = [new("All"), new("Past limit")];

    // 0 is every repository, 1 those past a limit.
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

    // False while a direct merge is fetching or merging.
    [ObservableProperty]
    public partial bool IsIdle { get; private set; } = true;

    partial void OnFilterIndexChanged(int value)
    {
        if (value >= 0) Show();
    }

    private IEnumerable<(RepositoryItem Item, Workflow Workflow)> Followers() => state.Repositories
        .Select(item => (Item: item, Workflow: state.WorkflowOf(item)!))
        .Where(pair => pair.Workflow != null);

    // Compares every repository that follows a workflow. It reads what was last fetched, and changes nothing.
    public async Task LoadAsync()
    {
        _load?.Cancel();
        var load = _load = new();
        var token = load.Token;
        Show();
        if (Reader() is not { } reader) return;
        var all = Followers().Where(pair => state.IsTrusted(pair.Item)).ToArray();
        Status = all.Length == 0 ? "" : $"Comparing {Plural(all.Length, "repository", "repositories")}…";
        using var slots = new SemaphoreSlim(ParallelReads);
        await Task.WhenAll(all.Select(async pair =>
        {
            await slots.WaitAsync(token);
            try
            {
                await ReadAsync(reader, pair.Item, pair.Workflow, token);
                if (!token.IsCancellationRequested) Show();
            }
            finally
            {
                slots.Release();
            }
        }));
        if (!token.IsCancellationRequested) Status = Compared();
    }

    private async Task ReadAsync(IReleaseReader reader, RepositoryItem item, Workflow workflow, CancellationToken token)
    {
        try
        {
            var found = await reader.ReleaseStateAsync(item.Repository, workflow, token);
            _read[item.Path] = new(workflow, found, null, null);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            _read[item.Path] = new(workflow, null, "Cannot compare this repository.",
                (ex as GitException)?.Detail is { Length: > 0 } detail ? detail : ex.Message);
        }
    }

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
        var followers = Followers().ToArray();
        var late = 0;
        var groups = new List<ReleaseGroup>();
        foreach (var workflow in state.Workflows)
        {
            var rows = new List<ReleaseRow>();
            foreach (var (item, _) in followers.Where(pair => pair.Workflow.Id == workflow.Id)
                         .OrderBy(pair => pair.Item.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var row = Row(item, workflow, Of(item, workflow));
                var isLate = row.Cells.OfType<CountCell>().Any(cell => cell.IsLate);
                if (isLate) late++;
                if (FilterIndex != 1 || isLate) rows.Add(row);
            }
            if (rows.Count > 0) groups.Add(Group(workflow, rows));
        }
        Groups = groups;

        (Filters[0].Count, Filters[1].Count) = (followers.Length, late);
        EmptyText = groups.Count > 0 ? null
            : followers.Length == 0 ? "No repository follows a workflow yet." : "No repository is past a limit.";
        var loose = state.Repositories.Where(item => state.WorkflowOf(item) == null).Select(item => item.Name)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        LooseTitle = loose.Length == 0 ? null
            : $"{Plural(loose.Length, "repository", "repositories")} without a workflow.";
        LooseNames = string.Join(", ", loose.Take(8)) + (loose.Length > 8 ? $" and {loose.Length - 8:N0} more" : "");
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
        var cells = new List<object> { new NameCell(item.Name, item.Path) };
        var found = reading?.State;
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
        if (!IsIdle || !cell.HasCount) return;
        _selected = (cell.Item.Path, cell.Column);
        foreach (var other in Groups.SelectMany(g => g.Rows).SelectMany(r => r.Cells).OfType<CountCell>())
            other.IsSelected = other.Item == cell.Item && other.Column == cell.Column;
        Details = null;
        ShowDetails();
    }

    // Builds the side panel for the selected count. What it was asking or saying stays with it.
    private void ShowDetails(string? message = null)
    {
        var before = Details;
        Details = _selected is var (path, column)
            && Followers().FirstOrDefault(pair => pair.Item.Path == path) is ({ } item, { } workflow)
            && Of(item, workflow)?.State is { } found && column < ColumnCount(workflow)
                ? Describe(item, workflow, found, column, message ?? before?.Message) : null;
        if (before == null || Details == null || before.Item != Details.Item || before.Column != Details.Column) return;
        if (before.Asked != null && before.Asked == Details.Ready)
            (Details.Asked, Details.Question) = (before.Asked, before.Question);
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
            CopyText = string.Join('\n', more == null ? copy : copy.Append(more))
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
    private async Task ActAsync()
    {
        if (!IsIdle || Details is not { Action: not null } details || !state.IsTrusted(details.Item)) return;
        (details.Message, details.Problem, details.ProblemDetail) = (null, null, null);
        if (details.Link is { } link)
        {
            if (!await OpenLink(link)) details.Problem = "Cannot open the browser.";
            return;
        }
        await PrepareMergeAsync(details);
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
            await sync.FetchRemoteAsync(item.Repository, merge.Remote, state.Settings.PruneOnFetch, true, null, Lifetime);
            item.FetchedAt = Now();
            await ReadAsync(reader, item, workflow, Lifetime);
        }
        catch (OperationCanceledException)
        {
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
        shown.Question = $"Merge {now.Source} into {now.Target} and push? "
            + (shown.Count == 1 ? "The commit" : $"The {shown.Count:N0} commits")
            + $" listed above will move, with any merge commits. {now.Source} is kept.";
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
        try
        {
            var done = await sync.MergeStageAsync(item.Repository, merge, true, null, Lifetime);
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
        }
        catch (Exception ex) when (IsFailure(ex))
        {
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
