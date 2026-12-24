using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace RepoLark.Desktop;

// Shows a part of a line that is too long for its side of a split diff. The offset is inherited from the list, so that
// both sides of every row move together.
internal sealed class SideScroll : Decorator
{
    public static readonly AttachedProperty<double> OffsetProperty =
        AvaloniaProperty.RegisterAttached<SideScroll, Control, double>("Offset", inherits: true);
    public static readonly StyledProperty<bool> WrapProperty = AvaloniaProperty.Register<SideScroll, bool>(nameof(Wrap));

    static SideScroll()
    {
        ClipToBoundsProperty.OverrideDefaultValue<SideScroll>(true);
        AffectsMeasure<SideScroll>(WrapProperty);
        AffectsArrange<SideScroll>(OffsetProperty);
    }

    public bool Wrap
    {
        get => GetValue(WrapProperty);
        set => SetValue(WrapProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child == null) return default;
        Child.Measure(Wrap ? availableSize : availableSize.WithWidth(double.PositiveInfinity));
        return Child.DesiredSize.WithWidth(Math.Min(Child.DesiredSize.Width, availableSize.Width));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child == null) return finalSize;
        var width = Wrap ? finalSize.Width : Math.Max(finalSize.Width, Child.DesiredSize.Width);
        Child.Arrange(new Rect(Wrap ? 0 : -GetValue(OffsetProperty), 0, width, finalSize.Height));
        if (!Wrap) this.FindAncestorOfType<DiffView>()?.FitSides(width, finalSize.Width);
        return finalSize;
    }
}
