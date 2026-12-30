using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Looking at what goes out and where, pushing exactly that, and finding out about a push that was cut off.
public partial class WorkspaceView
{
    // Typing a name does not ask Git about every letter.
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(200);

    // What is on screen. A push sends this and nothing newer.
    private PushPlan? _push;
    // Whether the last push of a branch arrived is not known. By branch, until its remote was asked.
    private readonly Dictionary<string, PushRequest> _unsettled = new(StringComparer.Ordinal);
    // The push that is running.
    private PushPlan? _sending;
    // The push that is shown as cut off.
    private PushRequest? _lost;
    // Only the latest question about a destination counts.
    private int _asked;

    private void WirePushReview()
    {
        PushReview.PushRequested += async follow =>
        {
            if (_push is { } plan) await PushAsync(plan, follow);
        };
        PushReview.DestinationChanged += async (remote, target) => await ReplanAsync(remote, target);
        PushReview.ReviewRequested += async () => await ReviewPushAsync(PushReview.Remote, PushReview.Target);
        PushReview.CheckRequested += async () =>
        {
            if (_lost is { } lost) await SettlePushAsync(lost);
        };
        PushReview.CloseRequested += ClosePushReview;
        PushReview.Compare.CommitOpened += async commit => await OpenComparedAsync(commit);
        SizeChanged += (_, _) => PushReview.Fit(Bounds.Height);
    }

    private void ClosePushReview()
    {
        _asked++;
        if (!PushReview.IsVisible) return;
        var focused = PushReview.IsKeyboardFocusWithin;
        (_push, _lost) = (null, null);
        PushReview.IsVisible = false;
        PushReview.Say(null);
        PushReview.Problem.Text = null;
        ShowRefusal();
        if (focused) (SyncButton.IsEnabled ? SyncButton : Fetch).Focus();
    }

    // Another repository was opened.
    private void ForgetPushes()
    {
        _unsettled.Clear();
        ClosePushReview();
    }

    private async Task<PushPlan> PlanPushAsync(Repository repository, string? remote, string? target)
    {
        if (Reader is not IPushPlanner planner) throw new IOException("Nothing can be pushed from here.");
        using var slot = await EnterReadAsync(_lifetime.Token);
        return await planner.PlanPushAsync(repository, remote, target, _lifetime.Token);
    }

    // Shows what there is to push. Contacts nothing, unless the last push of this branch was cut off: then the remote is
    // asked about that one first.
    private async Task StartPushAsync(bool direct = false)
    {
        if (_currentBranch != null && _unsettled.TryGetValue(_currentBranch, out var lost)) await SettlePushAsync(lost);
        else await ReviewPushAsync(direct: direct);
    }

    private async Task ReviewPushAsync(string? remote = null, string? target = null, string? note = null,
        GitException? failure = null, bool direct = false)
    {
        // An open diff can be read again after a write.
        await _reading;
        if (Repository is not { } repository || Sync() == null || _operation != null) return;
        var asked = ++_asked;
        Problem.Text = null;
        try
        {
            var plan = await PlanPushAsync(repository, remote, target);
            if (asked != _asked || Repository != repository || _writing) return;
            if (plan.Commit != _status?.Head || plan.Branch != _currentBranch)
            {
                // What is on screen is out of date.
                Changed(null);
                return;
            }
            if (direct && plan.FollowsTarget && plan.Known != null && IsPlain(plan) && plan.Destination == _status?.Upstream)
            {
                ClosePushReview();
                await PushAsync(plan, follow: false);
                return;
            }
            ShowPlan(plan, first: true);
            PushReview.Say(note);
            if (failure != null) ShowProblem(PushReview.Problem, failure.Message, failure);
            UpdateLayout(); // The first time, the button is not on screen to take the focus until then.
            // The safe answer has the focus.
            PushReview.Cancel.Focus(NavigationMethod.Tab);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            ShowProblem(Problem, ex is RefusedException ? $"Cannot push. {ex.Message}" : "Cannot read what there is to push.", ex);
        }
    }

