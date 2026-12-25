using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// A file in the conflict list, with what can be done to it.
internal sealed record ConflictRow(ConflictFile File, string Take, string State, bool HasFile)
{
    public string Path => File.Path;
    // A button takes a single underscore for the letter to press.
    public string TakeLabel => Take.Replace("_", "__");
    public bool Resolved => File.Resolved;
    public bool Open => !File.Resolved;
    // Stages what is on disk now, whichever side that came from.
    public string MarkText => File.Missing ? "Accept deletion" : File.MineDeleted || File.TheirsDeleted ? "Keep file as it is" : "Mark resolved";
    public string MarkTip => File.Missing ? "Stage that the file is gone" : "Stage the file as it is now";
    // Which of the two sides keeps a file that only one of them removed.
    public string? DeletedHint => File.Resolved || File.MineDeleted == File.TheirsDeleted ? null
        : File.MineDeleted ? $"Keep mine removes the file. {Take} keeps it." : $"Keep mine keeps the file. {Take} removes it.";
    public bool CanTryHere => Open && HasFile;
    // Why the file cannot be resolved line by line, as far as the list knows. Null when it can be tried.
    public string? NotHere => File.MineDeleted || File.TheirsDeleted ? "Only one side still has this file, so there are no lines to choose between"
        : File.TooLarge ? "Too large to resolve here. Take a side or open it in your editor"
        : File.Binary ? "Not a text file. Take a side or open it in your editor" : null;
    public string HereTip => NotHere ?? "Choose between the two versions conflict by conflict";
    public string Automation => $"{Path}, {State}";
    public string MineTip => File.MineDeleted ? "Removes the file, as your side did" : "Replaces the whole file with your version";
    public string TheirsTip => File.TheirsDeleted ? "Removes the file, as the other side did"
        : "Replaces the whole file with the other version";
}

// Takes the place of the file list while something is stopped on conflicts.
public partial class ConflictView : UserControl
{
    private bool _showing;
    private bool _enabled = true;

    public ConflictView() => InitializeComponent();

    internal event Action<string>? FileChosen;
    internal event Action<string, ConflictSide>? SideRequested;
    internal event Action<string>? MarkRequested;
    internal event Action<string>? ReopenRequested;
    internal event Action<string>? OpenRequested;
    internal event Action<string>? ResolveRequested;
    internal event Action? FinishRequested;
    internal event Action? AbortRequested;

    internal ConflictState? State { get; private set; }

    // Set when applying a stash led to this. Git keeps no trace of that, so it is only known until the last one is resolved.
    internal bool FromStash { get; set; }

    internal string? Selected => (Files.SelectedItem as ConflictRow)?.Path;

    // Off while Git runs.
    internal bool Ready
    {
        get => _enabled;
        set
        {
            _enabled = value;
            Files.IsEnabled = Abort.IsEnabled = value && !_locked;
            Finish.IsEnabled = value && !_locked && State is { Unresolved: 0 };
        }
    }

    private bool _locked;

    // On while one file is being resolved beside the list. Its choices would be lost by going on with another.
    internal bool Locked
    {
        set
        {
            _locked = value;
            Ready = _enabled;
        }
    }

