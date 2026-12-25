using RepoLark.Core;

namespace RepoLark.Desktop;

// Finding commits that no branch has any more, and bringing one back as a new branch. HEAD and the files stay as they are.
public partial class WorkspaceView
{
    private const string KeptEmpty = "RepoLark keeps nothing here. When you amend a commit, edit commits, reset a branch or replace commits on a remote, the old ones are listed here.";
    // Only the latest read is shown.
    private int _logs;
    private RefLogCursor? _olderLog;
    // The commit that entries are compared with.
    private Commit? _logHead;
    private RepositoryRefs? _logRefs;

    // Null takes the reader and the writer, which can do this when they are Git's.
    internal IRecoveryReader? RecoveryReader { get; set; }
    internal IRecoveryKeeper? RecoveryKeeper { get; set; }

    private IRecoveryReader? Logs => RecoveryReader ?? Reader as IRecoveryReader;
    private IRecoveryKeeper? Keeper => Writer == null ? null : RecoveryKeeper ?? Writer as IRecoveryKeeper;

    private void WireRecover()
    {
        var recover = HistoryView.Recover;
        HistoryView.RecoverRequested += async () => await OpenRecoverAsync();
        Branches.RecoverRequested += async () => await OpenRecoverAsync();
        HistoryView.RecoverClosed += async () =>
        {
            _logs++;
            // The history was not read yet when this was opened from another view.
            if (HistoryView.IsVisible && _history is { Rows.Count: 0, HasMore: true } && Repository is { } repository)
                await LoadAsync(repository, historyOnly: true);
        };
        recover.LeaveRequested += () =>
        {
            HistoryView.CloseRecover();
            HistoryView.History.Focus();
        };
        recover.SourceChosen += async () => await ReadLogAsync();
        recover.MoreRequested += async () => await ReadLogAsync(_olderLog);
        recover.RowSelected += async row => await PreviewAsync(row);
        recover.RestoreRequested += async row =>
        {
            await _reading;
            if (row == recover.Selected) AskForBranch(new(row.Id), row.Commit!.Subject, recover.Restore, switching: false);
        };
        recover.RemoveRequested += AskToRemove;
    }

    internal async Task OpenRecoverAsync()
    {
        await _reading;
        if (_operation != null || Logs == null || Repository == null || _lifetime.IsCancellationRequested) return;
        SetSources();
        Show(View.History);
        HistoryView.OpenRecover();
        await ReadLogAsync();
    }

    private void SetSources()
    {
        _logRefs = _refs.All;
        HistoryView.Recover.CanWrite = Writer != null;
        HistoryView.Recover.Resets = ResetName;
        HistoryView.Recover.SetSources(
        [
            new("HEAD in this working tree", "HEAD"), new("Kept by RepoLark", null),
            .. _refs.All.Branches.OrderByDescending(name => name == _currentBranch).Select(name => new RecoverSource($"Branch {name}", "refs/heads/" + name))
        ]);
    }

    // Called when the status or refs were read again. A commit or a new branch changes what is lost.
    private async void UpdateRecover()
    {
        HistoryView.CanRecover = Branches.RecoverButton.IsVisible = Logs != null;
        if (!HistoryView.Recovering || ReferenceEquals(_logRefs, _refs.All)) return;
        SetSources();
        await ReadLogAsync();
    }

    // Reads from the newest entry, or adds the page after the ones on screen.
    private async Task ReadLogAsync(RefLogCursor? from = null)
    {
        var recover = HistoryView.Recover;
        if (Logs is not { } logs || Repository is not { } repository || recover.Source is not { } source) return;
        var asked = ++_logs;
        if (from == null)
        {
            HistoryView.ClosePreview();
            recover.Begin();
        }
        else recover.Problem.Text = null;
        recover.More.IsEnabled = false;
        bool Current() => asked == _logs && Repository == repository && !_lifetime.IsCancellationRequested;
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            if (!Current()) return;
            // Both say what HEAD is at.
            var page = await logs.LogAsync(repository, source.Reference ?? "HEAD", from, _lifetime.Token);
            var kept = source.Reference == null ? await logs.KeptAsync(repository, _lifetime.Token) : null;
            if (!Current()) return;
            _logHead = page.Head;
            _olderLog = kept == null ? page.Next : null;
            if (kept != null) recover.Add(kept.Select(RecoverRow.Of), more: false, KeptEmpty);
            else recover.Add(page.Entries.Select(RecoverRow.Of), page.Next != null, Nothing(page.State, source.Reference == "HEAD"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (Current())
                recover.Fail(ex is RefusedException or RepositoryRefusedException ? ex.Message : "Cannot read Git's log. Refresh to try again.",
                    (ex as GitException)?.Detail);
        }
        finally
        {
            if (asked == _logs) recover.More.IsEnabled = true;
        }
    }

    private static string Nothing(RefLogState state, bool head) => state switch
    {
        RefLogState.Off => "There is no log here, because Git is set not to keep one (core.logAllRefUpdates).",
        RefLogState.None => $"Git has not kept a log of {(head ? "HEAD" : "this branch")}.",
        RefLogState.Unsupported => "This repository keeps its logs in a format that RepoLark cannot read. In a terminal, git reflog lists them.",
        _ => "Every entry in this log has expired or was removed."
    };

    private async Task PreviewAsync(RecoverRow row)
    {
        var recover = HistoryView.Recover;
        // A click can come while the one before is still read.
        await _reading;
        if (row != recover.Selected || !HistoryView.Recovering) return;
        HistoryView.ClosePreview();
        if (row.Commit is not { } commit) return;
        if (_operation != null)
        {
            recover.Deselect();
            return;
        }
        HistoryView.Preview(commit, _logHead);
        await _reading;
        if (row != recover.Selected) return;
        // A commit of its own would offer to be reverted or copied from here.
        if (HistoryView.Details.IsVisible) HistoryView.Details.SetTargets([], canWrite: false);
        else recover.Deselect(); // Selecting it again tries again.
    }

    private void AskToRemove(RecoverRow row)
    {
        if (Keeper == null || row.Kept is not { } kept || IsBusy) return;
        Ask($"Stop keeping {row.Id[..8]}{(row.Commit is { } commit ? $", {commit.Subject}" : "")}? " + (row.Keeper switch
            {
                CommitKeeper.Ref => "A branch, tag or other ref still leads to it.",
                CommitKeeper.Gone => "Git no longer has the commit.",
                _ => "No branch or tag has it, so Git deletes it in time. This cannot be undone."
            }), "Remove", () => RemoveKeptAsync(kept));
    }

    private async Task RemoveKeptAsync(RecoveryRef kept)
    {
        if (Keeper is not { } keeper || Repository is not { } repository) return;
        var done = await ChangeAsync(OperationKind.RemoveRecovery, "Removing the kept commit…",
            token => keeper.RemoveKeptAsync(repository, kept, token),
            "Cannot remove the kept commit. Check what Git says, then try again.", "", Problem, refs: true);
        if (done) Tell($"RepoLark no longer keeps {kept.Commit[..8]}.");
    }
}
