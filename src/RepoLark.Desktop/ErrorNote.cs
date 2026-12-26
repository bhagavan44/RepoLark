using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace RepoLark.Desktop;

// An error shown in the area that failed. Hidden while there is none.
public sealed class ErrorNote : Border
{
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _lock = new() { Text = LockAdvice, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly SelectableTextBlock _detail = new();
    private readonly ScrollViewer _scroller;

    // For notes in rows, which can only be bound.
    public static readonly DirectProperty<ErrorNote, string?> TextProperty =
        AvaloniaProperty.RegisterDirect<ErrorNote, string?>(nameof(Text), note => note.Text, (note, value) => note.Text = value);
    public static readonly DirectProperty<ErrorNote, string?> DetailProperty =
        AvaloniaProperty.RegisterDirect<ErrorNote, string?>(nameof(Detail), note => note.Detail, (note, value) => note.Detail = value);

    // For a lock file in the repository, which Git names in its message.
    internal const string LockAdvice = "Another Git program may be using this repository. Wait for it to finish, then try again. "
        + "If none is running, one that stopped early left a lock file behind, which Git names below. RepoLark does not remove it: "
        + "delete it yourself once you are sure that no Git is running.";

    public ErrorNote()
    {
        _scroller = new() { Content = _detail, IsVisible = false };
        Child = new StackPanel { Spacing = 6, Children = { _text, _lock, _scroller } };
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

    // "Unable to create '…/index.lock': File exists.", and the same said of a branch or of the config.
    internal static bool NamesLock(string? detail) => detail != null && (detail.Contains(".lock': File exists", StringComparison.Ordinal)
        || detail.Contains("could not lock config file", StringComparison.Ordinal) && detail.Contains(": File exists", StringComparison.Ordinal));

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
            _lock.IsVisible = NamesLock(value);
            _detail.ClearSelection();
            _scroller.Offset = default;
            _scroller.IsVisible = !string.IsNullOrEmpty(value);
        }
    }
}
