using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// How submodules read in the list and in the review.
internal static class SubmoduleText
{
    public static string Short(string? id) => id == null ? "no commit" : id[..Math.Min(8, id.Length)];

    public static string Address(RemoteAddress address, bool plain = false) => address.Transport switch
    {
        _ when address.Blocked != null => address.Display,
        RemoteTransport.Local => $"{address.Display} (a folder on this computer)",
        RemoteTransport.Ssh => $"{address.Display} (SSH)",
        RemoteTransport.Git => $"{address.Display} (not encrypted)",
        _ => plain ? $"{address.Display} (HTTP, not encrypted)" : address.Display
    };

    // Where its commit stands against the recorded one.
    public static string Standing(Submodule submodule) => submodule switch
    {
        { IsAtRecorded: true } => "At the recorded commit",
        { Work: { Ahead: { } ahead, Behind: { } behind } } => (ahead, behind) switch
        {
            (_, 0) => $"{ahead:N0} ahead of the recorded commit",
            (0, _) => $"{behind:N0} behind the recorded commit",
            _ => $"Diverged: {ahead:N0} ahead of the recorded commit, {behind:N0} behind"
        },
        _ => "At another commit than the recorded one"
    };

    public static string State(Submodule submodule)
    {
        var parts = new List<string>();
        if (submodule.IsConflicted) parts.Add("Has a conflict in this repository");
        else if (submodule.Recorded == null) parts.Add("Not in the index");
        if (!submodule.IsListed) parts.Add("No entry in .gitmodules");
        else if (submodule.Source == null && submodule.Refused == null) parts.Add("No address in .gitmodules");
        switch (submodule.Place.Kind)
        {
            case SubmodulePlaceKind.Missing: parts.Add("Not initialized, its folder is missing"); break;
            case SubmodulePlaceKind.Empty: parts.Add("Not initialized"); break;
            case SubmodulePlaceKind.Files: parts.Add("Files but no repository in its folder"); break;
            case SubmodulePlaceKind.Repository:
                if (submodule.Recorded != null) parts.Add(Standing(submodule));
                if (submodule.Unread is { } unread) parts.Add(unread);
                else if (submodule.Work is not { } work) parts.Add("Not trusted, so its changes were not looked for");
                else
                {
                    if (work.Operation != GitOperation.None) parts.Add("Something unfinished in it");
                    if (work.Conflicted > 0) parts.Add($"{work.Conflicted:N0} conflicted");
                    if (work.Changed > 0) parts.Add($"{work.Changed:N0} changed");
                    if (work.Untracked > 0) parts.Add($"{work.Untracked:N0} untracked");
                }
                break;
        }
        if (submodule.Refused is { } refused) parts.Add($"RepoLark leaves it alone: {refused}");
        return string.Join(" · ", parts);
    }

    public static string Recorded(Submodule submodule) => Short(submodule.Recorded)
        + (submodule.Committed == submodule.Recorded ? "" : submodule.Committed == null ? " staged, not in the last commit"
            : $" staged, {Short(submodule.Committed)} in the last commit");

    public static string Here(Submodule submodule) => submodule.Place.Kind != SubmodulePlaceKind.Repository ? "Not there yet"
        : Short(submodule.Place.Commit) + (submodule.Place.Branch is { } branch ? $" on {branch}" : "");
}

internal sealed record SubmoduleRow(string Path, string State, string Commits, string Source, bool CanUpdate, bool CanOpen)
{
    // As Git lists it, where the path on screen leaves out control characters.
    public string Key { get; init; } = Path;
    public bool IsTrusted { get; init; }
    public string UpdateName => $"Update submodule {Path}";
    public string OpenName => $"Open submodule {Path}";
    public string OpenTip => IsTrusted ? "Open it in a tab" : "Open it in a tab. RepoLark asks first whether you trust it.";
    public string Automation => string.Join(", ", new[] { Path, State, Commits, Source }.Where(part => part.Length > 0));

    public static SubmoduleRow Create(Submodule submodule, bool canEdit) => new(
        new(submodule.Path.Select(c => char.IsControl(c) ? ' ' : c).ToArray()), SubmoduleText.State(submodule),
        submodule.Recorded == null && submodule.Place.Commit == null ? ""
            : submodule.IsAtRecorded && submodule.Committed == submodule.Recorded ? $"Recorded and checked out: {SubmoduleText.Here(submodule)}"
            : $"Recorded: {SubmoduleText.Recorded(submodule)}"
                + (submodule.Place.Kind == SubmodulePlaceKind.Repository ? $" · Checked out: {SubmoduleText.Here(submodule)}" : ""),
        submodule.Source is { } source ? SubmoduleText.Address(source) : "",
        canEdit && submodule is { Refused: null, IsConflicted: false, Recorded: not null, IsAtRecorded: false },
        submodule.Place.Kind == SubmodulePlaceKind.Repository && submodule.Refused == null)
    {
        Key = submodule.Path, IsTrusted = submodule.IsTrusted
    };
}

// The submodules of the repository, in the Branches view. What is inside one shows only once it is opened.
public partial class SubmodulesView : UserControl
{
    public SubmodulesView() => InitializeComponent();

    // One path, or null for all that can be updated.
    internal event Action<string?, Control>? UpdateRequested;
    internal event Action<string>? OpenRequested;

    internal void Show(IReadOnlyList<Submodule>? submodules, bool canEdit, string? problem)
    {
        var rows = submodules?.Select(submodule => SubmoduleRow.Create(submodule, canEdit)).ToArray() ?? [];
        // The same rows keep the focus where it is.
        if (Rows.ItemsSource is not IReadOnlyList<SubmoduleRow> shown || !shown.SequenceEqual(rows)) Rows.ItemsSource = rows;
        Problem.Text = problem;
        Update.IsVisible = rows.Any(row => row.CanUpdate);
        Section.IsVisible = rows.Length > 0 || problem != null;
    }

    private void UpdateAllClicked(object? sender, RoutedEventArgs e) => UpdateRequested?.Invoke(null, Update);

    private void UpdateClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SubmoduleRow row } button) UpdateRequested?.Invoke(row.Key, button);
    }

    private void OpenClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SubmoduleRow row }) OpenRequested?.Invoke(row.Key);
    }
}
