using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Where to look. Reference is null for the commits that RepoLark keeps itself.
internal sealed record RecoverSource(string Title, string? Reference);

// One place HEAD or a branch was, or one commit that RepoLark kept.
internal sealed record RecoverRow(string Id, string What, DateTimeOffset? When, CommitKeeper Keeper, Commit? Commit)
{
    public RecoveryRef? Kept { get; init; }

    // Git can record the same thing twice in one second, and each is a row of its own.
    public bool Equals(RecoverRow? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);

    private string ShortId => Id[..8];
    public string Title => Commit?.Subject ?? "Deleted commit";
    public string Line => What.Length == 0 ? ShortId : $"{ShortId} · {What}";
    public string Tip => What.Length == 0 ? Id : $"{Id}\n{What}";
    public string Age => When == null ? "" : RelativeTime.Format(When, DateTimeOffset.Now) ?? $"{When.Value.LocalDateTime:d}";
    public string? ExactTime => When?.LocalDateTime.ToString("f");
    // No branch or tag has it, which is what the user is looking for.
    public bool IsLoose => Keeper is CommitKeeper.LogOnly or CommitKeeper.Recovery;

    public string State => Keeper switch
    {
        CommitKeeper.Ref => "In use",
        CommitKeeper.Recovery => "Kept by RepoLark",
        CommitKeeper.LogOnly => "On no branch",
        CommitKeeper.Gone => "Deleted",
        _ => "Not checked"
    };

    public string Explanation => Keeper switch
    {
        CommitKeeper.Ref => "A branch, tag or other ref still leads to this commit.",
        CommitKeeper.Recovery => "No branch or tag has this commit. RepoLark keeps it until you remove it.",
        CommitKeeper.LogOnly => "No branch or tag has this commit. Git deletes it some time after its last log entry expires.",
        CommitKeeper.Gone => "Git no longer has this commit, so it cannot be recovered here. Another clone or the remote may still have it.",
        _ => "Git could not check whether a branch still has this commit."
    };

    public string Automation => string.Join(", ", new[] { Title, What, State, ShortId, Age }.Where(text => text.Length > 0));

    public static RecoverRow Of(RefLogEntry entry) => new(entry.Commit, entry.Recorded, entry.When, entry.Keeper, entry.Details);

    public static RecoverRow Of(KeptCommit kept) => new(kept.Ref.Commit, Reason(kept.Ref.Kind), kept.Ref.When, kept.Keeper, kept.Details)
    {
        Kept = kept.Ref
    };

    private static string Reason(RecoveryKind kind) => kind switch
    {
        RecoveryKind.Amend => "Kept before amending",
        RecoveryKind.Reset => "Kept before a reset",
        RecoveryKind.Rebase => "Kept before a rebase",
        RecoveryKind.Replace => "Replaced on a remote",
        RecoveryKind.Branch => "Kept before deleting a local branch",
        RecoveryKind.Worktree => "Kept before removing a worktree",
        RecoveryKind.Submodule => "Kept before updating it as a submodule",
        _ => "Kept for an unknown reason"
    };
}

// Commits that Git's logs or RepoLark still know, in place of the history. The details beside it show the selected one.
public partial class RecoverView : UserControl
{
    private const string LogLimits = ", the newest first. Only commits can come back here, not changes you "
        + "never committed or files Git did not track. Git drops entries after about 90 days, or 30 when no branch has the commit.";
    private const string KeptLimits = "Commits that RepoLark kept before replacing them. They stay on this computer, are not pushed, "
        + "and are kept until you remove them.";

    private readonly ObservableCollection<RecoverRow> _rows = [];
    private bool _filling;

    public RecoverView()
    {
        InitializeComponent();
        Entries.ItemsSource = _rows;
        // A form above takes most of a short window. The list needs what is left.
        SizeChanged += (_, _) => Limits.IsVisible = Bounds.Height >= 320;
    }

