using RepoLark.Core;

namespace RepoLark.Desktop;

// Resolving one conflicted file line by line. Saving, marking resolved and finishing are three separate steps.
public partial class WorkspaceView
{
    // The file being resolved. Only the latest one asked for is shown.
    private sealed record Resolving(Repository Repository, string Path, CancellationTokenSource Reading)
    {
        public ConflictText? Opened { get; init; }
    }

    private Resolving? _resolving;

    // Null takes the writer, which can do this when it is Git's.
    internal IConflictTextEditor? ConflictEditor { get; set; }
    private IConflictTextEditor? TextEditor => Writer == null ? null : ConflictEditor ?? Writer as IConflictTextEditor;

    private void WireResolution()
    {
        LocalView.Conflicts.ResolveRequested += async path => await ResolveHereAsync(path);
        LocalView.Resolver.SaveRequested += async () => await SaveResolutionAsync();
        LocalView.Resolver.CancelRequested += CancelResolution;
    }

    private async Task ResolveHereAsync(string path)
    {
        if (TextEditor is not { } editor || Repository is not { } repository || _resolving != null) return;
        HideBar();
        var note = LocalView.Conflicts.Problem;
        note.Text = null;
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var asked = new Resolving(repository, path, reading);
        _resolving = asked;
        var view = LocalView.Resolver;
        view.Begin(path);
        LocalView.ShowResolver(true);
        try
        {
            ConflictText opened;
            using (await EnterReadAsync(reading.Token)) opened = await editor.OpenConflictAsync(repository, path, reading.Token);
            if (_resolving != asked) return;
            var ready = _resolving = asked with { Opened = opened };
            if (!opened.Edited)
            {
                ShowResolution(opened);
                return;
            }
            var edited = $"{path} is not as Git left it: it was edited or saved since.";
            view.Wait(edited);
            Ask($"{edited} Start from the file as it is?", "Start from the file", () =>
            {
                if (_resolving == ready) ShowResolution(opened);
                return Task.CompletedTask;
            }, "Cancel", () =>
            {
                if (_resolving == ready) CloseResolution();
            });
        }
        catch (OperationCanceledException)
        {
            if (_resolving == asked) CloseResolution();
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (_resolving != asked) return;
            CloseResolution();
            ShowProblem(note, ex is RefusedException or RepositoryRefusedException ? ex.Message
                : $"Cannot read the two sides of {path}. Refresh, then try again.", ex);
        }
    }

    private void ShowResolution(ConflictText opened)
    {
        var other = LocalView.Conflicts.State?.Theirs ?? "the other side";
        var here = _currentBranch ?? "detached HEAD";
        var (mine, theirs) = opened.Operation switch
        {
            GitOperation.Merge => (here, other),
            // The branch is not checked out while its commits are replayed on the other one.
            GitOperation.Rebase => ("your commit being replayed", $"{other}, with what is replayed so far"),
            GitOperation.CherryPick => (here, $"picked commit {other}"),
            GitOperation.Revert => (here, $"revert of {other}"),
            _ => (here, LocalView.Conflicts.FromStash ? "the stash" : "the other side")
        };
        LocalView.Resolver.Show(opened, $"Yours: {mine}", $"Theirs: {theirs}");
    }

    private void CloseResolution()
    {
        // The read has its own end, which finds that it is no longer wanted.
        if (_resolving is { Opened: null } resolving) resolving.Reading.Cancel();
        _resolving = null;
        LocalView.Resolver.Clear();
        LocalView.ShowResolver(false);
    }

    private void CancelResolution()
    {
        if (_resolving is not { } resolving || !LocalView.Resolver.IsEnabled) return;
        HideBar();
        if (!LocalView.Resolver.HasChanges) CloseResolution();
        else
            Ask($"Throw away your choices for {resolving.Path}? The file stays as it is.", "Throw away", () =>
            {
                if (_resolving == resolving) CloseResolution();
                return Task.CompletedTask;
            }, "Keep choosing");
    }

    // After every read. The conflict can have been resolved, finished or aborted somewhere else meanwhile.
    private void CheckResolution(ConflictState? state)
    {
        if (_resolving is not { } resolving) return;
        if (resolving.Repository != Repository) CloseResolution();
        else if (resolving.Opened is { } opened && (state == null || state.Operation != opened.Operation
                     || !state.Files.Any(file => file.Path == opened.Path && !file.Resolved)))
            LocalView.Resolver.EndWith($"{opened.Path} has no such conflict any more, so your choices cannot be saved to it. Cancel to go on.");
    }

    private async Task SaveResolutionAsync()
    {
        var view = LocalView.Resolver;
        if (TextEditor is not { } editor || _resolving is not { Opened: { } opened } resolving || view.Draft is not { } draft || view.Editing) return;
        HideBar();
        var (text, left) = (draft.Text(), draft.Left);
        SavedConflictText? saved = null;
        view.IsEnabled = false;
        bool done;
        try
        {
            done = await ChangeAsync(OperationKind.Resolve, "Saving…",
                async token => saved = await editor.SaveConflictAsync(resolving.Repository, opened, text, token),
                $"Cannot save {opened.Path}. The file is as it was.", "", view.Problem);
        }
        finally
        {
            view.IsEnabled = true;
        }
        if (!done || _resolving != resolving) return;
        CloseResolution();
        Offer(left == 0 ? $"Saved {opened.Path}. Check it, then choose Mark resolved."
                : $"Saved {opened.Path} with {(left == 1 ? "1 conflict" : $"{left:N0} conflicts")} still marked in it.",
            "Undo", () => UndoSaveAsync(editor, resolving.Repository, saved!));
    }

    private async Task UndoSaveAsync(IConflictTextEditor editor, Repository repository, SavedConflictText saved)
    {
        if (await ResolutionAsync("Putting the file back…", token => editor.UndoSaveConflictAsync(repository, saved, token),
                $"Cannot put back {saved.Path}."))
            Tell($"{saved.Path} is as it was before you saved it.");
    }
}