    private void ShowPlan(PushPlan plan, bool first)
    {
        ClosePullReview();
        (_push, _lost) = (plan, null);
        PushReview.Problem.Text = null;
        PushReview.Open(plan, _refs.All.RemoteBranches.Where(b => b.Remote == plan.Remote.Name).Select(b => b.Name).ToArray(), first);
        UpdatePushReview();
        ShowRefusal();
    }

    // Reads the destination again after another was chosen.
    private async Task ReplanAsync(string remote, string target)
    {
        var asked = ++_asked;
        if (Repository is not { } repository) return;
        try
        {
            await Task.Delay(TypingPause, _lifetime.Token);
            if (asked != _asked) return;
            var plan = await PlanPushAsync(repository, remote, target);
            if (asked != _asked || _push is not { } last || Repository != repository) return;
            // A commit made meanwhile is for the next read to notice, which closes the review.
            if (plan.Commit == last.Commit && plan.Branch == last.Branch) ShowPlan(plan, first: false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _asked) PushReview.ShowTargetProblem(ex is RefusedException ? ex.Message : "Cannot read this destination.");
        }
    }

    // Called when the status or refs were read again while the review is open.
    private void UpdatePushReview()
    {
        if (_status is not { } status || _push == null && _lost == null) return;
        if (LocalView.Conflicts.State is { Operation: not GitOperation.None } || _currentBranch != (_push?.Branch ?? _lost!.Branch)
            // A commit made it a review of something else.
            || _push != null && status.Head != _push.Commit)
        {
            ClosePushReview();
            return;
        }
        if (_push is { Tracking: { } tracking } plan && _refs.All.Commits.GetValueOrDefault(tracking) is { } tip && tip != plan.Known)
            PushReview.ShowMoved();
    }

    // Pushes the reviewed commit once. Returns whether it arrived.
    private async Task<bool> PushAsync(PushPlan plan, bool follow)
    {
        // One that was cut off is looked at first, however this one was asked for.
        if (_unsettled.ContainsKey(plan.Branch))
        {
            await StartPushAsync();
            return false;
        }
        var request = plan.Request(follow);
        var publish = plan.Known == null;
        PushResult? result = null;
        GitException? failure = null;
        _sending = plan;
        var pushed = await NetworkAsync(publish ? OperationKind.Publish : OperationKind.Push,
            publish ? "Publishing the branch…" : "Pushing…", publish ? "Cannot publish the branch." : "Cannot push.",
            async (sync, repository, progress, token) =>
            {
                try
                {
                    var now = await Reader!.ReadAsync(repository, token);
                    if (now.Branch != plan.Branch || now.Head != plan.Commit)
                        throw new RefusedException("The branch changed since you reviewed it. Nothing was pushed.");
                    result = await sync.PushAsync(repository, request, interactive: true, progress, token);
                    return publish ? "Published the branch" : "Pushed";
                }
                catch (OperationCanceledException)
                {
                    // Once it began, it ends in PushLostException instead.
                    Run?.Stop(unchanged: true);
                    throw;
                }
                catch (GitException ex)
                {
                    failure = ex;
                    if (ex is PushLostException)
                    {
                        _unsettled[request.Branch] = request;
                        Run?.Lose();
                    }
                    throw;
                }
            });
        _sending = null;
        if (pushed)
        {
            ClosePushReview();
            ShowFollowing(request, result!);
            return true;
        }
        if (_lifetime.IsCancellationRequested) return false;
        if (failure is PushLostException)
        {
            // The card says it all, and stays until the remote was asked.
            Problem.Text = null;
            ShowLost(request, failure.Detail);
        }
        else if (failure is PushPartlyException) await ReviewPushAsync(request.Remote, request.Target, failure: failure);
        else if (failure is SyncException { Kind: SyncFailure.Refused })
        {
            ClosePushReview();
            if (!plan.FollowsTarget) await ShowRefusedElsewhereAsync(plan, failure);
        }
        return false;
    }

    // The push worked either way, so a branch that does not follow it is only a note.
    private void ShowFollowing(PushRequest request, PushResult result)
    {
        if (!request.Follow || result.Follows) return;
        Problem.Text = $"{request.Branch} was pushed, but it does not follow {request.Destination}.";
        Problem.Detail = result.Problem;
    }

