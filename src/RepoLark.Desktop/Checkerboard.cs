using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace RepoLark.Desktop;

// Squares behind an image, so that its transparent parts can be told from white or black ones in either theme.
public sealed class Checkerboard : Decorator
{
    private const double Square = 8;

    public static readonly StyledProperty<IBrush?> FirstProperty = AvaloniaProperty.Register<Checkerboard, IBrush?>(nameof(First));
    public static readonly StyledProperty<IBrush?> SecondProperty = AvaloniaProperty.Register<Checkerboard, IBrush?>(nameof(Second));

    static Checkerboard() => AffectsRender<Checkerboard>(FirstProperty, SecondProperty);

    public IBrush? First
    {
        get => GetValue(FirstProperty);
        set => SetValue(FirstProperty, value);
    }

    public IBrush? Second
    {
        get => GetValue(SecondProperty);
        set => SetValue(SecondProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        if (First is { } first) context.FillRectangle(first, area);
        if (Second is not { } second) return;
        // One shape, as an image at its actual size has tens of thousands of squares.
        var squares = new StreamGeometry();
        using (var path = squares.Open())
            for (var y = 0; y * Square < area.Height; y++)
                for (var x = y % 2; x * Square < area.Width; x += 2)
                {
                    var square = new Rect(x * Square, y * Square, Square, Square).Intersect(area);
                    path.BeginFigure(square.TopLeft, isFilled: true);
                    path.LineTo(square.TopRight);
                    path.LineTo(square.BottomRight);
                    path.LineTo(square.BottomLeft);
                    path.EndFigure(isClosed: true);
                }
        context.DrawGeometry(second, null, squares);
    }
}

// Two versions beside each other, or one above the other where a side would get too narrow.
public sealed class SidesPanel : Panel
{
    internal const double StackBelow = 520;
    private const double Gap = 16;

    internal bool IsStacked { get; private set; }

    protected override Size MeasureOverride(Size available)
    {
        IsStacked = available.Width < StackBelow;
        var width = IsStacked ? available.Width : (available.Width - Gap) / 2;
        foreach (var child in Children) child.Measure(new(Math.Max(0, width), double.PositiveInfinity));
        var heights = Children.Select(child => child.DesiredSize.Height).DefaultIfEmpty();
        return new(double.IsInfinity(available.Width) ? 0 : available.Width, IsStacked ? heights.Sum() + Gap * Math.Max(0, Children.Count - 1) : heights.Max());
    }

    protected override Size ArrangeOverride(Size final)
    {
        var width = IsStacked ? final.Width : (final.Width - Gap) / 2;
        double x = 0, y = 0;
        foreach (var child in Children)
        {
            child.Arrange(new(x, y, Math.Max(0, width), IsStacked ? child.DesiredSize.Height : final.Height));
            if (IsStacked) y += child.DesiredSize.Height + Gap;
            else x += width + Gap;
        }
        return final;
    }
}
