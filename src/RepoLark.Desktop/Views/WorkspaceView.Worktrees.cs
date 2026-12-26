using Avalonia.Controls;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// What RepoLark itself has of another working tree of the repository.
internal sealed record WorktreeHeld(bool IsOpen, string? Draft);

// Adding a worktree, removing one, and clearing entries whose folder is gone. Each is reviewed first, and Git is never
// forced.
public partial class WorkspaceView
{
    // Null when Git does not say, or its list is not certain.
    private IReadOnlyList<Worktree>? _worktrees;
    // What is on screen. A removal takes this and nothing newer.
    private (WorktreeRemoval Removal, Repository Folder)? _leaving;
    private IReadOnlyList<MissingWorktree>? _clearing;
    private Control? _worktreeOpener;
    // Only the latest question, and the latest look at a folder, count.
    private int _worktreeAsked, _folderLooked, _folderProposed;

    // Null takes the writer, which can do this when it is Git's.
    internal IWorktreeEditor? WorktreeEditor { get; set; }
    private IWorktreeEditor? WorktreeWriter => Writer == null ? null : WorktreeEditor ?? Writer as IWorktreeEditor;

    // The window around it knows the other tabs. Each is null in a view without one.
    internal Func<string, Task>? WorktreeAdded { get; set; }
    internal Func<string, Task<WorktreeHeld>>? HeldByWorktree { get; set; }
    // Closes the tab of the worktree, and returns what brings it back.
    internal Func<string, Action>? CloseWorktree { get; set; }
    // Keeps Git out of the worktree until the result is disposed.
    internal Func<string, CancellationToken, Task<IDisposable>>? HoldWorktree { get; set; }

    private string? CommonDirectory => Repository == null ? null
        : (Item?.Target ?? RepositoryInspector.Locate(Repository.RootPath))?.CommonDirectory;

    private void WireWorktrees()
    {
        var list = Branches.WorktreeList;
        list.AddRequested += opener => AskForWorktree(null, opener);
        list.RemoveRequested += async (path, opener) => await ReviewWorktreeAsync(path, opener);
        list.ClearRequested += async opener => await ReviewMissingAsync(opener);
        Branches.OffersWorktree = name => WorktreeWriter != null && _worktrees != null && (name == null || _worktrees.All(tree => tree.BranchName != name));
        Branches.WorktreeRequested += AskForWorktree;
        WorktreeForm.Accepted += async choice => await AddWorktreeAsync(choice);
        WorktreeForm.LookRequested += LookAtFolder;
        WorktreeForm.ProposalRequested += ProposeFolder;
        WorktreeForm.Closed += () =>
        {
            _folderLooked++;
            _folderProposed++;
        };
        WorktreeReview.Accepted += async confirmed =>
        {
            if (_leaving is { } leaving) await RemoveWorktreeAsync(leaving.Removal, leaving.Folder, confirmed);
            else if (_clearing is { } clearing) await ClearWorktreesAsync(clearing);
        };
        WorktreeReview.ReviewRequested += async () =>
        {
            if (_leaving is { } leaving) await ReviewWorktreeAsync(leaving.Folder.RootPath, _worktreeOpener);
            else await ReviewMissingAsync(_worktreeOpener);
        };
        WorktreeReview.Closed += () => (_leaving, _clearing) = (null, null);
        SizeChanged += (_, _) =>
        {
            WorktreeForm.Fit(Bounds.Height);
            WorktreeReview.Fit(Bounds.Height);
        };
        // One question at a time. The notice of a refused push is none.
        foreach (var card in new UserControl[] { WorktreeForm, WorktreeReview })
            foreach (var other in ((Panel)WorktreeForm.Parent!).Children.OfType<UserControl>())
                if (other != card && other != Refused)
                    other.PropertyChanged += (_, e) =>
                    {
                        if (e.Property != IsVisibleProperty || !other.IsVisible) return;
                        if (card == WorktreeForm) WorktreeForm.Close();
                        else WorktreeReview.Close();
                    };
    }