    internal event Action? LeaveRequested;
    internal event Action? SourceChosen;
    internal event Action? MoreRequested;
    internal event Action<RecoverRow>? RowSelected;
    internal event Action<RecoverRow>? RestoreRequested;
    internal event Action<RecoverRow>? ResetRequested;
    internal event Action<RecoverRow>? RemoveRequested;

    internal bool CanWrite { get; set; }
    // The name of what can be reset to a commit, or null when nothing can.
    internal string? Resets { get; set; }
    internal RecoverSource? Source => Sources.SelectedItem as RecoverSource;
    internal RecoverRow? Selected => Entries.SelectedItem as RecoverRow;

    // Keeps the place that was chosen while it is still there. Otherwise the first one.
    internal void SetSources(IReadOnlyList<RecoverSource> sources)
    {
        var chosen = Source;
        _filling = true;
        Sources.ItemsSource = sources;
        Sources.SelectedItem = chosen != null && sources.Contains(chosen) ? chosen : sources[0];
        _filling = false;
    }

    // Starts the list again.
    internal void Begin()
    {
        _rows.Clear();
        Problem.Text = null;
        Nothing.IsVisible = More.IsVisible = false;
        Limits.Text = Source?.Reference == null ? KeptLimits : (Source.Reference == "HEAD" ? "Every commit you were at" : "Every commit this branch was at") + LogLimits;
        Count.Text = "Reading…";
    }

    // Empty says why there is nothing, for when that is so.
    internal void Add(IEnumerable<RecoverRow> rows, bool more, string empty)
    {
        foreach (var row in rows) _rows.Add(row);
        More.IsVisible = more;
        Nothing.Text = empty;
        Nothing.IsVisible = _rows.Count == 0 && !more;
        Count.Text = _rows.Count == 0 ? "" : Source?.Reference == null
            ? _rows.Count == 1 ? "1 commit" : $"{_rows.Count:N0} commits"
            : _rows.Count == 1 ? "1 entry" : $"{_rows.Count:N0}{(more ? "+" : "")} entries";
    }

    internal void Fail(string text, string? detail)
    {
        if (_rows.Count == 0) Count.Text = "";
        Problem.Text = text;
        Problem.Detail = detail;
    }

    internal void Deselect() => Entries.SelectedIndex = -1;

    internal void FocusList()
    {
        if (Selected is { } row && Entries.ContainerFromItem(row) is { } item) item.Focus(NavigationMethod.Tab);
        else Sources.Focus(NavigationMethod.Tab);
    }

    private void SourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_filling && Source != null) SourceChosen?.Invoke();
    }

    private void EntryChanged(object? sender, SelectionChangedEventArgs e)
    {
        var row = Selected;
        Chosen.IsVisible = row != null;
        if (row == null) return;
        ChosenText.Text = row.Explanation;
        Restore.IsVisible = CanWrite && row.Commit != null;
        ResetHere.IsVisible = CanWrite && Resets != null && row.Commit != null;
        ResetHere.Content = new TextBlock { Text = $"Reset {Resets} to this commit…", TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        Remove.IsVisible = CanWrite && row.Kept != null;
        RowSelected?.Invoke(row);
    }

    private void MoreClicked(object? sender, RoutedEventArgs e) => MoreRequested?.Invoke();

    private void RestoreClicked(object? sender, RoutedEventArgs e)
    {
        if (Selected is { Commit: not null } row) RestoreRequested?.Invoke(row);
    }

    private void ResetClicked(object? sender, RoutedEventArgs e)
    {
        if (Selected is { Commit: not null } row) ResetRequested?.Invoke(row);
    }

    private void RemoveClicked(object? sender, RoutedEventArgs e)
    {
        if (Selected is { Kept: not null } row) RemoveRequested?.Invoke(row);
    }

    private void LeaveClicked(object? sender, RoutedEventArgs e) => LeaveRequested?.Invoke();

    // Escape goes back from any of its controls.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        LeaveRequested?.Invoke();
        e.Handled = true;
    }
}