    internal void Show(ConflictState? state, Func<string, bool> exists)
    {
        var was = Selected;
        State = state;
        if (state == null)
        {
            _showing = true;
            Files.ItemsSource = null;
            _showing = false;
            Problem.Text = null;
            FromStash = false;
            return;
        }
        var other = state.Theirs;
        var take = state.Operation switch
        {
            GitOperation.Revert => "Take the revert",
            GitOperation.None when FromStash => "Take the stash",
            GitOperation.None or GitOperation.Other => "Take theirs",
            _ => $"Take {other}"
        };
        var rows = state.Files.Select(file => new ConflictRow(file, take,
            file.Resolved ? "Resolved"
            : file.MineDeleted ? "Removed by you"
            : file.TheirsDeleted ? "Removed on the other side"
            : file.Missing ? "Deleted"
            : file.TooLarge ? "Too large to check"
            : file.Binary ? "Not a text file"
            : file.Markers == 0 ? "No markers left"
            : file.Markers == 1 ? "1 conflict" : $"{file.Markers:N0} conflicts",
            exists(file.Path))).ToArray();

        var (doing, noun) = state.Operation switch
        {
            GitOperation.Merge => ($"Merging {other}", "merge"),
            GitOperation.Rebase => ($"Rebasing onto {other}", "rebase"),
            GitOperation.CherryPick => ($"Cherry-picking {other}", "cherry-pick"),
            GitOperation.Revert => ($"Reverting {other}", "revert"),
            GitOperation.Other => ("Applying patches", null),
            GitOperation.Unknown => ("Git is part way through something", null),
            _ => ((string?)null, null)
        };
        var left = state.Unresolved;
        var count = $"{left:N0} of {(rows.Length == 1 ? "1 file" : $"{rows.Length:N0} files")} left to resolve";
        // Without files or a way to finish it here, there is nothing to count or call ready.
        Title.Text = doing == null ? count : rows.Length == 0 && noun == null ? doing
            : left == 0 ? $"{doing}: ready to finish" : $"{doing}: {count}";
        Hint.Text = state.Operation switch
        {
            GitOperation.Rebase when state is { Step: { } step, Steps: { } steps } => $"Commit {step} of {steps}",
            GitOperation.Revert => "Finishing leaves the revert staged for you to commit.",
            GitOperation.None when FromStash => "The stash is still in the list. Resolve each file, then commit.",
            GitOperation.None => "Resolve each file, then commit.",
            GitOperation.Other => "RepoLark cannot finish this. In a terminal, run git am --continue once every file "
                + "is resolved and staged, or git am --abort to go back.",
            GitOperation.Unknown => "RepoLark cannot tell what this is, so it changes nothing. Run git status in a "
                + "terminal and follow what it says.",
            _ => ""
        };
        Hint.IsVisible = Hint.Text.Length > 0;
        Finish.IsVisible = Abort.IsVisible = noun != null;
        Finish.Content = state.Operation == GitOperation.Rebase ? "Continue rebase" : $"Finish {noun}";
        Abort.Content = $"Abort {noun}";

        _showing = true;
        Files.ItemsSource = rows;
        // The file being looked at stays selected, and otherwise the first one still to do is.
        var next = rows.FirstOrDefault(row => row.Path == was && !row.Resolved)
            ?? rows.FirstOrDefault(row => !row.Resolved) ?? rows.FirstOrDefault(row => row.Path == was);
        Files.SelectedItem = next;
        _showing = false;
        Ready = _enabled;
        if (next != null) FileChosen?.Invoke(next.Path);
    }

    private void FileSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (!_showing && Selected is { } path) FileChosen?.Invoke(path);
    }

    private static string PathOf(object? sender) => ((ConflictRow)((Control)sender!).DataContext!).Path;

    private void KeepMine(object? sender, RoutedEventArgs e) => SideRequested?.Invoke(PathOf(sender), ConflictSide.Mine);
    private void TakeTheirs(object? sender, RoutedEventArgs e) => SideRequested?.Invoke(PathOf(sender), ConflictSide.Theirs);
    private void Mark(object? sender, RoutedEventArgs e) => MarkRequested?.Invoke(PathOf(sender));
    private void Reopen(object? sender, RoutedEventArgs e) => ReopenRequested?.Invoke(PathOf(sender));
    private void ResolveHere(object? sender, RoutedEventArgs e) => ResolveRequested?.Invoke(PathOf(sender));
    private void OpenFile(object? sender, RoutedEventArgs e) => OpenRequested?.Invoke(PathOf(sender));
    private void FinishClicked(object? sender, RoutedEventArgs e) => FinishRequested?.Invoke();
    private void AbortClicked(object? sender, RoutedEventArgs e) => AbortRequested?.Invoke();
}
