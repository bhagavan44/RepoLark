using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Discarding work, and the bar at the bottom that asks first or offers to undo.
public partial class WorkspaceView
{
    // What the bar's button does.
    private Func<Task>? _barAction;
    // What to do when the user turns down a question.
    private Action? _barKept;

    // Where copies are saved. Without one, a discard asks first and cannot be undone.
    internal IDiscardStore? Discards { get; set; }

    internal Func<(bool Ask, int KeepDays)> DiscardRules { get; set; } = () => (false, 7);

    private async Task DiscardAsync(FileChange file, DiffHunk? hunk, bool staged, bool unstagedOnly = false)
    {
        if (Writer == null || Repository == null) return;
        HideBar();
        // Taken now: the diff can be read again, or closed, while the user decides.
        var shown = LocalView.WorkingDiff.Shown;
        var offset = LocalView.WorkingDiff.Offset;
        var what = unstagedOnly ? $"unstaged changes in {file.DisplayPath}"
            : hunk == null ? $"changes in {file.DisplayPath}" : $"one hunk in {file.DisplayPath}";
        if (DiscardRules().Ask)
            Ask($"Discard {what}?", "Discard",
                () => CopyAndDiscardAsync(file, hunk, staged, unstagedOnly, shown, offset, what));
        else await CopyAndDiscardAsync(file, hunk, staged, unstagedOnly, shown, offset, what);
    }

    private async Task CopyAndDiscardAsync(FileChange file, DiffHunk? hunk, bool staged, bool unstagedOnly,
        DiffShown? shown, Avalonia.Vector offset, string what)
    {
        DiscardRecord? copy = null;
        var repository = Repository!;
        // Saved before anything is touched.
        var copied = await ChangeAsync(OperationKind.SaveCopy, "Saving a copy…", async token =>
        {
            if (Discards == null) throw new IOException("There is nowhere to keep a copy.");
            var read = await Writer!.CopyAsync(repository, file, token);
            await Discards.SaveAsync(repository, read, DiscardRules().KeepDays);
            copy = read;
        }, "", "");
        LocalView.CommitProblem.Text = null;
        if (copied) await RunDiscardAsync(copy!, hunk, staged, unstagedOnly, shown, offset, what);
        // A copy that cannot be made leaves the choice to the user.
        else
            Ask($"RepoLark could not keep a copy. Discard {what} anyway? This cannot be undone.", "Discard",
                () => RunDiscardAsync(DiscardRecord.Without(file), hunk, staged, unstagedOnly, shown, offset, what));
    }

    private async Task RunDiscardAsync(DiscardRecord copy, DiffHunk? hunk, bool staged, bool unstagedOnly,
        DiffShown? shown, Avalonia.Vector offset, string what)
    {
        var repository = Repository!;
        DiscardRecord? record = null;
        var done = await ChangeAsync(OperationKind.Discard, "Discarding…", async token => record =
                unstagedOnly ? await Writer!.DiscardUnstagedAsync(repository, copy, shown, token)
                : hunk == null
                ? await Writer!.DiscardFileAsync(repository, copy, shown, token)
                : await Writer!.DiscardHunkAsync(repository, copy, hunk, staged, token),
            Discards != null && copy.Paths.Count > 0
                ? $"Cannot discard. A copy of the file is in {Discards.Folder}."
                : "Cannot discard. Check the file, then try again.", "Nothing was discarded.");
        if (!done) return;
        await KeepPlaceAsync(copy.File, offset);
        if (copy.Paths.Count == 0) Tell($"Discarded {what}.");
        else Offer($"Discarded {what}.", "Undo", () => UndoDiscardAsync(record!));
    }

    private async Task UndoDiscardAsync(DiscardRecord record)
    {
        var repository = Repository!;
        IReadOnlyList<string> beside = [];
        var done = await ChangeAsync(OperationKind.RestoreDiscarded, "Restoring…",
            async token => beside = await Writer!.RestoreAsync(repository, record, token),
            $"Cannot restore. The copy is in {Discards!.Folder}.", "");
        if (!done) return;
        Tell(beside.Count == 0 ? $"Restored {record.File.DisplayPath}."
            : $"{record.File.DisplayPath} changed since. The discarded version is beside it, in {string.Join(" and ", beside)}.");
    }

    private void Offer(string text, string action, Func<Task> run)
    {
        ShowBar(text);
        _barAction = run;
        BarAction.Content = action;
        BarAction.IsVisible = true;
    }

    private void Tell(string text) => ShowBar(text);

    // A question before something that cannot wait to be undone. The safe answer has the focus.
    private void Ask(string text, string action, Func<Task> run, string keep = "Keep", Action? kept = null)
    {
        Offer(text, action, run);
        (BarKeep.Content, _barKept) = (keep, kept);
        (BarKeep.IsVisible, BarDismiss.IsVisible) = (true, false);
        Dispatcher.UIThread.Post(() => BarKeep.Focus(), DispatcherPriority.Background);
    }

    private void ShowBar(string text)
    {
        (_barAction, _barKept) = (null, null);
        BarText.Text = text;
        BarAction.IsVisible = false;
        (BarKeep.IsVisible, BarDismiss.IsVisible) = (false, true);
        Bar.IsVisible = true;
    }

    private void HideBar()
    {
        (_barAction, _barKept) = (null, null);
        Bar.IsVisible = false;
    }

    private async void BarActed(object? sender, RoutedEventArgs e)
    {
        var action = _barAction;
        // A command that changes things keeps the button for later.
        if (action == null || _writing) return;
        _barAction = null; // One press is enough.
        // A read, such as the one that follows an outside change, is waited for.
        await _reading;
        if (!Bar.IsVisible) return; // Dismissed, or another repository was opened, while it read.
        if (_operation != null)
        {
            _barAction = action;
            return;
        }
        HideBar();
        await action();
    }

    private void BarClosed(object? sender, RoutedEventArgs e) => HideBar();

    private void BarKept(object? sender, RoutedEventArgs e) => TurnDown();

    private void TurnDown()
    {
        var kept = _barKept;
        HideBar();
        kept?.Invoke();
    }

    private void BarKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        TurnDown();
        e.Handled = true;
    }
}
