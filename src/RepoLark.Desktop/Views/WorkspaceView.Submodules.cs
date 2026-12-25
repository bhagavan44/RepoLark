using Avalonia.Controls;
using Avalonia.Threading;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// Listing submodules, and updating chosen ones one after another. Each is a repository of its own that the user trusts, or
// not, by itself.
public partial class WorkspaceView
{
    private int _submoduleAsked;
    private bool _submodulesStopped;
    private Control? _submoduleOpener;

    // Null takes what syncs, which can do this when it is Git's.
    internal ISubmoduleUpdater? SubmoduleUpdater { get; set; }
    private ISubmoduleUpdater? SubmoduleWriter => Writer == null ? null : SubmoduleUpdater ?? Sync() as ISubmoduleUpdater;

    // Opens the folder in a tab, which asks for trust first when it has to. Null in a view without a window.
    internal Action<string>? OpenSubmodule { get; set; }
    // These were updated, so tabs and rows that show them are out of date.
    internal Action<IReadOnlyList<string>>? SubmodulesUpdated { get; set; }

    private void WireSubmodules()
    {
        var list = Branches.SubmoduleList;
        list.UpdateRequested += async (path, opener) => await ReviewSubmodulesAsync(path == null
            ? list.Rows.Items.Cast<SubmoduleRow>().Where(row => row.CanUpdate).Select(row => row.Key).ToArray() : [path], opener);
        list.OpenRequested += path =>
        {
            if (Repository != null) OpenSubmodule?.Invoke(SubmodulePath(Repository, path));
        };
        SubmoduleReview.Accepted += async chosen => await UpdateSubmodulesAsync(chosen);
        SubmoduleReview.ReviewRequested += async paths => await ReviewSubmodulesAsync(paths, _submoduleOpener);
        SubmoduleReview.StopOneRequested += StopSubmodule;
        SubmoduleReview.StopAllRequested += () =>
        {
            _submodulesStopped = true;
            StopSubmodule();
        };
        SizeChanged += (_, _) => SubmoduleReview.Fit(Bounds.Height);
        // One question at a time. The notice of a refused push is none.
        foreach (var other in ((Panel)SubmoduleReview.Parent!).Children.OfType<UserControl>())
            if (other != SubmoduleReview && other != Refused)
                other.PropertyChanged += (_, e) =>
                {
                    if (e.Property == IsVisibleProperty && other.IsVisible) SubmoduleReview.Close();
                };
    }

    // Stops the one that is running, and no other.
    private void StopSubmodule()
    {
        if (Run is { } run) State!.Activity.Cancel(run.Latest.Id);
        else _operation?.Cancel();
    }

    private static string SubmodulePath(Repository repository, string path) => SubmodulePath(repository.RootPath, path);
    internal static string SubmodulePath(string root, string path) => Path.Combine([root, .. path.Split('/')]);

    // Git runs in a submodule only once the user has opened and trusted it. A trusted folder around it is not enough, as
    // what is in a submodule came from somewhere else.
    private SubmoduleAccess SubmoduleAccess(Repository repository) => new(path => SubmoduleFolder.Look(repository.RootPath, path),
        async path => await Dispatcher.UIThread.InvokeAsync(() => TrustedSubmodule(repository, path)?.Repository));

    private RepositoryItem? TrustedSubmodule(Repository repository, string path)
    {
        if (State is not { } state || state.Get(SubmodulePath(repository, path)) is not { } item
            || !state.Repositories.Contains(item) || !state.IsTrusted(item)) return null;
        state.Note(item);
        return item.Target == null ? null : item;
    }

    // Without the list, everything else still works.
    private async Task<(IReadOnlyList<Submodule>? Submodules, string? Problem)> ReadSubmodulesAsync(Repository repository, CancellationToken token)
    {
        if (Reader is not ISubmoduleReader reader) return (null, null);
        try
        {
            return (await reader.SubmodulesAsync(repository, SubmoduleAccess(repository), token), null);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            return (null, "Cannot read the submodules. Refresh to try again.");
        }
    }

    // Called when everything was read again.
    private void TakeSubmodules((IReadOnlyList<Submodule>? Submodules, string? Problem) read)
    {
        _refs.ListsSubmodules = read.Submodules != null;
        Branches.SubmoduleList.Show(read.Submodules, SubmoduleWriter != null, read.Problem);
        if (SubmoduleReview.Shown.Any(item => read.Submodules?.FirstOrDefault(now => now.Path == item.Plan.Submodule.Path) is not { } now
            || (now.Recorded, now.Place, now.Source, now.Refused) != (item.Plan.Submodule.Recorded, item.Plan.Submodule.Place, item.Plan.Submodule.Source, item.Plan.Submodule.Refused)))
            SubmoduleReview.Outdate();
    }

