using Avalonia;
using Avalonia.Controls;

namespace RepoLark.Desktop;

// A commit's message with its refs right after it: the text, the chips, and the one chip that takes their place when they
// would leave the text too little room.
public sealed class SubjectLine : Panel
{
    private const double Gap = 8, LeastChip = 32;

    protected override Size MeasureOverride(Size available)
    {
        var (text, chips, fewer) = (Children[0], Children[1], Children[2]);
        text.Measure(Size.Infinity);
        // Enough for a word or two, at any text size.
        var least = Math.Min(text.DesiredSize.Width, 6 * ((TextBlock)text).FontSize);
        var room = Math.Max(0, available.Width - Gap - least);
        chips.IsVisible = true;
        chips.Measure(Size.Infinity);
        var any = chips.DesiredSize.Width > 0;
        var fits = chips.DesiredSize.Width <= room;
        chips.IsVisible = any && fits;
        fewer.IsVisible = any && !fits;
        // Hidden ones are measured as well, so that they do not ask for another round.
        chips.Measure(Size.Infinity);
        fewer.Measure(new Size(Math.Max(LeastChip, room), double.PositiveInfinity));
        var beside = chips.DesiredSize.Width + fewer.DesiredSize.Width;
        if (beside > 0) beside += Gap;
        text.Measure(new Size(Math.Max(0, available.Width - beside), available.Height));
        return new(text.DesiredSize.Width + beside, Children.Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var x = 0.0;
        foreach (var child in Children.Where(child => child.IsVisible))
        {
            child.Arrange(new Rect(x, 0, child.DesiredSize.Width, size.Height));
            x += child.DesiredSize.Width + Gap;
        }
        return size;
    }
}
