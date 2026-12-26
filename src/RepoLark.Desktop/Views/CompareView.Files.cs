using Avalonia.Controls;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Only a list of files, without anything to compare.
public partial class CompareView
{
    internal void ShowFiles(string title, IReadOnlyList<FileChange> files)
    {
        _shown = null;
        BaseButton.IsVisible = OursSide.IsVisible = TheirsSide.IsVisible = false;
        FilesSide.IsVisible = true;
        Sides.ColumnDefinitions.Clear();
        foreach (var side in Sides.Children) Grid.SetColumn(side, 0);
        FilesTitle.Text = title;
        Files.ItemsSource = files.Select(file => new ComparedFile(file.Path, file.Action, false)).ToArray();
    }
}
