using Avalonia.Controls;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The versions of the file in place of the lines, for an image, a Git LFS pointer or another binary file.
public partial class DiffView
{
    internal bool ShowsContent => Contents.IsVisible;

    // Reads the versions and puts them where the lines are. Quietly means that the lines say something too, so they
    // stay until there is more to show. The lines can always be had back.
    internal async Task ShowContentAsync(ContentNames names, bool quietly, Func<CancellationToken, Task<FileContents>> read,
        CancellationToken lifetime)
    {
        var reading = Contents.LoadAsync(names, read, lifetime);
        ContentToggle.IsVisible = !quietly;
        PutContent(!quietly);
        switch (await reading)
        {
            case true when quietly:
                ContentToggle.IsVisible = true;
                PutContent(true);
                break;
            case false:
                ClearContent();
                break;
        }
    }

    // A line above the diff about what its text cannot say.
    internal string? Remark
    {
        set
        {
            RemarkText.Text = value;
            RemarkText.IsVisible = value != null;
        }
    }

    private void ToggleContent(object? sender, RoutedEventArgs e) => PutContent(!ShowsContent);

    private void PutContent(bool shown)
    {
        var focused = DiffLines.IsKeyboardFocusWithin;
        Contents.IsVisible = shown;
        DiffLines.IsVisible = !shown;
        Notice.IsVisible = !shown && HasContent && _rows.Count == 0;
        // These are about lines.
        foreach (var box in Tools.Children.OfType<CheckBox>()) box.IsVisible = !shown;
        FitSideways();
        ContentToggle.Content = shown ? "Show text diff" : "Show preview";
        UpdateHunks();
        if (focused && shown) Contents.Scroller.Focus();
    }

    private void ClearContent()
    {
        Contents.Clear();
        ContentToggle.IsVisible = false;
        Remark = null;
        if (ShowsContent) PutContent(false);
    }
}