    private void CloseWorktreeCards()
    {
        _worktreeAsked++;
        WorktreeForm.Close();
        WorktreeReview.Close();
    }

    // Closes every other question first.
    private bool ReadyToAskWorktree()
    {
        if (WorktreeWriter == null || Repository == null || IsBusy) return false;
        CloseWorktreeCards();
        CloseRefForms();
        NewBranch.Close();
        ClosePullReview();
        ClosePushReview();
        CloseMergeReview();
        CloseAmendReview();
        CloseResetReview();
        CloseEdit();
        CloseRemoteForm();
        CloseStashForm();
        Branches.Problem.Text = null;
        return true;
    }

    // Without the list, everything else still works.
    private async Task<(IReadOnlyList<Worktree>? Trees, string? Problem)> ReadWorktreesAsync(Repository repository, CancellationToken token)
    {
        if (Reader is not IWorktreeReader reader) return (null, null);
        try
        {
            return (await reader.WorktreesAsync(repository, token), null);
        }
        catch (InvalidDataException ex)
        {
            return (null, $"{ex.Message} Run git worktree list in a terminal.");
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            return (null, "Cannot read the worktrees. Refresh to try again.");
        }
    }

    // Called when everything was read again.
    private void TakeWorktrees((IReadOnlyList<Worktree>? Trees, string? Problem) read)
    {
        _worktrees = read.Trees;
        Branches.WorktreeList.Show(_worktrees, WorktreeWriter != null, read.Problem);
        if (_worktrees == null) CloseWorktreeCards();
        else if (WorktreeForm.IsVisible) WorktreeForm.Refresh(WorktreeOffer(_worktrees));
        if (_leaving is { } leaving && _worktrees?.Contains(leaving.Removal.Worktree) != true
            || _clearing?.All(entry => _worktrees?.Contains(entry.Worktree) == true) == false) WorktreeReview.Outdate();
    }

    private WorktreeOffer WorktreeOffer(IReadOnlyList<Worktree> trees)
    {
        var all = _refs.All;
        WorktreeSource[] Of(IEnumerable<string> refs, string kind) => refs.Where(all.Commits.ContainsKey)
            .Select(name => new BranchStart(all.Commits[name], name)).Select(start => new WorktreeSource(start, $"{start.Name}{kind}")).ToArray();
        var locals = Of(all.Branches.OrderByDescending(name => name == _currentBranch).Select(name => "refs/heads/" + name), "");
        var starts = new List<WorktreeSource>();
        if (_status?.Head is { } head && _currentBranch == null) starts.Add(new(new(head), $"{head[..8]} · the commit you are on"));
        // A commit is chosen where commits are listed.
        if (HistoryView.Details is { DataContext: Commit commit } && commit.Id != _status?.Head)
            starts.Add(new(new(commit.Id), $"{commit.ShortId} · {commit.Subject} · selected in History"));
        starts.AddRange(locals);
        starts.AddRange(Of(all.RemoteBranches.Select(branch => $"refs/remotes/{branch.Remote}/{branch.Name}"), ""));
        starts.AddRange(Of(all.Tags.Select(name => "refs/tags/" + name), " · tag"));
        return new(locals.Where(source => trees.All(tree => tree.Branch != source.Start.Ref)).ToArray(), starts, all.Branches);
    }

    // A start is a branch from its menu. Without one, everything can be chosen.
    internal void AskForWorktree(BranchStart? start, Control? opener)
    {
        if (_worktrees is not { } trees || !ReadyToAskWorktree()) return;
        HideBar();
        WorktreeForm.Open(WorktreeOffer(trees), start, opener);
    }

