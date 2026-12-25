using RepoLark.Core;

namespace RepoLark.Desktop;

// Fetching what the user chose and reviewed. It runs as every other fetch here does, and ends with a result for each.
internal sealed partial class RemoteWorkViewModel
{
    // Whether the rows come from a review.
    private bool _chosen;
    public bool IsChosen => _chosen;

    public Func<IRemoteReader?> Remotes { get; set; } = () => null;
    // Asks the user to review what the last fetch did not reach.
    public Func<IReadOnlyList<FetchPlan>, Task> ReviewAgain { get; set; } = _ => Task.CompletedTask;

    public string StopText => _chosen && Rows.Count > 1 ? "Stop all" : "Stop";

    // A fetch of one may show a sign-in window, as in its own tab. Several never do.
    public Task FetchAsync(IReadOnlyList<FetchPlan> plans) =>
        FetchAsync(plans.Select(plan => plan.Item).ToArray(), plans, interactive: plans.Count == 1);

    // Stops this one alone.
    public void StopRow(WorkRow row)
    {
        if (row.CanStop) state.Activity.Cancel(row.Run.Latest.Id);
    }

    // Git stops in a repository that is no longer trusted. The others go on when each was chosen for itself.
    public void Leave(RepositoryItem item)
    {
        if (!_chosen) Stop();
        else foreach (var row in Rows.Where(row => row.Item == item).ToArray()) StopRow(row);
    }

    private Task ReviewMissedAsync() => ReviewAgain(Rows.Where(row => !row.IsDone).Select(row => row.Plan!).ToArray());

    // The folder may lead to another repository that is trusted as well. That one was not reviewed.
    private static bool IsAsReviewed(WorkRow row) => row.Plan == null || row.Plan.Target == row.Item.Target;

    // Runs under the write lease of the repository.
    private async Task FetchChosenAsync(IRemoteSync sync, WorkRow row, FetchPlan plan, bool prune, bool interactive, CancellationToken token)
    {
        var item = row.Item;
        // Git follows the config as it is now, so a remote that was given another address would be asked unseen.
        var now = Remotes() is { } reader ? await reader.RemotesAsync(item.Repository, token) : [];
        if (!plan.Matches(now.FirstOrDefault(remote => remote.Name == plan.Remote.Name)))
            throw new RepositoryRefusedException($"The address of {plan.Remote.Name} changed. Review it again before fetching.");
        await sync.FetchRemoteAsync(item.Repository, plan.Remote.Name, prune, interactive, Progress(row, "Fetching"), token);
        item.SignInNeeded = false;
        state.Fetches.Note(item, plan.Remote.Name);
        await MarkFetchedAsync(sync, plan, token);
        row.Done("Fetched");
        row.Run.Succeed();
    }

    // The time beside a repository is that of the remote it follows. Every worktree got what the fetch brought in.
    private async Task MarkFetchedAsync(IRemoteSync sync, FetchPlan plan, CancellationToken token)
    {
        var at = DateTimeOffset.Now;
        foreach (var item in state.Repositories.Where(item => item == plan.Item
            || item.Target is { } target && target.CommonDirectory == plan.Target?.CommonDirectory).ToArray())
        {
            try
            {
                if (plan.IsOnlyRemote || (item == plan.Item ? plan.Remote.IsDefault : state.IsTrusted(item)
                    && (await sync.ReadPullStateAsync(item.Repository, token)).Remote == plan.Remote.Name)) item.FetchedAt = at;
            }
            catch (Exception ex) when (IsFailure(ex) || ex is OperationCanceledException)
            {
                // The fetch itself is done.
            }
        }
    }

    private void EndChosen()
    {
        var sorted = Rows.OrderBy(row => row.NeedsSignIn ? 0 : row.IsFailed ? 1 : row.IsSkipped ? 2 : 3).ToArray();
        for (var i = 0; i < sorted.Length; i++)
            if (Rows[i] != sorted[i]) Rows.Move(Rows.IndexOf(sorted[i]), i);
        var done = Rows.Count(row => row.IsDone);
        var others = Rows.Where(row => !row.IsDone).GroupBy(row => row.State).Select(group => $"{group.Count():N0} {group.Key switch
        {
            "Sign-in needed" => group.Count() == 1 ? "needs you to sign in" : "need you to sign in",
            "Cannot reach the remote" => "could not be reached",
            "Changed since the review" => "changed since the review",
            "Canceled" => "canceled",
            "Not started" => "not started",
            _ => "failed"
        }}").ToArray();
        End(others.Length == 0 ? $"Fetched {Count(done)}"
            : $"Fetched {done:N0} of {Count(Rows.Count)}: {string.Join(", ", others)}", Rows.SelectMany(row => row.Plan!.Entries).ToArray());
        Report(Title);
    }
}
