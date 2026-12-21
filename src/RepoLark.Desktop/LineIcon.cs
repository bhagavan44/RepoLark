using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace RepoLark.Desktop;

// Draws an outline from the 24 x 24 icon grid at any size, in the color of the surrounding text.
public sealed class LineIcon : Control
{
    private const double Grid = 24;

    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<LineIcon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<LineIcon>();

    public static readonly StyledProperty<bool> IsFilledProperty =
        AvaloniaProperty.Register<LineIcon, bool>(nameof(IsFilled));

    static LineIcon() => AffectsRender<LineIcon>(DataProperty, ForegroundProperty, IsFilledProperty);

    public bool IsFilled
    {
        get => GetValue(IsFilledProperty);
        set => SetValue(IsFilledProperty, value);
    }

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Data is not { } data || Foreground is not { } ink) return;
        var scale = Math.Min(Bounds.Width, Bounds.Height) / Grid;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            context.DrawGeometry(IsFilled ? ink : null, new Pen(ink, 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), data);
    }
}
