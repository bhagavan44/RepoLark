using Avalonia.Controls;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Renaming and deleting one branch, and making and deleting local tags. Nothing here touches a remote.
public partial class WorkspaceView
{
    // What the open form or preview is about. At most one is set.
    private LocalBranch? _renaming;
    private BranchStart? _tagging;
    private (LocalBranch Branch, string Base, string? BaseTip, bool MissingReview)? _deleting;
    private TagDetails? _removing;
    // Only the latest preview asked for is shown.
    private int _previewed;

    // Null takes the writer and the reader, which can do this when they are Git's.
    internal IRefEditor? RefEditor { get; set; }
    internal ITagReader? TagReader { get; set; }

    private IRefEditor? Editor => Writer == null ? null : RefEditor ?? Writer as IRefEditor;

    private void WireRefs()
    {
        Branches.RenameRequested += AskForName;
        Branches.TagRequested += (start, opener) => AskForTag(start, null, opener);
        HistoryView.Details.TagRequested += commit =>
            AskForTag(new(commit.Id), commit.Subject, HistoryView.Details.TagButton);
        Branches.DeleteRequested += async (name, opener) => await PreviewDeleteAsync(name, opener);
        Branches.DeleteTagRequested += async (name, opener) => await PreviewDeleteTagAsync(name, opener);
        RefForm.Accepted += async (name, message) =>
        {
            if (_renaming is { } branch) await RenameBranchAsync(branch, name);
            else if (_tagging is { } start) await CreateTagAsync(new(name, start) { Message = message });
        };
        RefForm.Closed += () => (_renaming, _tagging) = (null, null);
        RefReview.DeleteRequested += async () =>
        {
            if (_deleting is { } branch) await DeleteBranchAsync(branch.Branch, branch.Base, branch.MissingReview ? branch.BaseTip : null);
            else if (_removing is { } tag) await DeleteTagAsync(tag);
        };
        RefReview.Closed += () => (_deleting, _removing) = (null, null);
        // One question at a time.
        NewBranch.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && NewBranch.IsVisible) CloseRefForms();
        };
        SizeChanged += (_, _) =>
        {
            RefForm.Fit(Bounds.Height);
            RefReview.Fit(Bounds.Height);
        };
    }

    private void CloseRefForms()
    {
        _previewed++;
        RefForm.Close();
        RefReview.Close();
    }

    private bool ReadyToAsk()
    {
        if (Editor == null || Repository == null || IsBusy) return false;
        CloseRefForms();
        NewBranch.Close();
        return true;
    }

    private LocalBranch? Local(string name) => _refs.Report.Branches.FirstOrDefault(branch => branch.Name == name);

    internal void AskForName(string name, Control? opener)
    {
        if (!ReadyToAsk() || Local(name) is not { } branch) return;
        _renaming = branch;
        RefForm.ShowAt(branch.Tip, null);
        RefForm.Open($"Rename {name}", name,
            // The name it has is no mistake, but there is nothing to do yet.
            to => to == name ? "" : BranchNames.Check(to, _refs.All.Branches.Where(other => other != name)),
            (to, _) => RenameEffect(_renaming ?? branch, to), opener);
    }

    private string RenameEffect(LocalBranch branch, string to)
    {
        var text = new List<string>();
        if (branch.Name == _currentBranch) text.Add("You are on this branch, and stay on it.");
        else if (branch.Worktree != null) text.Add($"It is checked out in {branch.Worktree}, which stays on it under the new name.");
        text.Add(branch.Upstream == null ? "It follows no other branch, and nothing changes on any remote."
            : $"It keeps following {branch.Upstream}, so Pull and Push still use that name. Nothing changes on the remote.");
        var followers = _refs.Report.Branches.Where(other => other.Upstream == branch.Name).Select(other => other.Name).ToArray();
        if (followers.Length > 0)
            text.Add($"{string.Join(", ", followers)} {(followers.Length == 1 ? "follows" : "follow")} it under the old name, and will be without an upstream until you set it again.");
        if (_refs.Workflow is { } workflow && workflow.HasStage(branch.Name) && !workflow.HasStage(to))
            text.Add($"{branch.Name} is a stage of the workflow {workflow.Name}, which does not know it by another name.");
        return string.Join(" ", text);
    }

    internal void AskForTag(BranchStart start, string? subject, Control? opener)
    {
        if (!ReadyToAsk()) return;
        _tagging = start;
        RefForm.ShowAt(start.Commit, subject);
        RefForm.Open($"New tag at {start.Name}", null, name => TagNames.Check(name, _refs.All.Tags),
            (_, message) => (message
                    ? "An annotated tag: it keeps the message, your name and the date, and is signed if your Git settings sign tags."
                    : "A lightweight tag: only a name for the commit, never signed. Add a message for an annotated one.")
                + " It stays on this computer: RepoLark does not push tags.", opener);
    }

    // Called when the status or refs were read again while a form or preview is open.
    private void UpdateRefForms()
    {
        if (_renaming is { } branch)
        {
            // One that is gone keeps the form, and is refused with the reason.
            if (Local(branch.Name) is { } now)
            {
                _renaming = now;
                RefForm.ShowAt(now.Tip, null);
                if (now.Tip != branch.Tip) RefForm.Problem.Text = $"{branch.Name} has moved since you chose it. This is where it is now.";
            }
        }
        else if (_tagging is { Ref: { } reference } start && _refs.All.Commits.GetValueOrDefault(reference) is { } commit
            && commit != start.Commit)
        {
            _tagging = start with { Commit = commit };
            RefForm.ShowAt(commit, null);
            RefForm.Problem.Text = $"{start.Name} has moved since you chose it. The tag is now made where it is.";
        }
        RefForm.Check();

        if (_deleting is { } deleting && (Local(deleting.Branch.Name) != deleting.Branch
                || _refs.Workflow?.HasStage(deleting.Branch.Name) == true || deleting.Base != _refs.Report.Base
                || deleting.Branch.Name == _currentBranch || BaseTip() != deleting.BaseTip))
            RefReview.Block($"{deleting.Branch.Name} or the default branch changed since this was read. Close this and look again.");
        // Which object the tag holds is checked again before it is deleted.
        if (_removing is { } tag && (!_refs.All.Tags.Contains(tag.Name)
                || tag.TargetType == "commit" && _refs.All.Commits.GetValueOrDefault("refs/tags/" + tag.Name) is { } at && at != tag.Target))
            RefReview.Block($"The tag {tag.Name} changed since this was read. Close this and look again.");
    }

    private string? BaseTip() => _refs.Report.Base is { } name ? _refs.All.Commits.GetValueOrDefault(name) : null;

    private async Task RenameBranchAsync(LocalBranch branch, string to)
    {
        if (Editor is not { } editor || Repository is not { } repository) return;
        HideBar();
        RefForm.Problem.Text = null;
        RenamedBranch? renamed = null;
        var done = await ChangeAsync(OperationKind.RenameBranch, $"Renaming {branch.Name}…",
            async token =>
            {
                renamed = await editor.RenameBranchAsync(repository, new(branch.Name, to, branch.Tip), token);
                KeepPushes(branch.Name, to);
            },
            $"Cannot rename {branch.Name}. Check what Git says, then try again.", "", RefForm.Problem, refs: true);
        if (!done) return;
        RefForm.Close();
        var said = $"Renamed {branch.Name} to {to}.";
        if (branch.Upstream != null && renamed!.Problem == null) said += $" It still follows {branch.Upstream}.";
        Offer(said, "Undo", () => UndoRenameAsync(renamed!));
        if (renamed!.Problem is not { } problem) return;
        Problem.Text = $"{branch.Name} is now {to}, but Git could not finish the rename. Check what the branch follows.";
        Problem.Detail = problem;
    }

    private async Task UndoRenameAsync(RenamedBranch renamed)
    {
        var (editor, repository) = (Editor!, Repository!);
        var done = await ChangeAsync(OperationKind.RenameBranch, $"Renaming {renamed.Name} back…",
            async token =>
            {
                await editor.UndoRenameBranchAsync(repository, renamed, token);
                KeepPushes(renamed.Name, renamed.From);
            },
            $"Cannot rename {renamed.Name} back. Check the repository, then try again.", "", Problem, refs: true);
        if (done) Tell($"The branch is named {renamed.From} again.");
    }

    // A push that was refused or cut off is about the branch, whatever its name.
    private void KeepPushes(string from, string to)
    {
        if (_refusal?.Branch == from) _refusal = _refusal with { Branch = to };
        if (_lost?.Branch == from) _lost = _lost with { Branch = to };
        // Anything under the new name was about an earlier branch.
        _unsettled.Remove(to);
        if (_unsettled.Remove(from, out var request)) _unsettled[to] = request with { Branch = to };
    }

    private static RefFact At(string label, string id, string? subject) =>
        new(label, string.IsNullOrEmpty(subject) ? id : $"{id} · {subject}");

    private async Task PreviewDeleteAsync(string name, Control? opener)
    {
        if (!ReadyToAsk() || Local(name) is not { } branch) return;
        var asked = _previewed;
        Branches.Problem.Text = null;
        var (report, repository, baseTip) = (_refs.Report, Repository!, BaseTip());
        var into = report.Base?["refs/remotes/".Length..];
        BranchComparison? comparison = null;
        try
        {
            if (baseTip != null && Reader is IBranchComparer comparer)
            {
                using var slot = await EnterReadAsync(_lifetime.Token);
                comparison = await comparer.CompareAsync(repository, branch.Tip, baseTip, _lifetime.Token);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _previewed) ShowProblem(Branches.Problem, $"Cannot read what is on {name}. Refresh, then try again.", ex);
            return;
        }
        // Something else was asked for, or changed, while this was read.
        if (asked != _previewed || Repository != repository || _writing || Local(name) != branch || BaseTip() != baseTip) return;

        var own = comparison?.Ahead ?? 0;
        var facts = new List<RefFact>
        {
            At("Tip", branch.Tip, (own > 0 ? comparison!.OnlyOurs : comparison?.Base == null ? [] : [comparison.Base])
                .FirstOrDefault(commit => commit.Id == branch.Tip)?.Subject)
        };
        if (comparison != null)
            facts.Add(comparison.Base is { } parted ? parted.Id == branch.Tip ? new("Merge base", $"The tip itself, which is in {into}")
                : At("Merge base", parted.Id, parted.Subject) : new("Merge base", $"None with {into}"));
        facts.Add(new("Upstream", branch.Upstream == null ? "None" : branch.Ahead == null ? $"{branch.Upstream}, which is gone"
            : branch.Ahead > 0 ? $"{branch.Upstream}, which lacks {branch.Ahead:N0} of its commits" : branch.Upstream));
        facts.Add(new("Checked out", name == _currentBranch ? "Here" : branch.Worktree ?? "Nowhere"));
        var missingReview = own > 0 && BranchRow.IsMissing(branch);
        var blocked = name == _currentBranch ? $"You are on {name}. Switch to another branch first."
            : branch.Worktree != null ? $"{name} is checked out in another working tree, so it cannot be deleted."
            : comparison == null ? "The remote does not record a default branch, so RepoLark cannot tell whether this one is merged."
            : name == report.BaseName ? $"{name} is the default branch, so it is not deleted."
            : _refs.Workflow is { } workflow && workflow.HasStage(name)
                ? $"{name} is a stage of the workflow {workflow.Name}, so it is not deleted."
            : missingReview ? null
            : own > 0 ? $"{(own == 1 ? "1 commit" : $"{own:N0} commits")} on {name} {(own == 1 ? "is" : "are")} not in {into}. "
                + "This branch must be merged before deletion."
            : null;
        var effect = $"Every commit on it is in {into}. Only the branch on this computer is deleted. Any copy on a remote stays.";
        if (missingReview && blocked == null)
        {
            var commits = comparison!.OnlyOurs;
            facts.AddRange(commits.Select(c => At("Unmerged", c.Id[..8], c.Subject)));
            var count = own == 1 ? "1 commit is" : $"{own:N0} commits are";
            var shown = commits.Count < own ? $" Showing the newest {commits.Count:N0}." : "";
            effect = $"{count} not in {into}.{shown} RepoLark will keep the tip in Recover lost commits before deleting the local branch.";
        }
        _deleting = (branch, report.Base ?? "", baseTip, missingReview);
        RefReview.Open($"Delete {name}?", facts, effect, "Delete branch", blocked, opener, missingReview);
    }

    private async Task DeleteBranchAsync(LocalBranch branch, string baseRef, string? reviewedBase)
    {
        if (Editor is not { } editor || Repository is not { } repository) return;
        HideBar();
        RefReview.Problem.Text = null;
        DeletedBranch? deleted = null;
        var done = await ChangeAsync(OperationKind.DeleteBranch, $"Deleting {branch.Name}…",
            async token => deleted = reviewedBase == null
                ? await editor.DeleteBranchAsync(repository, baseRef, branch, token)
                : await editor.DeleteMissingAsync(repository, baseRef, reviewedBase, branch, token),
            $"Cannot delete {branch.Name}. Check what Git says, then try again.", "", RefReview.Problem, refs: true);
        if (!done) return;
        RefReview.Close();
        Offer($"Deleted {branch.Name} from this computer.", "Undo", () => RestoreBranchesAsync([deleted!]));
    }

    private async Task CreateTagAsync(TagRequest request)
    {
        if (Editor is not { } editor || Repository is not { } repository) return;
        HideBar();
        RefForm.Problem.Text = null;
        var name = request.Name;
        string? holds = null;
        var done = await ChangeAsync(OperationKind.CreateTag, $"Creating {name}…",
            async token => holds = await editor.CreateTagAsync(repository, request, token),
            $"Cannot create the tag {name}. Check what Git says, then try again.", "", RefForm.Problem, refs: true);
        if (!done) return;
        RefForm.Close();
        Offer($"Created the tag {name} at {request.Start.Name}.", "Undo", async () =>
        {
            if (await ChangeAsync(OperationKind.DeleteTag, $"Removing {name}…",
                    token => editor.DeleteTagAsync(repository, name, holds!, token),
                    $"Cannot remove the tag {name}. Check the list, then try again.", "", Problem, refs: true))
                Tell($"The tag {name} was removed.");
        });
    }

    private async Task PreviewDeleteTagAsync(string name, Control? opener)
    {
        if (!ReadyToAsk() || (TagReader ?? Reader as ITagReader) is not { } reader) return;
        var asked = _previewed;
        Branches.Problem.Text = null;
        var repository = Repository!;
        TagDetails? tag;
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            tag = await reader.TagAsync(repository, name, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _previewed) ShowProblem(Branches.Problem, $"Cannot read the tag {name}. Refresh, then try again.", ex);
            return;
        }
        if (asked != _previewed || Repository != repository || _writing) return;
        if (tag == null)
        {
            Branches.Problem.Text = $"There is no tag named {name} any more. Refresh to update the list.";
            return;
        }
        var facts = new List<RefFact> { new("Kind", !tag.Annotated ? "Lightweight" : tag.Signed ? "Annotated and signed" : "Annotated") };
        if (tag.Annotated) facts.Add(At("Tag object", tag.Object, tag.Subject));
        facts.Add(At("Points at", tag.TargetType == "commit" ? tag.Target : $"{tag.TargetType} {tag.Target}", tag.Commit?.Subject));
        if (tag.Tagger != null)
            facts.Add(new("Tagged by", tag.When is { } when ? $"{tag.Tagger}, {when.LocalDateTime:f}" : tag.Tagger));
        _removing = tag;
        RefReview.Open($"Delete the tag {name}?", facts,
            "Only the tag on this computer is deleted. The commit stays. A remote that has the tag keeps it, and a fetch can bring it back.",
            "Delete tag", null, opener);
    }

    private async Task DeleteTagAsync(TagDetails tag)
    {
        if (Editor is not { } editor || Repository is not { } repository) return;
        HideBar();
        RefReview.Problem.Text = null;
        var done = await ChangeAsync(OperationKind.DeleteTag, $"Deleting {tag.Name}…",
            token => editor.DeleteTagAsync(repository, tag.Name, tag.Object, token),
            $"Cannot delete the tag {tag.Name}. Check what Git says, then try again.", "", RefReview.Problem, refs: true);
        if (!done) return;
        RefReview.Close();
        Offer($"Deleted the tag {tag.Name} from this computer.", "Undo", async () =>
        {
            if (await ChangeAsync(OperationKind.RestoreTag, $"Restoring {tag.Name}…",
                    token => editor.RestoreTagAsync(repository, tag.Name, tag.Object, token),
                    $"Cannot restore the tag {tag.Name}. It held {tag.Object}.", "", Problem, refs: true))
                Tell($"Restored the tag {tag.Name}.");
        });
    }
}
