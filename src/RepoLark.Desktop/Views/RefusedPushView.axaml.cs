using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// A commit that is on the remote and not here.
internal sealed record IncomingRow(string Id, string Subject, string By);

// Stays under the repository header while a refused push has not been dealt with.
public partial class RefusedPushView : UserControl
{
    public RefusedPushView() => InitializeComponent();

    internal event Action? PullRequested;
    internal event Action? SeeRequested;
    internal event Action? ReplaceRequested;
    internal event Action? ConfirmRequested;
    internal event Action? CancelRequested;

    // Keeps the view below usable in a short window: two lines of Git's message, and a list that scrolls early.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
        // Whole lines, so that none is cut through.
        MessageScroll.MaxHeight = compact ? 30 : 60;
        List.MaxHeight = Math.Clamp(height - 500, 48, 220);
    }

    // Git's words, with the reason first: the refused branch, then what the server said.
    internal void ShowMessage(string message) => Message.Text = string.Join('\n', message.Split('\n')
        .Select(line => line.TrimEnd())
        .Where(line => line.Length > 0 && line != "Done" && !line.StartsWith("To ", StringComparison.Ordinal))
        .OrderBy(line => line.StartsWith('!') ? 0 : line.StartsWith("remote:", StringComparison.Ordinal) ? 1 : 2));

    // Off while Git runs.
    internal bool Ready { set => Buttons.IsEnabled = value; }

    // total can be more than the commits that were read.
    internal void ShowList(IReadOnlyList<Commit> commits, int total)
    {
        var now = DateTimeOffset.Now;
        var rows = commits.Select(commit => new IncomingRow(commit.Id[..Math.Min(7, commit.Id.Length)], commit.Subject,
            commit.When is { } when && RelativeTime.Format(when, now) is { } age ? $"{commit.Author}, {age}" : commit.Author))
            .ToList();
        if (total > rows.Count) rows.Add(new("", $"and {total - rows.Count:N0} more", ""));
        Commits.ItemsSource = rows;
        List.Offset = default;
        List.IsVisible = true;
    }

    internal void Collapse()
    {
        Commits.ItemsSource = null;
        List.IsVisible = false;
    }

    private void PullClicked(object? sender, RoutedEventArgs e) => PullRequested?.Invoke();
    private void SeeClicked(object? sender, RoutedEventArgs e) => SeeRequested?.Invoke();
    private void ReplaceClicked(object? sender, RoutedEventArgs e) => ReplaceRequested?.Invoke();
    private void ConfirmClicked(object? sender, RoutedEventArgs e) => ConfirmRequested?.Invoke();
    private void CancelClicked(object? sender, RoutedEventArgs e) => CancelRequested?.Invoke();
}
