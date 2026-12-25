using Avalonia.Automation;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What the repository's workflow changes here: commit titles, protected branches and which branches are kept.
public partial class WorkspaceView
{
    internal Func<Workflow?> AssignedTo { get; set; } = () => null;
    // For a repository without a workflow.
    internal Func<CommitTitles> DefaultTitles { get; set; } = () => CommitTitles.Any;

    // Called when the workflow or a setting changes.
    internal void ApplyWorkflow()
    {
        var workflow = AssignedTo();
        LocalView.Model.Titles = workflow?.CommitTitles ?? DefaultTitles();
        _refs.Workflow = workflow;
        if (_status != null) ShowSync(_status);
    }

    // The protected branch that a commit made here is on, or would be pushed to. Null when there is none.
    private string? ProtectedBranch(RepositoryStatus status)
    {
        if (AssignedTo() is not { } workflow || _currentBranch is not { } current) return null;
        if (workflow.Protects(current)) return current;
        // A branch under another name can follow a protected one, and its push goes there.
        var slash = status.Upstream?.IndexOf('/') ?? -1;
        var followed = slash > 0 ? status.Upstream![(slash + 1)..] : null;
        return followed != null && workflow.Protects(followed) ? followed : null;
    }

    private void ShowProtection(RepositoryStatus status)
    {
        var branch = ProtectedBranch(status);
        BranchLock.IsVisible = branch != null;
        AutomationProperties.SetHelpText(BranchPicker, branch == null ? null : "Protected branch");
        LocalView.ShowProtected(status.Files.Count > 0 ? branch : null, _currentBranch);
        if (branch != null)
            LocalView.Model.Push = (false, $"{branch} is protected, so the remote will refuse the push.");
    }

    // A name for the new branch, from the message typed so far.
    private string SuggestBranch()
    {
        var words = new string((LocalView.Model.Summary ?? "").ToLowerInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var slug = string.Join('-', words);
        if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
        var name = "feature/" + (slug.Length == 0 ? "changes" : slug);
        var taken = _refs.All.Branches.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = name;
        for (var number = 2; taken.Contains(free); number++) free = $"{name}-{number}";
        return free;
    }

    private async Task MoveChangesAsync(string name)
    {
        if (Writer == null || Repository is not { } repository) return;
        HideBar();
        var count = _status?.Files.Count ?? 0;
        NewBranch? created = null;
        var done = await ChangeAsync(OperationKind.CreateBranch, $"Creating {name}…",
            async token => created = await Writer.CreateBranchAsync(repository, name, token),
            $"Cannot create {name}. Nothing was changed.", "");
        if (!done) return;
        var said = $"Moved {(count == 1 ? "1 changed file" : $"{count:N0} changed files")} to {name}.";
        if (created!.Tip == null) Tell(said);
        else Offer(said, "Undo", () => UndoMoveAsync(created));
    }

    private async Task UndoMoveAsync(NewBranch created)
    {
        var repository = Repository!;
        var done = await ChangeAsync(OperationKind.RemoveBranch, "Switching back…",
            token => Writer!.UndoCreateBranchAsync(repository, created, token),
            "Cannot switch back. Check the repository, then try again.", "");
        if (done) Tell($"Back on {created.Switched.From}. {created.Switched.To} was removed.");
    }
}
