using RepoLark.Core;

namespace RepoLark.Desktop;

// Committing, pushing what was committed, and taking a commit back.
public partial class WorkspaceView
{
    // The draft, so that undoing a commit puts it back in the boxes.
    private sealed record Draft(string? Summary, string? Description, string Type);

    private async Task CommitAsync(bool push)
    {
        var model = LocalView.Model;
        if (model.Amending)
        {
            await ReviewAmendAsync();
            return;
        }
        if (push ? !model.CanCommitAndPush : !model.CanCommit) return;
        var open = LocalView.Open;
        var message = model.Message;
        var binding = _draft;
        var submitted = binding?.Revision;
        var draft = new Draft(model.Summary, model.Description, model.CommitType);
        var files = model.StagedCount == 1 ? "1 file" : $"{model.StagedCount:N0} files";
        var shown = _status;
        var destination = model.CommitTarget;
        if (!await ReadyToWriteAsync()) return;
        HideBar();
        using var operation = BeginWrite(OperationKind.Commit, "Committing…");
        var repository = Repository!;
        Exception? failure = null;
        var stale = false;
        var committed = false;
        CommitUndo? undo = null;
        string? before = null;
        try
        {
            using var lease = await EnterWriteAsync(operation.Token);
            // Commit only what is on screen. Another program can change the index at any time.
            RepositoryStatus current;
            ConflictState? stopped;
            using (await EnterReadAsync(operation.Token))
            {
                current = await Reader!.ReadAsync(repository, operation.Token);
                stopped = await Reader.ConflictsAsync(repository, operation.Token);
            }
            // The commit box shows only while nothing is stopped part way, so anything found now started since.
            if (stopped != null)
                throw new InterruptedException(OperationRules.Blocked(stopped.Operation, stopped.Unresolved > 0)!);
            stale = !shown!.SameStagedAs(current);
            if (!stale)
            {
                before = current.Head ?? "";
                operation.Run?.Begin();
                undo = await Writer!.CommitAsync(repository, message, operation.Token);
                committed = true;
                operation.Run?.Succeed();
                if (binding != null) await binding.SubmittedAsync(submitted);
                else if (draft == new Draft(model.Summary, model.Description, model.CommitType)) model.ClearDraft();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            failure = ex;
        }

        EndWrite();
        var known = _status;
        await LoadAsync(repository);
        // A commit canceled or failed late can still have been made.
        var after = _status?.Head;
        var moved = before != null && after != null && after != before;
        if (!committed && before != null && (moved || after == null && before.Length != 0))
        {
            // HEAD may have moved in a different process. Never push an unconfirmed commit.
            operation.Run?.Lose();
            LocalView.CommitProblem.Text = "Commit outcome unknown. Check history before trying again. Your message is kept.";
            Reopen(open);
            return;
        }

        if (stale) operation.Run?.Fail(OperationCause.Changed);
        else if (failure != null) operation.Run?.Fail(failure);
        // Only a new read can tell that a stopped commit was not made. A closed tab does not read again.
        else if (!committed) operation.Run?.Stop(unchanged: !ReferenceEquals(_status, known));

        if (committed)
        {
            if (moved) Report($"Committed {after![..7]}. {_lastRefresh}");
            var where = $" to {destination}";
            void Say(string said)
            {
                if (undo != null) Offer(said, "Undo", () => UndoCommitAsync(undo, draft));
                else Tell(said);
            }
            // The push button's own rules, as they stand now that the repository was read again.
            if (push && moved && destination != null && destination == model.CommitTarget
                && _step?.Kind is SyncKind.Push or SyncKind.Publish)
            {
                var notPushed = $"Committed {files}{where}, but did not push.";
                if (await PlanAfterCommitAsync(repository) is { } plan)
                    Ask($"Committed {files}{where}. {PushQuestion(plan)}", "Push", async () =>
                    {
                        if (await PushAsync(plan, follow: !plan.Follows)) Tell($"Committed {files} and pushed{where}.");
                        else if (_unsettled.ContainsKey(plan.Branch))
                            Tell($"Committed {files}{where}. Whether the push arrived is not known yet.");
                        else Say(notPushed);
                    }, "Not now", () => Say(notPushed));
                else
                {
                    // There is more to it than one line can say, such as which remote to publish to.
                    Say(notPushed);
                    await StartPushAsync();
                }
            }
            else Say(push ? $"Committed {files}{where}, but did not push." : $"Committed {files}{where}.");
        }
        else if (stale)
            LocalView.CommitProblem.Text = "The staged files changed outside RepoLark. Review them, then commit again.";
        else if (failure is InterruptedException)
        {
            Show(View.Changes);
            ShowProblem(InterruptedNote(null), $"{failure.Message} Your message is kept.", failure);
        }
        else if (failure != null) ShowCommitProblem("Cannot commit. Your message is kept.", failure);
        else Report($"Commit canceled. {_lastRefresh}");
        if (!committed) Reopen(open);
    }

    // Null when it takes the review to describe the push, or to say why there is none.
    private async Task<PushPlan?> PlanAfterCommitAsync(Repository repository)
    {
        try
        {
            return await PlanPushAsync(repository, null, null) is var plan && IsPlain(plan) ? plan : null;
        }
        catch (Exception ex) when (ex is OperationCanceledException || IsFailure(ex))
        {
            return null;
        }
    }

    // Names where the push goes and the commits it sends, which can include earlier ones.
    private static string PushQuestion(PushPlan plan)
    {
        const int most = 5;
        var (ahead, commits) = (plan.Comparison.Ahead, plan.Comparison.OnlyOurs);
        var question = plan.Known == null ? $"Publish {plan.Branch} to {plan.Destination}?" : $"Push {Count(ahead)} to {plan.Destination}?";
        foreach (var commit in commits.Take(most)) question += $"\n{commit.ShortId} {commit.Subject}";
        return ahead > most && commits.Count > most ? $"{question}\nand {ahead - most:N0} more" : question;
    }

    private async Task UndoCommitAsync(CommitUndo undo, Draft draft)
    {
        var repository = Repository!;
        var done = await ChangeAsync(OperationKind.UndoCommit, "Undoing the commit…", token => Writer!.UndoCommitAsync(repository, undo, token),
            "Cannot undo the commit. Check the repository, then try again.", "");
        if (!done) return;
        var model = LocalView.Model;
        // A message typed since stays.
        if (string.IsNullOrEmpty(model.Summary) && string.IsNullOrEmpty(model.Description))
            (model.Summary, model.Description, model.CommitType) = (draft.Summary, draft.Description, draft.Type);
        Tell("Commit undone. Its changes are staged again.");
    }
}
