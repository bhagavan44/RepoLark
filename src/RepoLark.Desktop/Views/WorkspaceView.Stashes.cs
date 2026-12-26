using Avalonia.Controls;
using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Reading a stash, making one, and applying or popping exactly the one that was reviewed.
public partial class WorkspaceView
{
    // What is on screen. A write takes this and nothing newer. One of the two is set.
    private sealed record StashReviewed(Repository Repository, Control? Opener)
    {
        public StashScope? Scope { get; init; }
        public StashPreview? Preview { get; init; }
        public bool Pop { get; init; }
    }

    private StashReviewed? _stash;
    // Only the latest question, and the latest stash or file to be looked at, is shown.
    private int _stashAsked;
    private int _stashRead;

    // Null takes the reader and the writer, which can do this when they are Git's.
    internal IStashReader? StashReader { get; set; }
    internal IStasher? StashWriter { get; set; }

    private IStashReader? StashFiles => StashReader ?? Reader as IStashReader;
    private IStasher? Stasher => Writer == null ? null : StashWriter ?? Writer as IStasher;

    private void WireStashes()
    {
        Stashes.StashSelected += async stash => await OpenStashAsync(stash);
        Stashes.CreateRequested += async opener => await ReviewStashAsync(opener);
        Stashes.ApplyRequested += async (stash, pop, opener) => await ReviewApplyAsync(stash, pop, opener);
        var details = Stashes.Details;
        details.TreeChanged += tree => FilesAsTreeChanged?.Invoke(tree);
        details.CommitDiff.WrapToggled += wrap => WrapChanged?.Invoke(wrap);
        details.CommitDiff.SplitToggled += split => SplitChanged?.Invoke(split);
        details.FileSelected += async file => await OpenStashedAsync(file);
        StashForm.CloseRequested += CloseStashForm;
        StashForm.Accepted += async () =>
        {
            if (_stash?.Scope != null) await StashReviewedAsync();
            else await ApplyReviewedAsync();
        };
        StashForm.ReviewRequested += async () =>
        {
            if (_stash is not { } stash) return;
            if (stash.Preview is { } preview) await ReviewApplyAsync(preview.Stash, stash.Pop, stash.Opener);
            else await ReviewStashAsync(stash.Opener, again: true);
        };
        SizeChanged += (_, _) => StashForm.Fit(Bounds.Height);
        // One question at a time. The notice of a refused push is none.
        foreach (var other in ((Panel)StashForm.Parent!).Children.OfType<UserControl>())
            if (other != StashForm && other != Refused)
                other.PropertyChanged += (_, e) =>
                {
                    if (e.Property == IsVisibleProperty && other.IsVisible) CloseStashForm();
                };
    }

    private void CloseStashForm()
    {
        _stashAsked++;
        if (_stash is not { } stash) return;
        var focused = StashForm.IsKeyboardFocusWithin;
        _stash = null;
        StashForm.IsVisible = false;
        StashForm.Problem.Text = null;
        if (focused && stash.Opener is { IsEffectivelyVisible: true } opener) opener.Focus(NavigationMethod.Tab);
    }

