using Avalonia.Controls;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Making a branch at a commit in the history, or at any branch or tag.
public partial class WorkspaceView
{
    private void WireNewBranch()
    {
        HistoryView.Details.BranchRequested += commit =>
            AskForBranch(new(commit.Id), commit.Subject, HistoryView.Details.BranchButton);
        Branches.StartRequested += (start, opener, follow) => AskForBranch(start, null, opener, follow: follow);
        NewBranch.CreateRequested += async request => await CreateBranchAsync(request);
        SizeChanged += (_, _) => NewBranch.Fit(Bounds.Height);
    }

    internal void AskForBranch(BranchStart start, string? subject, Control? opener, bool switching = true, bool follow = true)
    {
        if (Writer == null || Repository == null || IsBusy) return;
        NewBranch.Open(start, subject, opener, switching, follow);
        UpdateNewBranch();
    }

    // Called when the status or refs were read again while the name is being typed.
    private void UpdateNewBranch()
    {
        if (NewBranch.Start is not { } start || _status is not { } status) return;
        var on = _currentBranch ?? (status.Head is { } head ? $"commit {head[..Math.Min(8, head.Length)]}" : status.Branch);
        NewBranch.ShowState(_refs.All.Branches, on, status.Files.Count);
        // A ref that moved is shown where it is now, and said so rather than swapped without a word.
        if (start.Ref == null || _refs.All.Commits.GetValueOrDefault(start.Ref) is not { } now || now == start.Commit) return;
        var moved = start with { Commit = now };
        NewBranch.ShowStart(moved);
        NewBranch.Problem.Text = $"{start.Name} has moved since you chose it. The branch now starts where it is.";
    }

    private async Task CreateBranchAsync(BranchRequest request)
    {
        if (Writer == null || Repository is not { } repository) return;
        HideBar();
        NewBranch.Problem.Text = null;
        var name = request.Name;
        var changed = _status?.Files.Count ?? 0;
        CreatedBranch? created = null;
        var done = await ChangeAsync(OperationKind.CreateBranch, $"Creating {name}…",
            async token => created = await Writer.CreateBranchAtAsync(repository, request, token),
            $"Cannot create {name}. Check what Git says, then try again.", "", NewBranch.Problem, refs: true);
        if (!done) return;
        NewBranch.Close();
        var made = created!;
        var said = $"Created {name} from {request.Start.Name}"
            + (made.Switched == null ? "." : $" and switched to it.{CameAlong(changed)}");
        if (made.Switched is { CanUndo: false }) Tell(said);
        else Offer(said, "Undo", () => UndoCreateBranchAsync(made));
        if (made.Problem is not { } problem) return;
        Problem.Text = request.Follow && !made.Follows ? $"{name} was created, but it does not follow {request.Start.Name}."
            : $"{name} was created, but a Git hook reported a problem.";
        Problem.Detail = problem;
    }

    private async Task UndoCreateBranchAsync(CreatedBranch created)
    {
        var repository = Repository!;
        var done = await ChangeAsync(OperationKind.RemoveBranch, $"Removing {created.Name}…",
            token => Writer!.UndoCreateBranchAtAsync(repository, created, token),
            $"Cannot remove {created.Name}. Check the repository, then try again.", "", Problem, refs: true);
        if (!done) return;
        Tell(created.Switched is not { } switched ? $"{created.Name} was removed."
            : $"Back on {(switched.Detached ? $"commit {switched.From[..8]}" : switched.From)}. {created.Name} was removed.");
    }
}