    // The disk can be slow, so neither of these holds up typing.
    private async void ProposeFolder(string branch)
    {
        if (_worktrees is not { } trees || CommonDirectory is not { } common) return;
        var asked = ++_folderProposed;
        try
        {
            var folder = await Task.Run(() => WorktreeFolder.Propose(trees, common, branch));
            if (asked == _folderProposed && WorktreeForm.IsVisible) WorktreeForm.Propose(folder);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            // Then the user says where.
        }
    }

    private async void LookAtFolder()
    {
        if (_worktrees is not { } trees || CommonDirectory is not { } common) return;
        var asked = ++_folderLooked;
        var text = WorktreeForm.Folder;
        var (folder, problem) = await Task.Run(() =>
        {
            var wrong = WorktreeFolder.Problem(text, common, trees);
            return (wrong == null ? WorktreeFolder.Resolve(text) : text, wrong);
        });
        if (asked == _folderLooked && WorktreeForm.IsVisible) WorktreeForm.ShowFolder(text, folder, problem);
    }

    private async Task AddWorktreeAsync(WorktreeChoice choice)
    {
        if (WorktreeWriter is not { } writer || Repository is not { } repository || CommonDirectory is not { } common) return;
        HideBar();
        var note = WorktreeForm.Problem;
        note.Text = null;
        var request = new WorktreeRequest(WorktreeFolder.Open(choice.Folder, common), choice.Branch, choice.Start.Commit)
        {
            NewFrom = choice.IsNew ? choice.Start : null,
            Follow = choice.Follow,
            Check = trees => WorktreeFolder.Require(choice.Folder, common, trees)
        };
        AddedWorktree? added = null;
        Exception? failure = null;
        var done = await ChangeAsync(OperationKind.AddWorktree, $"Adding a worktree for {choice.Branch}…", async token =>
            {
                try
                {
                    added = await writer.AddWorktreeAsync(repository, request, token);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    NoteWorktreeOutcome(ex);
                    throw;
                }
                WorktreeForm.Close();
            }, "Git could not add the worktree. Nothing was left behind.", "", note, refs: true);
        if (!done)
        {
            ShowWorktreeFailure(failure, note, "Adding the worktree was canceled. Nothing was changed.");
            return;
        }
        var problems = new List<string>();
        if (choice.Follow && !added!.Follows) problems.Add($"{choice.Branch} does not follow {choice.Start.Name}.");
        else if (added!.Problem != null) problems.Add("A Git hook reported a problem.");
        if (added.FilesDiffer) problems.Add("Some files are not as in the commit, so look at Changes there.");
        try
        {
            if (WorktreeAdded is { } open) await open(added.Worktree.Path);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            problems.Add("RepoLark could not open it. Use Add repository to do that.");
        }
        Tell($"Added the worktree {added.Worktree.Name} with {choice.Branch}.");
        if (problems.Count == 0) return;
        Problem.Text = $"The worktree {added.Worktree.Path} was added. {string.Join(" ", problems)}";
        Problem.Detail = added.Problem;
    }

    // The writer looked at everything again, so it knows.
    private void NoteWorktreeOutcome(Exception ex)
    {
        if (ex is WorktreeLeftException) Run?.Lose();
        else if (ex is OperationCanceledException) Run?.Stop(unchanged: true);
    }

    private void ShowWorktreeFailure(Exception? failure, ErrorNote note, string canceled)
    {
        // The card can be closed by now, as when the list cannot be read any more.
        if (!note.IsEffectivelyVisible && failure is not (null or OperationCanceledException)) note = Problem;
        if (failure is WorktreeLeftException or RecoveryException) ShowProblem(note, failure.Message, failure);
        else if (failure is UnauthorizedAccessException) ShowProblem(note, "RepoLark cannot write there. Choose another folder, or check who may write to it.", failure);
        // It was still waiting for its turn when there is no failure at all.
        else if (failure is OperationCanceledException || failure == null && note.Text == null) Report(canceled);
    }

