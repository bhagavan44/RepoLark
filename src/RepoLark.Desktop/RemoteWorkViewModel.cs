using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What the progress panel says about one repository.
internal sealed partial class WorkRow(RepositoryItem item) : ObservableObject
{
    public RepositoryItem Item { get; } = item;
    public string Name => Plan?.Name ?? Item.Name;
    // What the user reviewed, or null when the repository's own remote is fetched without a review.
    public FetchPlan? Plan { get; init; }
    // Stops this repository alone. Stop in the panel stops them all.
    public required CancellationTokenSource Cancel { get; init; }
    public required OperationRun Run { get; init; }

    [ObservableProperty]
    public partial string State { get; private set; } = "Waiting";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    public partial bool IsDone { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    public partial bool IsSkipped { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    public partial bool IsFailed { get; private set; }

    // Set before the row says how it went.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpen))]
    public partial bool NeedsSignIn { get; set; }

    // In its own tab, a fetch may show a sign-in window.
    public bool CanOpen => Plan != null && NeedsSignIn;

    public bool CanStop => Plan != null && !(IsDone || IsSkipped || IsFailed);

    // What Git said.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Reason))]
    public partial string? Detail { get; private set; }
    // The same, written on the row. After a sign-in that failed, the way on says more.
    public string? Reason => Plan == null || string.IsNullOrWhiteSpace(Detail) ? null
        : NeedsSignIn ? "Open it and fetch it there to sign in." : Detail;

    public void Working(string state) => State = state;
    public void Done(string state) => (State, IsDone) = (state, true);
    public void Skip(string state) => (State, IsSkipped) = (state, true);
    public void Fail(string state, string? detail) => (State, IsFailed, Detail) = (state, true, detail);
}

// Fetch and pull over several repositories, with what happened to each.
internal sealed partial class RemoteWorkViewModel(AppState state) : ObservableObject
{
    private const int ParallelFetches = 4;
    private CancellationTokenSource? _stop;

    // Null until Git is found.
    public Func<IRemoteSync?> Sync { get; set; } = () => null;
    // The repositories that were worked on, to read them again.
    public Action<IReadOnlyList<RepositoryItem>> Finished { get; set; } = _ => { };
    // A line for the status bar.
    public Action<string> Report { get; set; } = _ => { };

    public ObservableCollection<WorkRow> Rows { get; } = [];

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanRetry))]
    public partial bool IsRunning { get; private set; }

    public bool IsIdle => !IsRunning;

    // What the last fetch did not reach. Those it did are left out of another try.
    private RepositoryItem[] _missed = [];

    public bool CanRetry => IsIdle && _missed.Length > 0;
    public string RetryText => _chosen ? $"Try the failed {(_missed.Length == 1 ? "one" : "ones")} again…" : $"Fetch {(_missed.Length == 1 ? _missed[0].Name : Count(_missed.Length))} again";

    // One repository may show a sign-in window, as when it is fetched by itself.
    [RelayCommand]
    private Task Retry() => _chosen ? ReviewMissedAsync() : FetchAsync(_missed, interactive: _missed.Length == 1);

    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    // Said under a pull, which changes the working folder.
    [ObservableProperty]
    public partial bool IsPull { get; private set; }

    private static string Count(int count) => $"{count:N0} {(count == 1 ? "repository" : "repositories")}";

    [RelayCommand]
    private void Stop() => _stop?.Cancel();

    [RelayCommand]
    private void Close()
    {
        if (!IsRunning) IsOpen = false;
    }

    // Only a fetch of one chosen repository may show a sign-in window.
    public async Task FetchAsync(IReadOnlyList<RepositoryItem> items, bool interactive)
    {
        items = items.Where(state.IsTrusted).ToArray();
        await FetchAsync(items, plans: null, interactive);
    }

    // With plans, there is one for each of the items.
    private async Task FetchAsync(IReadOnlyList<RepositoryItem> items, IReadOnlyList<FetchPlan>? plans, bool interactive)
    {
        if (Start(items, $"Fetching {Count(items.Count)}", pull: false, plans) is not { } sync) return;
        var prune = state.Settings.PruneOnFetch;
        using var slots = new SemaphoreSlim(ParallelFetches);
        // Linked worktrees share what a fetch brings in, so each remote is asked once for all of them.
        var paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        await Task.WhenAll(Rows.GroupBy(row => row.Item.Target?.CommonDirectory ?? row.Item.Path, paths).Select(async shared =>
        {
            var fetched = new Dictionary<string, WorkRow>();
            foreach (var row in shared) await FetchRowAsync(row, fetched);
        }));

        async Task FetchRowAsync(WorkRow row, Dictionary<string, WorkRow> fetched)
        {
            var own = row.Cancel.Token;
            try
            {
                await slots.WaitAsync(own);
                try
                {
                    using var lease = await state.Operations.WriteAsync(row.Item, () => state.IsTrusted(row.Item) && IsAsReviewed(row), own, own);
                    row.Run.Begin();
                    row.Working("Fetching");
                    if (row.Plan is { } plan)
                    {
                        await FetchChosenAsync(sync, row, plan, prune, interactive, own);
                        return;
                    }
                    if (fetched.Count > 0
                        && (await sync.ReadPullStateAsync(row.Item.Repository, own)).Remote is { } remote
                        && fetched.TryGetValue(remote, out var same))
                    {
                        (row.Item.SignInNeeded, row.Item.FetchedAt) = (false, same.Item.FetchedAt);
                        row.Done($"Fetched with {same.Name}");
                        row.Run.Succeed();
                        return;
                    }
                    var result = await sync.FetchAsync(row.Item.Repository, prune, interactive, Progress(row, "Fetching"), own);
                    (row.Item.SignInNeeded, row.Item.FetchedAt) = (false, DateTimeOffset.Now);
                    state.Fetches.Note(row.Item, result.Remote);
                    fetched[result.Remote] = row;
                    row.Done(result.PruneSkipped ? "Fetched, kept deleted branches" : "Fetched");
                    row.Run.Succeed();
                }
                finally
                {
                    slots.Release();
                }
            }
            catch (OperationCanceledException) when (own.IsCancellationRequested)
            {
                row.Skip(row.Plan == null ? "Not fetched" : row.Run.Latest.Began ? "Canceled" : "Not started");
                row.Run.Stop();
            }
            catch (Exception ex) when (IsFailure(ex))
            {
                Fail(row, ex);
            }
        }
        _missed = Rows.Where(row => !row.IsDone).Select(row => row.Item).ToArray();
        OnPropertyChanged(nameof(RetryText));
        if (plans != null)
        {
            EndChosen();
            return;
        }
        var done = Rows.Count(row => row.IsDone);
        End(done == items.Count ? $"Fetched {Count(done)}" : $"Fetched {done:N0} of {Count(items.Count)}", items);
        var missed = Rows.Where(row => !row.IsDone).Select(row => row.Name).ToArray();
        Report($"Fetched at {DateTime.Now:t}" + (missed.Length == 0 ? "" : $", except {string.Join(", ", missed)}"));
    }

    public async Task PullAsync(IReadOnlyList<RepositoryItem> items)
    {
        items = items.Where(state.IsTrusted).ToArray();
        if (Start(items, $"Pulling {Count(items.Count)}", pull: true) is not { } sync) return;
        var token = _stop!.Token;
        var current = 0;
        Rows[0].Working("Pulling");
        var done = new Outcomes(outcome =>
        {
            Show(Rows[current], outcome);
            if (++current < Rows.Count && !token.IsCancellationRequested) Rows[current].Working("Pulling");
        });
        var context = SynchronizationContext.Current;
        var fetching = new Lines(line => Post(context, () =>
        {
            if (current >= Rows.Count) return;
            Rows[current].Run.Report(line);
            if (Step(line) is { } step) Rows[current].Working($"Pulling, {step}");
        }));
        foreach (var item in items)
        {
            if (token.IsCancellationRequested) break;
            var row = Rows[current];
            var own = row.Cancel.Token;
            try
            {
                using var lease = await state.Operations.WriteAsync(item, () => state.IsTrusted(item), own, own);
                row.Run.Begin();
                var outcomes = await BulkPull.RunAsync(sync, [item.Repository], state.Settings.PruneOnFetch, done, fetching, own);
                if (outcomes[0].Fetched is { } remote)
                {
                    item.FetchedAt = DateTimeOffset.Now;
                    state.Fetches.Note(item, remote);
                }
            }
            catch (OperationCanceledException) when (own.IsCancellationRequested) { }
            catch (Exception ex) when (IsFailure(ex))
            {
                Fail(Rows[current++], ex);
            }
            if (token.IsCancellationRequested) break;
            // Canceled by itself, so the others go on.
            if (current < Rows.Count && Rows[current] == row)
            {
                NotPulled(row);
                if (++current < Rows.Count) Rows[current].Working("Pulling");
            }
        }
        foreach (var row in Rows.Skip(current)) NotPulled(row);
        var pulled = Rows.Count(row => row.IsDone);
        var skipped = Rows.Count(row => row.IsSkipped || row.IsFailed);
        End($"Pulled {Count(pulled)}" + (skipped > 0 ? $", skipped {skipped:N0}" : ""), items);
        Report(Title);
    }

    private static void NotPulled(WorkRow row)
    {
        row.Skip("Not pulled");
        row.Run.Stop();
    }

    private static void Show(WorkRow row, PullOutcome outcome)
    {
        if (outcome.Pulled is { } count)
        {
            row.Item.SignInNeeded = false;
            row.Done(count == 0 ? "Up to date" : count == 1 ? "1 commit pulled" : $"{count:N0} commits pulled");
            row.Run.Succeed();
        }
        else if (outcome.Failed is { } failed) Fail(row, failed);
        else if (outcome.Skipped is { } reason)
        {
            if (reason == PullSkip.SignIn) row.Item.SignInNeeded = true;
            row.Skip("Skipped, " + reason switch
            {
                PullSkip.Detached => "no branch is checked out",
                PullSkip.InProgress => "a merge or rebase is unfinished",
                PullSkip.NoUpstream => "has no upstream",
                PullSkip.LocalUpstream => "follows a local branch",
                PullSkip.NoRemote => "has no remote to fetch from",
                PullSkip.UpstreamGone => "its upstream is gone",
                PullSkip.Uncommitted => "has uncommitted changes",
                PullSkip.Diverged => "has diverged",
                PullSkip.SignIn => "needs you to sign in",
                _ => "changed while pulling"
            });
            row.Run.Fail(reason == PullSkip.SignIn ? OperationCause.SignIn : OperationCause.Skipped);
        }
    }

    private static bool IsFailure(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception;

    private static void Fail(WorkRow row, Exception ex)
    {
        if (ex is SyncException { Kind: SyncFailure.SignIn }) row.Item.SignInNeeded = row.NeedsSignIn = true;
        row.Fail(row.NeedsSignIn ? row.Plan == null ? "Needs you to sign in" : "Sign-in needed"
            : row.Plan != null && ex is RepositoryRefusedException ? "Changed since the review"
            : ex is SyncException { Kind: SyncFailure.Offline } ? "Cannot reach the remote"
            : "Failed", (ex as GitException)?.Detail ?? ex.Message);
        row.Run.Fail(ex);
    }

    private IRemoteSync? Start(IReadOnlyList<RepositoryItem> items, string title, bool pull,
        IReadOnlyList<FetchPlan>? plans = null)
    {
        if (IsRunning || items.Count == 0 || Sync() is not { } sync) return null;
        _stop = new();
        _missed = [];
        _chosen = plans != null;
        Rows.Clear();
        foreach (var (index, item) in items.Index())
        {
            var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            Rows.Add(new(item)
            {
                Cancel = stop,
                Plan = plans?[index],
                Run = state.Activity.Start(pull ? OperationKind.Pull : OperationKind.Fetch, item.Name, item.Path, stop.Cancel)
            });
        }
        OnPropertyChanged(nameof(StopText));
        (Title, IsPull, IsRunning, IsOpen) = (title, pull, true, true);
        return sync;
    }

    private void End(string title, IReadOnlyList<RepositoryItem> items)
    {
        (Title, IsRunning) = (title, false);
        foreach (var row in Rows)
        {
            row.Run.Dispose();
            row.Cancel.Dispose();
        }
        _stop?.Dispose();
        _stop = null;
        Finished(items);
    }

    // Git counts its work as "(7/12)".
    private static string? Step(string line) => Counted().Match(line) is { Success: true } found
        ? $"{found.Groups[1].Value} of {found.Groups[2].Value}" : null;

    [GeneratedRegex(@"\((\d+)/(\d+)\)")]
    private static partial Regex Counted();

    private static IProgress<string> Progress(WorkRow row, string verb)
    {
        var context = SynchronizationContext.Current;
        // A line can arrive after the fetch ended, when the row already says how it went.
        return new Lines(line => Post(context, () =>
        {
            row.Run.Report(line);
            if (Step(line) is { } step && !row.IsDone && !row.IsFailed && !row.IsSkipped) row.Working($"{verb}, {step}");
        }));
    }

    private static void Post(SynchronizationContext? context, Action action)
    {
        if (context == null) action();
        else context.Post(_ => action(), null);
    }

    // Reports at once, unlike Progress<T>, so an outcome is on its row before the next one starts.
    private sealed class Lines(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private sealed class Outcomes(Action<PullOutcome> report) : IProgress<PullOutcome>
    {
        public void Report(PullOutcome value) => report(value);
    }
}