    internal async Task ReviewSubmodulesAsync(IReadOnlyList<string> paths, Control? opener)
    {
        if (paths.Count == 0 || Reader is not ISubmoduleReader reader || Repository is not { } repository || !ReadyToAskWorktree()) return;
        SubmoduleReview.Close();
        var asked = ++_submoduleAsked;
        try
        {
            Report("Looking at the submodules…");
            using var slot = await EnterReadAsync(_lifetime.Token);
            var plans = await reader.PreviewSubmodulesAsync(repository, paths, SubmoduleAccess(repository), _lifetime.Token);
            // Something else was asked for, or changed, while this was read.
            if (asked != _submoduleAsked || Repository != repository || _writing) return;
            _submoduleOpener = opener;
            HideBar();
            SubmoduleReview.Open(plans, opener);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _submoduleAsked)
                ShowProblem(Branches.SubmoduleList.Problem, ex is RefusedException or RepositoryRefusedException ? ex.Message
                    : "Cannot look at the submodules. Refresh, then try again.", ex);
        }
        finally
        {
            if (!IsBusy) Report(_lastRefresh);
        }
    }

    private async Task UpdateSubmodulesAsync(IReadOnlyList<SubmoduleItem> chosen)
    {
        if (SubmoduleWriter is not { } updater || Repository is not { } repository || !await ReadyToWriteAsync()) return;
        HideBar();
        _submodulesStopped = false;
        SubmoduleReview.Begin(chosen);
        foreach (var item in chosen)
            // Closing the tab lets the one that is running finish, and starts no other.
            if (_submodulesStopped || _lifetime.IsCancellationRequested) item.Outcome = "Not started. It is as it was.";
            else await UpdateSubmoduleAsync(updater, repository, item);
        SubmoduleReview.Finish();
        SubmodulesUpdated?.Invoke(chosen.Select(item => SubmodulePath(repository, item.Plan.Submodule.Path)).ToArray());
        // Even one that failed can have moved something.
        await LoadAsync(repository);
        var left = chosen.Count(item => item.IsUnfinished);
        Report($"{(left == 0 ? "Submodules updated" : $"{left:N0} of {chosen.Count:N0} submodules not updated")}. {_lastRefresh}");
    }

    private async Task UpdateSubmoduleAsync(ISubmoduleUpdater updater, Repository repository, SubmoduleItem item)
    {
        var path = item.Plan.Submodule.Path;
        using var operation = BeginWrite(OperationKind.UpdateSubmodule, $"Updating {item.Path}…");
        item.Outcome = item.Plan.Contacts == null ? "Checking out…" : item.Plan.IsNew ? "Cloning…" : "Fetching…";
        SubmoduleReview.Reveal(item);
        var progress = new Progress<string>(line =>
        {
            if (_operation != operation) return;
            operation.Run?.Report(line);
            if (OperationProgress.Parse(line) is { } step) item.Outcome = OperationText.Step(step);
        });
        try
        {
            using var lease = await EnterWriteAsync(operation.Token);
            // Its own tab can be writing in it.
            using var inside = item.Plan.IsNew || TrustedSubmodule(repository, path) is not { } child ? null
                : await State!.Operations.WriteAsync(child, () => State.IsTrusted(child), _lifetime.Token, operation.Token);
            operation.Run?.Begin();
            var done = await updater.UpdateSubmoduleAsync(repository, item.Plan, SubmoduleAccess(repository), interactive: true, progress, operation.Token);
            operation.Run?.Succeed();
            _operation = null; // A late line of progress must not take the place of the outcome.
            item.IsUnfinished = false;
            item.Outcome = $"Done. It is at {SubmoduleText.Short(done.Commit)}."
                + (done.Kept is { } kept ? $" {SubmoduleText.Short(kept.Commit)} is under Recover lost commits in the submodule." : "")
                + (item.Plan.IsNew ? " Open it from the list to trust it and see its files." : "");
            if (done.Problem != null) (item.Failure, item.FailureDetail) = (done.Problem, done.Detail);
        }
        catch (OperationCanceledException)
        {
            operation.Run?.Stop();
            _operation = null;
            item.Outcome = item.Plan.IsNew ? "Canceled. Nothing was left behind." : "Canceled. Its files are as they were.";
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            operation.Run?.Fail((ex as SubmoduleException)?.Cause ?? ex);
            _operation = null;
            item.Outcome = "Not updated";
            item.Failure = ex is SubmoduleException or RefusedException or RepositoryRefusedException ? ex.Message
                : $"{item.Path} was not updated. Open it, or run git submodule status in a terminal, to see how it is.";
            item.FailureDetail = (ex as GitException)?.Detail;
        }
        finally
        {
            EndWrite();
        }
    }
}
