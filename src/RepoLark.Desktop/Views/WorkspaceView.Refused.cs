using RepoLark.Core;

namespace RepoLark.Desktop;

// A push the remote turned down, and what can be done about it.
public partial class WorkspaceView
{
    // Behind is set once the remote was seen to have commits, after which the notice goes when they arrive.
    private sealed record Refusal(string Branch, string Remote, bool Behind);

    // What the open list or question was built from. A replacement is made against exactly this.
    private sealed record Listed(PullState State, bool Confirming);

    private Refusal? _refusal;
    private Listed? _listed;
    // The remote branch that is never replaced, as far as the last read knows, such as origin/main.
    private string? _defaultBranch;

    internal Func<bool> MayReplace { get; set; } = () => false;

    private void WireRefusal()
    {
        Refused.PullRequested += async () => await SyncAsync(Refused.Pull);
        Refused.SeeRequested += async () =>
        {
            if (_listed == null) await ListIncomingAsync(confirming: false);
            else CloseList();
        };
        Refused.ReplaceRequested += async () => await ListIncomingAsync(confirming: true);
        Refused.ConfirmRequested += async () => await ReplaceCommitsAsync();
        Refused.CancelRequested += CloseList;
    }

    private void ForgetRefusal()
    {
        _refusal = null;
        _listed = null;
        Refused.Collapse();
        Refused.Problem.Text = null;
        Refused.IsVisible = false;
    }

    private void CloseList()
    {
        _listed = null;
        Refused.Collapse();
        ShowRefusal();
    }

    // Fetches once, so that the notice can say what the remote has. Nothing is pushed again.
    private async Task NoteRefusalAsync(IRemoteSync sync, Repository repository, string message,
        IProgress<string> progress, CancellationToken token)
    {
        var remote = "The remote";
        try
        {
            Report("Checking what is on the remote…");
            if (_sending?.Remote is { IsDefault: false } sent)
                await sync.FetchRemoteAsync(repository, remote = sent.Name, Prune(), interactive: false, progress, token);
            else remote = (await sync.FetchAsync(repository, Prune(), interactive: false, progress, token)).Remote;
            NoteFetched(remote);
            Run?.Succeed();
        }
        catch (OperationCanceledException)
        {
            Run?.Stop();
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            Run?.Fail(ex);
            // The refusal is shown either way.
        }
        ForgetRefusal();
        // One that did not go to the branch this one follows is shown in the review.
        if (_sending is { Follows: true, FollowsTarget: false }) return;
        _refusal = new(_status!.Branch, remote, Behind: false);
        Refused.ShowMessage(message);
    }

    internal void ShowRefusal()
    {
        if (_status != null) ShowRefusal(_status);
    }

    private void ShowRefusal(RepositoryStatus status)
    {
        if (_refusal is { } last && (status.Branch != last.Branch || status.Ahead == 0 || last.Behind && status.Behind == 0))
            ForgetRefusal();
        // The conflict screen takes over while something is stopped part way, and a review while it is open.
        Refused.IsVisible = _refusal != null && _review == null && _push == null && _lost == null && _merge == null && _amend == null
            && _reset == null && _edit == null && LocalView.Conflicts.State is not { Operation: not GitOperation.None };
        if (_refusal == null) return;

        var behind = status.Behind ?? 0;
        var ahead = status.Ahead ?? 0;
        var remote = _refusal.Remote;
        if (behind > 0) _refusal = _refusal with { Behind = true };
        var mayReplace = behind > 0 && ahead > 0 && MayReplace() && status.Upstream != _defaultBranch
            && ProtectedBranch(status) == null;
        // A list that is no longer what the remote has, or a question that may no longer be asked, is closed.
        if (_listed is { } open && (open.State.Head != status.Head || open.State.Behind != behind
                || open.Confirming && !mayReplace))
        {
            _listed = null;
            Refused.Collapse();
        }

        var confirming = _listed?.Confirming == true;
        Refused.Title.Text = behind > 0 ? $"{remote} has {Count(behind)} you don't have" : $"{remote} refused the push";
        var safe = ahead == 1 ? "Your commit is" : ahead > 1 ? $"Your {ahead:N0} commits are" : "Your commits are";
        // Why pulling is off, when it is.
        var blocked = behind > 0 && _step is not { Kind: SyncKind.Integrate } ? _step?.Why : null;
        Refused.Body.Text = $"Nothing was pushed. {safe} still safe on this computer."
            + (blocked == null ? "" : $" {blocked}");
        // The question takes the place of Git's message, so that the commits it is about have room.
        Refused.Said.IsVisible = !confirming && !string.IsNullOrEmpty(Refused.Message.Text);
        Refused.Question.IsVisible = confirming;
        Refused.Question.Text = confirming
            ? $"Replace {Count(behind)} on {status.Upstream} with your {Count(ahead)}? "
              + $"{(behind == 1 ? "It" : "They")} will no longer be on {remote}. A copy is kept on this computer."
            : null;

        Refused.Pull.IsVisible = behind > 0 && !confirming;
        Refused.Pull.IsEnabled = blocked == null;
        Refused.See.IsVisible = behind > 0 && !confirming;
        Refused.See.Content = _listed != null ? "Hide commits" : behind == 1 ? "See the commit" : $"See the {behind:N0} commits";
        Refused.Replace.IsVisible = mayReplace && !confirming;
        Refused.Replace.Content = $"Replace commits on {remote}…";
        Refused.Confirm.IsVisible = Refused.Cancel.IsVisible = confirming;
        Refused.Confirm.Content = $"Replace {Count(behind)}";
    }

    private static string Count(int commits) => commits == 1 ? "1 commit" : $"{commits:N0} commits";

    private async Task ListIncomingAsync(bool confirming)
    {
        if (Sync() is not { } sync || Reader == null || Repository is not { } repository || _status is not { } status) return;
        Refused.Problem.Text = null;
        try
        {
            var state = await sync.ReadPullStateAsync(repository, _lifetime.Token);
            if (state is not { Head: not null, UpstreamHead: not null } || state.Head != status.Head
                || state.Behind != (status.Behind ?? 0))
            {
                // What is on screen is out of date.
                Changed(null);
                return;
            }
            var commits = await Reader.IncomingAsync(repository, state.Head, state.UpstreamHead, _lifetime.Token);
            if (Repository != repository || _refusal == null) return;
            _listed = new(state, confirming);
            Refused.ShowList(commits, state.Behind);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            ShowProblem(Refused.Problem, "Cannot read the commits.", ex);
        }
        ShowRefusal();
    }

    private async Task ReplaceCommitsAsync()
    {
        if (_listed is not { Confirming: true, State: var state } || !MayReplace()) return;
        CloseList();
        await NetworkAsync(OperationKind.ReplaceCommits, "Replacing the commits…", "Cannot replace the commits. Nothing was changed on the remote.",
            async (sync, repository, progress, token) =>
                await sync.ReplaceAsync(repository, state, interactive: true, progress, token)
                    ? "Replaced. The old commits are kept under refs/repolark/replaced"
                    : throw new IOException("The repository changed. Look at the commits again."));
    }
}
