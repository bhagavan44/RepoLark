using System.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What is stopped part way, and the conflicts to resolve before it can finish.
public partial class WorkspaceView
{
    // The branch to go back to when a cherry-pick from another one is aborted.
    private string? _abortBack;

    internal Action<string> OpenInEditor { get; set; } = EditorLauncher.Open;

    private void WireConflicts()
    {
        var view = LocalView.Conflicts;
        view.FileChosen += async path =>
        {
            // The panel is filled during a read, and a diff can only be asked for once it is over.
            await _reading;
            if (view.Selected != path) return;
            // The row in the hidden list opens the diff, as it does without conflicts.
            var file = _status?.Files.FirstOrDefault(f => f.Path == path);
            if (file != null && LocalView.Find(file) is { } entry) LocalView.Select(entry);
            else LocalView.ClearSelection();
        };
        view.SideRequested += async (path, side) => await TakeSideAsync(path, side, replaceEdits: false);
        view.MarkRequested += async path => await ResolutionAsync("Staging…",
            token => Writer!.MarkResolvedAsync(Repository!, path, token), $"Cannot mark {path} resolved.");
        view.ReopenRequested += async path => await ResolutionAsync("Taking the choice back…",
            token => Writer!.ReopenAsync(Repository!, path, token), $"Cannot take back the choice for {path}.");
        view.OpenRequested += OpenConflict;
        view.FinishRequested += async () => await FinishAsync();
        view.AbortRequested += async () => await ConfirmAbortAsync();
    }

    // Newly stopped work is shown where it is dealt with.
    private void ShowConflicts(ConflictState? state)
    {
        var appeared = state != null && LocalView.Conflicts.State == null;
        if (state == null) _abortBack = null;
        if (appeared) LocalView.Model.ClearCommand.Execute(null);
        var root = Repository!.RootPath;
        LocalView.ShowConflicts(state, path => File.Exists(Path.Combine(root, path)));
        if (appeared) Show(View.Changes);
        if (_status != null) ShowSync(_status);
    }

    private Task<bool> ResolutionAsync(string progress, Func<CancellationToken, Task> write, string failed,
        OperationKind kind = OperationKind.Resolve) =>
        ChangeAsync(kind, progress, write, failed, "Nothing was changed.", LocalView.Conflicts.Problem);

    private async Task TakeSideAsync(string path, ConflictSide side, bool replaceEdits)
    {
        if (Writer == null || Repository is not { } repository) return;
        HideBar();
        var edited = false;
        await ResolutionAsync("Resolving…", async token =>
        {
            try
            {
                await Writer.ResolveAsync(repository, path, side, replaceEdits, token);
            }
            catch (EditedException ex)
            {
                Run?.Fail(ex);
                edited = true;
            }
        }, $"Cannot resolve {path}.");
        if (edited)
            Ask($"{path} has been edited. Taking a side replaces your edits.", "Replace",
                () => TakeSideAsync(path, side, replaceEdits: true));
    }

    private async Task FinishAsync()
    {
        if (Writer == null || Repository is not { } repository || LocalView.Conflicts.State is not { } state) return;
        HideBar();
        var finished = false;
        if (!await ResolutionAsync("Finishing…", async token =>
            {
                finished = await Writer.FinishAsync(repository, token);
                if (!finished) Run?.Fail(OperationCause.Conflicts);
            }, "Cannot finish. The repository is as it was.", OperationKind.Finish)) return;
        Report(!finished ? "The next commit has conflicts too."
            : state.Operation == GitOperation.Revert ? "The revert is staged. Review it, then commit."
            : $"Finished. {_lastRefresh}");
    }

    // Aborting throws away the choices made so far, so those are asked about first.
    private async Task ConfirmAbortAsync()
    {
        if (LocalView.Conflicts.State is not { } state) return;
        HideBar();
        if (state.Files.Any(file => file.Resolved || file is { Markers: 0, Binary: false, MineDeleted: false, TheirsDeleted: false }))
            Ask("Abort? What you resolved so far is lost.", "Abort", AbortAsync);
        else await AbortAsync();
    }

    private async Task AbortAsync()
    {
        if (Writer == null || Repository is not { } repository) return;
        var back = _abortBack;
        if (!await ResolutionAsync("Aborting…", async token =>
            {
                await Writer.AbortAsync(repository, token);
                if (back != null) await Writer.SwitchBranchAsync(repository, back, CancellationToken.None);
            }, "Cannot abort. Check the repository with Git.", OperationKind.Abort)) return;
        Report(back == null ? "Aborted." : $"Aborted. You are back on {back}.");
    }

    private void OpenConflict(string path)
    {
        LocalView.Conflicts.Problem.Text = null;
        try
        {
            OpenInEditor(Path.Combine(Repository!.RootPath, path));
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
        {
            LocalView.Conflicts.Problem.Text = $"Cannot open {path}. {ex.Message}";
        }
    }
}
