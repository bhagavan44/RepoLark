using CommunityToolkit.Mvvm.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Writing the message of an amended commit. It has boxes of its own, so the draft of the next commit is never touched
// and comes back as it was.
internal sealed partial class WorkingChangesViewModel
{
    private string _amendOriginal = "";
    // What the boxes started with. Until they are edited, the message is the original to the letter.
    private (string? Summary, string? Description) _amendLoaded;

    // The commit being amended, or null when the boxes are for a new one.
    [ObservableProperty]
    public partial Commit? AmendOf { get; private set; }

    [ObservableProperty]
    public partial string? AmendSummary { get; set; }

    [ObservableProperty]
    public partial string? AmendDescription { get; set; }

    // The branch no longer has that commit as its latest. The message stays to be read and copied.
    [ObservableProperty]
    public partial bool AmendMoved { get; set; }

    // Why Amend cannot be turned on, or null when it can.
    [ObservableProperty]
    public partial string? AmendBlocked { get; set; } = "Amending is not available here.";

    public bool Amending => AmendOf != null;
    public bool Drafting => !Amending;
    // Turning it off is always possible.
    public bool CanAmend => CanWrite && (Amending || AmendBlocked == null);
    public string AmendTip => Amending ? "Go back to your new commit" : AmendBlocked ?? "Replace the latest commit with a new one";
    public string AmendNote => AmendOf is not { } commit ? ""
        : AmendMoved ? "The branch has changed since. Turn Amend off and on again to start from its latest commit."
        : $"Amending {commit.ShortId} {commit.Subject}";

    public string AmendMessage => (AmendSummary, AmendDescription) == _amendLoaded ? _amendOriginal
        : string.IsNullOrWhiteSpace(AmendSummary) ? "" : CommitMessage.Build(null, AmendSummary, AmendDescription);

    // Text is what to start from, when it is not the message of the commit.
    public void StartAmending(Commit commit, string message, string? text = null)
    {
        static (string?, string?) Split(string message)
        {
            var end = message.IndexOf('\n');
            return end < 0 ? (message, null) : (message[..end].TrimEnd('\r'), message[end..].Trim('\r', '\n') is { Length: > 0 } rest ? rest : null);
        }
        _amendOriginal = message;
        _amendLoaded = Split(message);
        (AmendSummary, AmendDescription) = Split(text ?? message);
        AmendMoved = false;
        AmendOf = commit;
    }

    public void StopAmending() => (AmendOf, AmendSummary, AmendDescription) = (null, null, null);

    partial void OnAmendOfChanged(Commit? value)
    {
        OnPropertyChanged(nameof(Amending));
        OnPropertyChanged(nameof(Drafting));
        OnPropertyChanged(nameof(ShowType));
        OnPropertyChanged(nameof(PushTip));
        AmendStateChanged();
    }

    partial void OnAmendMovedChanged(bool value) => AmendStateChanged();
    partial void OnAmendBlockedChanged(string? value) => AmendStateChanged();
    partial void OnAmendSummaryChanged(string? value) => AmendStateChanged();
    partial void OnAmendDescriptionChanged(string? value) => UpdateActions();

    private void AmendStateChanged()
    {
        CountTitle();
        OnPropertyChanged(nameof(CanAmend));
        OnPropertyChanged(nameof(AmendTip));
        OnPropertyChanged(nameof(AmendNote));
        UpdateActions();
    }

    // The buttons while amending. Nothing is written before the review.
    private void UpdateAmendActions()
    {
        if (!Amending) return;
        var unchanged = _allStaged == 0 && AmendMessage == _amendOriginal;
        var written = !string.IsNullOrWhiteSpace(AmendSummary);
        if (CommitTarget != null)
            CommitText = AmendMoved ? "The branch has moved" : !written ? "Add a summary"
                : unchanged ? "Edit the message or stage files" : "Review the amend…";
        CanCommit = CanWrite && !Busy && CommitTarget != null && !AmendMoved && !_conflicts && written && !unchanged;
        CommitNote = !CanCommit ? "" : _detached ? "HEAD is detached" : $"{CommitShortcut} to review";
        CanCommitAndPush = false;
    }
}