    private async Task<T?> ReadForWorktreesAsync<T>(Func<IWorktreeEditor, Repository, CancellationToken, Task<T>> read) where T : class
    {
        if (WorktreeWriter is not { } writer || Repository is not { } repository) return null;
        var asked = _worktreeAsked;
        try
        {
            Report("Looking at the worktrees…");
            using var slot = await EnterReadAsync(_lifetime.Token);
            var found = await read(writer, repository, _lifetime.Token);
            // Something else was asked for, or changed, while this was read.
            return asked == _worktreeAsked && Repository == repository && !_writing ? found : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _worktreeAsked)
                ShowProblem(Branches.WorktreeList.Problem, ex is RefusedException or RepositoryRefusedException ? ex.Message : "Cannot look at the worktree. Refresh, then try again.", ex);
            return null;
        }
        finally
        {
            if (!IsBusy) Report(_lastRefresh);
        }
    }

    private static string KeptNote(StrandedCommits stranded) =>
        $"{(stranded.Count == 1 ? "1 commit is" : $"{stranded.Count:N0} commits are")} on no branch, up to {stranded.Tip.ShortId} {stranded.Tip.Subject}. "
        + $"RepoLark keeps {(stranded.Count == 1 ? "it" : "them")} first: see Recover lost commits.";

    internal async Task ReviewWorktreeAsync(string path, Control? opener)
    {
        if (CommonDirectory is not { } common || !ReadyToAskWorktree()) return;
        var folder = WorktreeFolder.Open(path, common);
        if (await ReadForWorktreesAsync((writer, repository, token) => writer.PreviewRemoveWorktreeAsync(repository, folder, token)) is not { } removal) return;
        var asked = _worktreeAsked;
        WorktreeHeld? held = null;
        if (removal.Blocked == null && HeldByWorktree is { } look) held = await look(path);
        if (asked != _worktreeAsked) return;
        var tree = removal.Worktree;
        var facts = new List<RefFact> { new("Folder", $"{tree.Path}\nThe folder is deleted with every file in it, and so is its log of what was checked out there.") };
        facts.Add(tree.BranchName is { } branch ? new("Branch", $"{branch} stays, with all its commits.")
            : new("Commits", removal.Stranded is { } stranded ? KeptNote(stranded) : "It is on no branch, and everything it has is on another one."));
        if (held?.Draft is { } draft) facts.Add(new("Commit draft", $"“{draft}” was being written there. Copy it if you still need it: it cannot be opened afterwards."));
        if (held?.IsOpen == true) facts.Add(new("Open tab", "Its tab closes."));
        var ignored = removal.Ignored;
        _worktreeOpener = opener;
        HideBar();
        WorktreeReview.Open(new($"Remove the worktree {tree.Name}?",
            "Nothing in it is uncommitted. Other worktrees, stashes and branches stay as they are.", "Remove worktree")
        {
            Facts = removal.Blocked == null ? facts : facts[..1].Select(_ => new RefFact("Folder", tree.Path)).ToArray(),
            Blocked = removal.Blocked,
            ListTitle = "Git ignores these, so no commit has them",
            Items = ignored,
            Confirm = ignored.Count == 0 ? null : $"Delete {MergeRules.Names(ignored)} too"
        }, opener);
        // Opening it closed whatever was there before.
        _leaving = (removal, folder);
    }

    private async Task RemoveWorktreeAsync(WorktreeRemoval reviewed, Repository folder, bool ignoredToo)
    {
        if (WorktreeWriter is not { } writer || Repository is not { } repository) return;
        HideBar();
        var note = WorktreeReview.Problem;
        note.Text = null;
        var tree = reviewed.Worktree;
        RemovedWorktree? removed = null;
        Exception? failure = null;
        var done = await ChangeAsync(OperationKind.RemoveWorktree, $"Removing {tree.Name}…", async token =>
            {
                // What the tab reads or watches there would be in the way on some systems.
                var reopen = CloseWorktree?.Invoke(tree.Path);
                try
                {
                    using var hold = HoldWorktree is { } holds ? await holds(tree.Path, token) : null;
                    removed = await writer.RemoveWorktreeAsync(repository, folder, reviewed, ignoredToo, token);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    NoteWorktreeOutcome(ex);
                    reopen?.Invoke();
                    throw;
                }
                WorktreeReview.Close();
            }, "Git could not remove the worktree. It is still there.", "", note, refs: true);
        if (!done)
        {
            ShowWorktreeFailure(failure, note, "Removing the worktree was canceled. Nothing was changed.");
            if (failure is RefusedException && _leaving != null) WorktreeReview.Outdate();
            return;
        }
        Tell($"Removed the worktree {tree.Name}." + (tree.BranchName is { } branch ? $" {branch} is still here." : "")
            + (removed!.Kept is { } kept ? $" {kept.Commit[..8]} is under Recover lost commits, Kept by RepoLark." : ""));
        if (!removed.FolderLeft) return;
        Problem.Text = $"Git no longer lists the worktree, but could not delete everything in {tree.Path}. Look at what is left there.";
        Problem.Detail = removed.Detail;
    }

    internal async Task ReviewMissingAsync(Control? opener)
    {
        if (!ReadyToAskWorktree()) return;
        if (await ReadForWorktreesAsync((writer, repository, token) => writer.MissingWorktreesAsync(repository, token)) is not { } missing) return;
        _worktreeOpener = opener;
        HideBar();
        var facts = missing.Where(entry => entry.Stranded != null).Select(entry => new RefFact(entry.Worktree.Name, KeptNote(entry.Stranded!))).ToArray();
        WorktreeReview.Open(new(missing.Count == 1 ? "Clear 1 missing entry?" : $"Clear {missing.Count:N0} missing entries?",
            "Git still lists these worktrees, but their folders are gone. Only the entries below go, with what was staged there. Branches and files stay. "
            + "Leave an entry if its folder was moved or is on a drive that is not connected: git worktree repair finds a moved one again.",
            missing.Count == 1 ? "Clear entry" : "Clear entries")
        {
            Facts = facts, ListTitle = "Folders that are gone", Items = missing.Select(entry => WorktreeRow.Create(entry.Worktree, false)).Select(row => $"{row.Path} ({row.At})").ToArray(),
            Blocked = missing.Count == 0 ? "No entry can be cleared. One that is locked stays, and so does one whose folder is still there without its .git file." : null
        }, opener);
        _clearing = missing;
    }

    private async Task ClearWorktreesAsync(IReadOnlyList<MissingWorktree> reviewed)
    {
        if (WorktreeWriter is not { } writer || Repository is not { } repository) return;
        HideBar();
        var note = WorktreeReview.Problem;
        note.Text = null;
        ClearedWorktrees? cleared = null;
        Exception? failure = null;
        var done = await ChangeAsync(OperationKind.ClearWorktrees, "Clearing missing worktrees…", async token =>
            {
                try
                {
                    cleared = await writer.ClearWorktreesAsync(repository, reviewed, token);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    NoteWorktreeOutcome(ex);
                    throw;
                }
                WorktreeReview.Close();
            }, "Git could not clear the entry. Nothing was changed.", "", note, refs: true);
        if (!done)
        {
            ShowWorktreeFailure(failure, note, "Clearing was canceled. Nothing was changed.");
            if (failure is RefusedException && _clearing != null) WorktreeReview.Outdate();
            return;
        }
        Tell($"Cleared {(cleared!.Cleared.Count == 1 ? "1 missing entry" : $"{cleared.Cleared.Count:N0} missing entries")}."
            + (cleared.Kept > 0 ? " Commits that were on no branch are under Recover lost commits, Kept by RepoLark." : ""));
        if (cleared.Problem is not { } problem) return;
        Problem.Text = $"{problem} The rest was left as it is.";
        Problem.Detail = cleared.Detail;
    }
}
