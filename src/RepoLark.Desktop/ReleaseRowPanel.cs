using Avalonia;
using Avalonia.Controls;

namespace RepoLark.Desktop;

// A row of the Release flow table: the repository, the counts at equal widths, then whatever is left for the last
// cell. Every row of a table shares these widths, whatever its cells hold.
public sealed class ReleaseRowPanel : Panel
{
    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<ReleaseRowPanel, int>(nameof(Columns));

    static ReleaseRowPanel() => AffectsMeasure<ReleaseRowPanel>(ColumnsProperty);

    // How many counts the row holds.
    public int Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    private double WidthOf(int index, double total)
    {
        var name = total * 0.2;
        var count = Columns == 0 ? 0 : total * Math.Min(0.155, 0.62 / Columns);
        return index == 0 ? name : index <= Columns ? count : Math.Max(0, total - name - count * Columns);
    }

    protected override Size MeasureOverride(Size available)
    {
        var total = double.IsInfinity(available.Width) ? MinWidth : available.Width;
        double height = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].Measure(new(WidthOf(i, total), available.Height));
            height = Math.Max(height, Children[i].DesiredSize.Height);
        }
        return new(total, height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double left = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            var width = WidthOf(i, size.Width);
            Children[i].Arrange(new(left, 0, width, size.Height));
            left += width;
        }
        return size;
    }
}
