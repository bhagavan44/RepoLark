using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal sealed record ComparedCommit(Commit Commit)
{
    public string Id => Commit.Id[..Math.Min(7, Commit.Id.Length)];
    public string Tip => $"{Commit.Subject}, {Commit.Author}, "
        + $"{RelativeTime.Format(Commit.When, DateTimeOffset.Now) ?? Commit.Date}, {Id}";
}

internal sealed record ComparedFile(string Path, string Action, bool Overlaps)
{
    // A merge will stop on it.
    public bool Conflicts { get; init; }
    public string? Mark => Conflicts ? "Conflict" : Overlaps ? "You changed it" : null;
    public string Automation => Conflicts ? $"{Path}, conflict" : $"{Path}, {Action}{(Overlaps ? ", you changed it" : "")}";
}

// Two branches side by side: the commits only one of them has, and where they parted. With commits on their side
// alone, it lists the files those change instead of an empty side.
public partial class CompareView : UserControl
{
    private BranchComparison? _shown;

    public CompareView()
    {
        InitializeComponent();
        foreach (var list in new[] { Ours, Theirs })
        {
            // Moving through a list with the arrow keys opens nothing.
            list.Tapped += (_, e) =>
            {
                if ((e.Source as Control)?.DataContext is ComparedCommit) OpenSelected(list);
            };
            // The list takes Enter for itself, so this comes first.
            list.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                OpenSelected(list);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }
    }

    // The user wants to see one of the commits.
    internal event Action<Commit>? CommitOpened;

    internal double ListHeight { set => Ours.MaxHeight = Theirs.MaxHeight = Files.MaxHeight = value; }

    internal void Show(BranchComparison comparison, string ours, string theirs)
    {
        _shown = comparison;
        Fill(OursTitle, Ours, ours, comparison.Ahead, comparison.OnlyOurs);
        Fill(TheirsTitle, Theirs, theirs, comparison.Behind, comparison.OnlyTheirs);
        BaseButton.IsVisible = comparison is { Ahead: > 0, Behind: > 0, Base: not null };
        BaseText.Text = comparison.Base is { } parted ? $"Last commit in common: {new ComparedCommit(parted).Id} {parted.Subject}" : null;
        ToolTip.SetTip(BaseButton, comparison.Base?.Id);
        AutomationProperties.SetName(BaseButton, BaseText.Text);

        OursSide.IsVisible = comparison.Ahead > 0;
        TheirsSide.IsVisible = comparison.Behind > 0;
        FilesSide.IsVisible = comparison is { Ahead: 0, Behind: > 0, Files: not null };
        // Only the sides that show take room.
        Sides.ColumnDefinitions.Clear();
        // A hidden side left in a column that is gone would break the layout when another comparison takes the place of this.
        foreach (var side in Sides.Children) Grid.SetColumn(side, 0);
        foreach (var side in Sides.Children.Where(side => side.IsVisible))
        {
            Grid.SetColumn(side, Sides.ColumnDefinitions.Count);
            Sides.ColumnDefinitions.Add(new(GridLength.Star));
        }
        ShowOverlap([]);
    }

    // What a merge brings in: the commits of the other side, and the files that change here.
    internal void ShowMerge(MergePreview preview, string theirs)
    {
        Show(preview.Comparison with { Ahead = 0, OnlyOurs = [], Files = preview.Files }, "", theirs);
        if (preview.Files is not { } files) return;
        FilesTitle.Text = (preview.FileCount == 1 ? "1 file changes" : $"{preview.FileCount:N0} files change")
            + (preview.FileCount > files.Count ? $", first {files.Count:N0} listed" : "");
        Files.ItemsSource = files.Select(file => new ComparedFile(file.Path, file.Action, false) { Conflicts = file.Conflict }).ToArray();
    }

    // Marks the files that the user changed too, and puts them first.
    internal void ShowOverlap(IReadOnlyList<FileChange> local)
    {
        if (_shown?.Files is not { } files) return;
        FilesTitle.Text = files.Count == 1 ? "1 changed file" : $"{files.Count:N0} changed files";
        var changed = local.SelectMany(file => file.OriginalPath == null ? new[] { file } : [file, new(file.OriginalPath, "D.")]);
        var both = BranchComparison.Overlap(changed.ToArray(), files).ToHashSet();
        Files.ItemsSource = files.Select(file => new ComparedFile(file.Path, file.Action, both.Contains(file)))
            .OrderByDescending(file => file.Overlaps).ToArray();
    }

    private static void Fill(TextBlock title, ListBox list, string name, int count, IReadOnlyList<Commit> commits)
    {
        title.Text = $"Only on {name}: {(count == 1 ? "1 commit" : $"{count:N0} commits")}"
            + (count > commits.Count ? $", newest {commits.Count:N0} listed" : "");
        AutomationProperties.SetName(list, title.Text);
        list.ItemsSource = commits.Select(commit => new ComparedCommit(commit)).ToArray();
    }

    private void OpenSelected(ListBox list)
    {
        if (list.SelectedItem is not ComparedCommit row) return;
        (list == Ours ? Theirs : Ours).SelectedIndex = -1;
        CommitOpened?.Invoke(row.Commit);
    }

    private void BaseClicked(object? sender, RoutedEventArgs e)
    {
        if (_shown?.Base is { } parted) CommitOpened?.Invoke(parted);
    }
}