    private async Task OpenStashAsync(StashEntry stash)
    {
        if (StashFiles is not { } reader || Repository is not { } repository) return;
        var read = ++_stashRead;
        Stashes.Problem.Text = null;
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            var files = await reader.StashFilesAsync(repository, stash, _lifetime.Token);
            if (read == _stashRead && Repository == repository && Stashes.Selected?.Id == stash.Id) Stashes.Show(Stashes.Selected, files);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (read == _stashRead && Repository == repository)
                ShowProblem(Stashes.Problem, ex is RefusedException ? ex.Message : "Cannot read this stash. Refresh, then try again.", ex);
        }
    }

    private async Task OpenStashedAsync(FileChange file)
    {
        if (StashFiles is not { } reader || Repository is not { } repository || Stashes.Selected is not { } stash) return;
        var details = Stashes.Details;
        var read = ++_stashRead;
        details.Problem.Text = null;
        details.CommitDiff.Begin(file.Path);
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            var (staged, unstaged) = await reader.StashDiffAsync(repository, stash, file, _lifetime.Token, IgnoreSpacing);
            // Both parts can change the same lines, so each has its name above it.
            var patch = file.Untracked ? unstaged ?? "" : string.Join('\n', new[] { ("Staged", staged), ("Not staged", unstaged) }
                .Where(part => !string.IsNullOrEmpty(part.Item2)).Select(part => $"{part.Item1}\n{part.Item2}"));
            var parsed = await Task.Run(() => ParsedDiff.Parse(patch, _lifetime.Token), _lifetime.Token);
            // It can have been closed while it was read.
            if (read != _stashRead || details.CommitFiles.Open != file) return;
            details.ShowDiff(parsed);
            ShowStashContents(repository, stash, file, staged, unstaged);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (read != _stashRead) return;
            details.ClearDiff();
            ShowProblem(details.Problem, ex is InvalidDataException ? "Cannot show this diff. Check it in Git. Preview limit is 2 MiB."
                : "Cannot read diff. Select the file to retry.", ex);
        }
    }

    // Shows what a stash would take. Nothing is stashed until the user says so.
    internal async Task ReviewStashAsync(Control? opener, bool again = false)
    {
        if (await AskStasherAsync("Reading your changes…", "Cannot read what would be stashed. Refresh, then try again.",
                (stasher, repository, token) => stasher.PreviewStashAsync(repository, token)) is not { } scope) return;
        ShowStashForm(new(Repository!, opener) { Scope = scope });
        StashForm.OpenCreate(scope, again);
        FocusStashForm();
    }

    // Shows what applying the stash to the current branch would do.
    internal async Task ReviewApplyAsync(StashEntry stash, bool pop, Control? opener)
    {
        if (LocalView.Conflicts.State is { } stopped && OperationRules.Blocked(stopped.Operation, stopped.Unresolved > 0) is { } reason)
        {
            if (!IsBusy) Stashes.Problem.Text = $"Cannot {(pop ? "pop" : "apply")} a stash now. {reason}";
            return;
        }
        if (await AskStasherAsync("Reading the stash…", "Cannot work out what this stash would do. Refresh, then try again.",
                (stasher, repository, token) => stasher.PreviewApplyAsync(repository, stash, token)) is not { } preview) return;
        ShowStashForm(new(Repository!, opener) { Preview = preview, Pop = pop });
        StashForm.OpenApply(preview, pop);
        FocusStashForm();
    }

    // Null when it failed, or when something else was asked for or changed while it was read.
    private async Task<T?> AskStasherAsync<T>(string progress, string failed, Func<IStasher, Repository, CancellationToken, Task<T>> read)
        where T : class
    {
        if (Stasher is not { } stasher || Repository is not { } repository || IsBusy || _status is not { } status) return null;
        Stashes.Problem.Text = StashForm.Problem.Text = null;
        var asked = ++_stashAsked;
        try
        {
            Report(progress);
            using var slot = await EnterReadAsync(_lifetime.Token);
            var result = await read(stasher, repository, _lifetime.Token);
            return asked != _stashAsked || Repository != repository || _writing || _status.Head != status.Head ? null : result;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _stashAsked)
                ShowProblem(StashForm.IsVisible ? StashForm.Problem : Stashes.Problem, ex is RefusedException ? ex.Message : failed, ex);
        }
        finally
        {
            if (!IsBusy) Report(_lastRefresh);
        }
        return null;
    }

    private void ShowStashForm(StashReviewed reviewed)
    {
        CloseRefForms();
        NewBranch.Close();
        CloseMergeReview();
        ClosePullReview();
        ClosePushReview();
        CloseRemoteForm();
        _stash = reviewed;
    }

    private void FocusStashForm()
    {
        UpdateStashForm();
        UpdateLayout(); // The first time, it is not on screen to take the focus until then.
        // Typing a message does nothing yet. Otherwise the safe answer has the focus.
        if (_stash?.Scope != null && StashForm.Accept.IsVisible) StashForm.MessageBox.Focus(NavigationMethod.Tab);
        else StashForm.Cancel.Focus(NavigationMethod.Tab);
    }

    // Called when the status or refs were read again.
    private void UpdateStashForm()
    {
        Stashes.CanWrite = Stasher != null;
        if (_stash is not { } stash || _status is not { } status) return;
        if (stash.Repository != Repository)
        {
            CloseStashForm();
            return;
        }
        if (stash.Scope is { } scope)
        {
            StashForm.ShowScope(!scope.Same(scope with { Status = status }, StashForm.Untracked));
            return;
        }
        var preview = stash.Preview!;
        if (_refs.All.StashEntries.All(entry => entry.Id != preview.Stash.Id))
            StashForm.ShowState("This stash is no longer in the list.", again: false);
        else if ((status.Branch, status.Head) != (preview.Status.Branch, preview.Status.Head) || !status.Files.SequenceEqual(preview.Status.Files))
            StashForm.ShowState("Your branch or your files have changed since. Review it again first.", again: true);
        else StashForm.ShowState(preview.Blocked, again: preview.Blocked != null);
    }

    private async Task StashReviewedAsync()
    {
        if (Stasher is not { } stasher || _stash is not { Scope: { } scope } stash) return;
        HideBar();
        StashForm.Problem.Text = null;
        var request = new StashRequest(scope, StashForm.Untracked, StashForm.Message);
        StashMade? made = null;
        var done = await ChangeAsync(OperationKind.CreateStash, "Stashing…", async token =>
            {
                made = await stasher.StashAsync(stash.Repository, request, token);
                if (!made.Done) Run?.Fail(OperationCause.Unfinished);
                CloseStashForm();
            }, "Git could not make the stash. Your changes are as they were.", "", StashForm.Problem, refs: true);
        if (!done) return;
        var count = scope.Tracked.Count + (request.Untracked ? scope.Untracked.Count : 0);
        if (made!.Done)
        {
            Tell($"Stashed {(count == 1 ? "1 file" : $"{count:N0} files")} as “{made.Stash!.Title}”.");
            return;
        }
        Problem.Text = made.Unchecked
            ? "Git ran, but RepoLark could not check what it did. Look at both Changes and Stashes before you go on."
            : made.Stash == null
            ? "Git stopped before it made a stash, but not before it changed some files. Check your changes before you go on."
            : made.Missing.Count > 0
                ? $"The new stash does not hold everything that was listed. It is missing {MergeRules.Names(made.Missing)}. Check your files before you go on."
                : "The stash holds everything that was listed, but Git stopped before it took all of it out of your files. "
                    + $"{MergeRules.Names(made.Left)} {(made.Left.Count == 1 ? "is" : "are")} still changed here as well.";
        Problem.Detail = made.Detail;
    }

    private async Task ApplyReviewedAsync()
    {
        if (Stasher is not { } stasher || _stash is not { Preview: { } preview, Pop: var pop } stash) return;
        HideBar();
        StashForm.Problem.Text = null;
        var title = preview.Stash.Title;
        StashApplied? applied = null;
        var done = await ChangeAsync(pop ? OperationKind.PopStash : OperationKind.ApplyStash, $"{(pop ? "Popping" : "Applying")} the stash…",
            async token =>
            {
                applied = await stasher.ApplyAsync(stash.Repository, preview, pop, token);
                if (applied.End != StashEnd.Done)
                    Run?.Fail(applied.End == StashEnd.Conflicts ? OperationCause.Conflicts : OperationCause.Unfinished);
                LocalView.Conflicts.FromStash = applied.End == StashEnd.Conflicts;
                CloseStashForm();
            }, $"Git could not {(pop ? "pop" : "apply")} the stash. Nothing was changed, and the stash is kept.", "", StashForm.Problem, refs: true);
        if (!done) return;
        var missing = applied!.Missing.Count == 0 ? "" : $" Git did not put back {MergeRules.Names(applied.Missing)}.";
        switch (applied.End)
        {
            case StashEnd.Conflicts:
                Report("The stash and your branch changed the same lines. Resolve the conflicts. The stash is kept.");
                if (missing.Length == 0) return;
                LocalView.Conflicts.Problem.Text = $"{missing.TrimStart()} The stash still has {(applied.Missing.Count == 1 ? "it" : "them")}.";
                LocalView.Conflicts.Problem.Detail = applied.Detail;
                return;
            case StashEnd.Partial:
                Problem.Text = $"Git stopped part way, so only some of “{title}” is in your files.{missing} The stash is kept.";
                Problem.Detail = applied.Detail;
                return;
            case StashEnd.Unchecked:
                Problem.Text = "Git ran, but RepoLark could not check what it did. The stash is kept. Look at your changes before you go on.";
                Problem.Detail = applied.Detail;
                return;
            case StashEnd.Kept:
                Problem.Text = $"“{title}” was applied, but it is still in the list. All of its changes are in your files.";
                Problem.Detail = applied.Detail;
                return;
        }
        var said = pop ? $"Popped “{title}”." : $"Applied “{title}”. The stash is kept.";
        if (applied.Undo is { } undo) Offer(said, "Undo", () => UndoStashAsync(undo, pop));
        else Tell(said);
    }

    private async Task UndoStashAsync(StashUndo undo, bool popped)
    {
        var (stasher, repository) = (Stasher!, Repository!);
        var done = await ChangeAsync(OperationKind.UndoStash, "Undoing…", token => stasher.UndoApplyAsync(repository, undo, token),
            "Cannot undo this. Check your files and the stash list, then try again.", "", Problem, refs: true);
        if (done) Tell(popped ? "Undone. The stash is back in the list." : "Undone. The stash is still in the list.");
    }
}