    // The notice under the header is about the branch this one follows. Any other destination, or one that turned out to
    // have commits of its own, is compared in the review.
    private async Task ShowRefusedElsewhereAsync(PushPlan sent, GitException failure)
    {
        if (Repository is not { } repository || _currentBranch != sent.Branch) return;
        try
        {
            // Without another branch to follow, the notice says what there is to say, unless the fetch found more.
            if (!sent.Follows && (await PlanPushAsync(repository, sent.Remote.Name, sent.Target)).Known == sent.Known) return;
        }
        catch (Exception ex) when (ex is OperationCanceledException || IsFailure(ex))
        {
            return;
        }
        await ReviewPushAsync(sent.Remote.Name, sent.Target, failure: failure);
    }

    private void ShowLost(PushRequest request, string? detail)
    {
        if (_currentBranch != request.Branch) return;
        ClosePullReview();
        (_push, _lost) = (null, request);
        PushReview.ShowUnknown(request, detail);
        ShowRefusal();
        UpdateLayout();
        PushReview.Cancel.Focus(NavigationMethod.Tab);
    }

    // Asks the remote whether a push that was cut off arrived. Sends nothing: what is left to push is reviewed again.
    private async Task SettlePushAsync(PushRequest request)
    {
        IReadOnlyList<PushedPlace>? places = null;
        PushResult? followed = null;
        var asked = await NetworkAsync(OperationKind.Fetch, "Checking what is on the remote…",
            "Cannot check the remote, so whether the last push arrived is still unknown.", async (sync, repository, progress, token) =>
            {
                places = await sync.CheckPushAsync(repository, request, interactive: true, progress, token);
                if (request.Follow && places.All(place => place.Arrived == true))
                    followed = await sync.FollowAsync(repository, request, token);
                return $"Checked {request.Remote}";
            });
        if (_lifetime.IsCancellationRequested) return;
        if (!asked || places == null)
        {
            if (_unsettled.ContainsKey(request.Branch)) ShowLost(request, null);
            return;
        }
        _unsettled.Remove(request.Branch);
        ClosePushReview();
        var note = Outcome(request, places);
        var arrived = places.All(place => place.Arrived == true);
        if (_currentBranch == request.Branch && (!arrived || _step?.Kind is SyncKind.Push or SyncKind.Publish))
            await ReviewPushAsync(arrived ? null : request.Remote, arrived ? null : request.Target, note);
        else Tell(note);
        if (followed != null) ShowFollowing(request, followed);
    }

    internal static string Outcome(PushRequest request, IReadOnlyList<PushedPlace> places)
    {
        static string Id(string id) => id[..Math.Min(7, id.Length)];
        string Say(PushedPlace place, string where) => place switch
        {
            { Arrived: true } => $"{where} has {Id(request.Commit)}.",
            { Tip: null } => $"{where} has no branch {request.Target}.",
            { Arrived: null } => $"{where} is at {Id(place.Tip)}, a commit that is not here, so nobody can say.",
            _ => $"{where} is at {Id(place.Tip)}."
        };
        var start = places.All(place => place.Arrived == true) ? "The last push arrived."
            : places.Any(place => place.Arrived != false) ? "The last push may have arrived in part." : "The last push did not arrive.";
        return $"{start} {string.Join(" ", places.Select(place => Say(place, places.Count == 1 ? request.Remote : place.Address)))}";
    }

    // Pushes what a merge or rebase made. The user asked for both in one, unless there is something they did not see.
    private async Task<bool> PushCombinedAsync()
    {
        if (Repository is not { } repository) return false;
        try
        {
            var plan = await PlanPushAsync(repository, null, null);
            if (IsPlain(plan)) return await PushAsync(plan, follow: false);
        }
        catch (Exception ex) when (ex is OperationCanceledException || IsFailure(ex))
        {
            // The review reads it again and says what is wrong.
        }
        await StartPushAsync();
        return false;
    }

    // A plan that a single line can describe. Anything else is for the review.
    private bool IsPlain(PushPlan plan) => plan is { Blocked: null, SeveralAddresses: false }
        && (plan.Known != null || plan.Remotes.Count == 1) && !_unsettled.ContainsKey(plan.Branch)
        && plan.Commit == _status?.Head && plan.Branch == _currentBranch;
}
