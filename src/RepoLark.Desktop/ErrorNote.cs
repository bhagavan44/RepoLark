using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace RepoLark.Desktop;

// An error shown in the area that failed. Hidden while there is none.
public sealed class ErrorNote : Border
{
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap };

    public ErrorNote()
    {
        Child = _text;
        IsVisible = false;
        AutomationProperties.SetLiveSetting(_text, AutomationLiveSetting.Polite);
    }

    public string? Text
    {
        get => _text.Text;
        set
        {
            _text.Text = value;
            IsVisible = value != null;
        }
    }
}
