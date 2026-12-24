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
    public string Name => Item.Name;

    [ObservableProperty]
    public partial string State { get; private set; } = "Waiting";

    [ObservableProperty]
    public partial bool IsDone { get; private set; }

    [ObservableProperty]
    public partial bool IsSkipped { get; private set; }

    [ObservableProperty]
    public partial bool IsFailed { get; private set; }

    // What Git said.
    [ObservableProperty]
    public partial string? Detail { get; private set; }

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
    public string RetryText => $"Fetch {(_missed.Length == 1 ? _missed[0].Name : Count(_missed.Length))} again";

    // One repository may show a sign-in window, as when it is fetched by itself.
    [RelayCommand]
    private Task Retry() => FetchAsync(_missed, interactive: _missed.Length == 1);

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
        if (Start(items, $"Fetching {Count(items.Count)}", pull: false) is not { } sync) return;
        var token = _stop!.Token;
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
            try
            {
                await slots.WaitAsync(token);
                try
                {
                    using var lease = await state.Operations.WriteAsync(row.Item, () => state.IsTrusted(row.Item), token, token);
                    row.Working("Fetching");
                    if (fetched.Count > 0
                        && (await sync.ReadPullStateAsync(row.Item.Repository, token)).Remote is { } remote
                        && fetched.TryGetValue(remote, out var same))
                    {
                        (row.Item.SignInNeeded, row.Item.FetchedAt) = (false, same.Item.FetchedAt);
                        row.Done($"Fetched with {same.Name}");
                        return;
                    }
                    var result = await sync.FetchAsync(row.Item.Repository, prune, interactive, Progress(row, "Fetching"), token);
                    (row.Item.SignInNeeded, row.Item.FetchedAt) = (false, DateTimeOffset.Now);
                    fetched[result.Remote] = row;
                    row.Done(result.PruneSkipped ? "Fetched, kept deleted branches" : "Fetched");
                }
                finally
                {
                    slots.Release();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                row.Skip("Not fetched");
            }
            catch (Exception ex) when (IsFailure(ex))
            {
                Fail(row, ex);
            }
        }
        _missed = Rows.Where(row => !row.IsDone).Select(row => row.Item).ToArray();
        OnPropertyChanged(nameof(RetryText));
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
            if (current < Rows.Count && Step(line) is { } step) Rows[current].Working($"Pulling, {step}");
        }));
        foreach (var item in items)
        {
            if (token.IsCancellationRequested) break;
            try
            {
                using var lease = await state.Operations.WriteAsync(item, () => state.IsTrusted(item), token, token);
                await BulkPull.RunAsync(sync, [item.Repository], state.Settings.PruneOnFetch, done, fetching, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex) when (IsFailure(ex))
            {
                Fail(Rows[current++], ex);
            }
        }
        foreach (var row in Rows.Skip(current)) row.Skip("Not pulled");
        var pulled = Rows.Count(row => row.IsDone);
        var skipped = Rows.Count(row => row.IsSkipped || row.IsFailed);
        End($"Pulled {Count(pulled)}" + (skipped > 0 ? $", skipped {skipped:N0}" : ""), items);
        Report(Title);
    }

    private static void Show(WorkRow row, PullOutcome outcome)
    {
        if (outcome.Pulled is { } count)
        {
            row.Item.SignInNeeded = false;
            row.Done(count == 0 ? "Up to date" : count == 1 ? "1 commit pulled" : $"{count:N0} commits pulled");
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
        }
    }

    private static bool IsFailure(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception;

    private static void Fail(WorkRow row, Exception ex)
    {
        if (ex is SyncException { Kind: SyncFailure.SignIn }) row.Item.SignInNeeded = true;
        row.Fail(ex is SyncException { Kind: SyncFailure.SignIn } ? "Needs you to sign in"
            : ex is SyncException { Kind: SyncFailure.Offline } ? "Cannot reach the remote"
            : "Failed", (ex as GitException)?.Detail ?? ex.Message);
    }

    private IRemoteSync? Start(IReadOnlyList<RepositoryItem> items, string title, bool pull)
    {
        if (IsRunning || items.Count == 0 || Sync() is not { } sync) return null;
        _stop = new();
        _missed = [];
        Rows.Clear();
        foreach (var item in items) Rows.Add(new(item));
        (Title, IsPull, IsRunning, IsOpen) = (title, pull, true, true);
        return sync;
    }

    private void End(string title, IReadOnlyList<RepositoryItem> items)
    {
        (Title, IsRunning) = (title, false);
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
