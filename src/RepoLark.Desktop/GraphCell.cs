using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using RepoLark.Core;

namespace RepoLark.Desktop;

public sealed class GraphCell : Control
{
    internal const int Spacing = 16;
    public static readonly StyledProperty<double> LaneSpacingProperty =
        AvaloniaProperty.Register<GraphCell, double>(nameof(LaneSpacing), Spacing);

    public static readonly StyledProperty<IBrush?> InkProperty =
        AvaloniaProperty.Register<GraphCell, IBrush?>(nameof(Ink));

    public IBrush? Ink
    {
        get => GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    public double LaneSpacing
    {
        get => GetValue(LaneSpacingProperty);
        set => SetValue(LaneSpacingProperty, value);
    }

    static GraphCell() => AffectsRender<GraphCell>(DataContextProperty, InkProperty, LaneSpacingProperty);

    public override void Render(DrawingContext context)
    {
        if (DataContext is not GraphRow row || Ink is not { } ink) return;
        var pen = new Pen(ink, 2);
        var height = Bounds.Height;
        double X(int lane) => 12 + lane * LaneSpacing;
        var node = new Point(X(row.Lane), height / 2);
        foreach (var lane in row.Continuing)
            context.DrawLine(pen, new(X(lane), 0), new(X(lane), height));
        if (row.Incoming >= 0) context.DrawLine(pen, new(node.X, 0), node);
        foreach (var target in row.Targets)
            context.DrawLine(pen, node, new(X(target), height));
        context.DrawEllipse(ink, null, node, 5, 5);
    }
}
