using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace RepoLark.Desktop;

// An error shown in the area that failed. Hidden while there is none.
public sealed class ErrorNote : Border
{
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _detail = new();
    private readonly ScrollViewer _scroller;

    public ErrorNote()
    {
        _scroller = new() { Content = _detail, IsVisible = false };
        Child = new StackPanel { Spacing = 6, Children = { _text, _scroller } };
        IsVisible = false;
        AutomationProperties.SetLiveSetting(_text, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_detail, "Message from Git");
    }

    // A new message, or none, drops the detail that belonged to the last one.
    public string? Text
    {
        get => _text.Text;
        set
        {
            _text.Text = value;
            IsVisible = value != null;
            Detail = null;
        }
    }

    // How much of the detail shows before it scrolls, where that is less than the style allows.
    internal double DetailHeight
    {
        get => _scroller.MaxHeight;
        set => _scroller.MaxHeight = value;
    }

    // What Git said. Set it after Text.
    public string? Detail
    {
        get => _detail.Text;
        set
        {
            _detail.Text = value;
            _detail.ClearSelection();
            _scroller.Offset = default;
            _scroller.IsVisible = !string.IsNullOrEmpty(value);
        }
    }
}
