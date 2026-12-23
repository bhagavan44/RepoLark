using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Xunit;
using Path = Avalonia.Controls.Shapes.Path;

namespace RepoLark.Desktop.Tests;

public class ThemeTests
{
    private static readonly string[] Tokens =
    [
        "Bg", "Chrome", "Panel", "Panel2", "Input", "Border", "Text", "Muted", "Faint", "Accent", "AccentFg", "OnAccent",
        "Selection", "Added", "Modified", "Deleted", "AddedBg", "DeletedBg", "HunkBg", "ButtonBg", "ButtonBorder",
        "FocusRing", "Hover", "ButtonHover", "AccentHover", "CloseHover", "WarnBg", "MessageBg", "MessageText",
        "SegmentSelected", "FieldBorder"
    ];

    [AvaloniaFact]
    public void EveryTokenIsDefinedInBothThemes()
    {
        var window = new Window();
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            foreach (var key in Tokens)
                Assert.True(window.TryFindResource(key, theme, out var value) && value is ISolidColorBrush, $"{key} in {theme.Key}");
    }

    [AvaloniaTheory]
    [InlineData("Text", "Bg")]
    [InlineData("Text", "Panel")]
    [InlineData("Muted", "Chrome")]
    [InlineData("Muted", "Panel2")]
    [InlineData("Faint", "Chrome")]
    [InlineData("Faint", "Panel2")]
    [InlineData("OnAccent", "Accent")]
    [InlineData("AccentFg", "Selection")]
    [InlineData("Text", "SegmentSelected")]
    [InlineData("Text", "WarnBg")]
    [InlineData("Modified", "WarnBg")]
    [InlineData("MessageText", "MessageBg")]
    public void TextColorsAreReadableInBothThemes(string text, string surface) => CheckContrast(text, surface, 4.5);

    [AvaloniaTheory]
    [InlineData("Input")]
    [InlineData("Bg")]
    [InlineData("Chrome")]
    [InlineData("Panel")]
    [InlineData("Panel2")]
    public void FieldOutlinesContrastWithBothSidesInBothThemes(string surface)
    {
        CheckContrast("FieldBorder", surface, 3);
        CheckContrast("Faint", surface, 3);
    }

    private static void CheckContrast(string text, string surface, double minimum)
    {
        var window = new Window();
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            double Luminance(string key)
            {
                Assert.True(window.TryFindResource(key, theme, out var value));
                var color = ((ISolidColorBrush)value!).Color;
                static double Linear(byte channel)
                {
                    var share = channel / 255.0;
                    return share <= 0.04045 ? share / 12.92 : Math.Pow((share + 0.055) / 1.055, 2.4);
                }
                return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
            }
            var first = Luminance(text);
            var second = Luminance(surface);
            var ratio = (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
            Assert.True(ratio >= minimum, $"{text} on {surface} in {theme.Key}: {ratio:0.00}");
        }
    }

    [AvaloniaFact]
    public void TextFieldStatesFollowRuntimeThemeChanges()
    {
        var search = new TextBox { PlaceholderText = "Search repositories" };
        var summary = new TextBox { PlaceholderText = "What changed?" };
        var description = new TextBox { PlaceholderText = "Why? (optional)", AcceptsReturn = true, Height = 72 };
        var disabled = new TextBox { PlaceholderText = "Filter files", IsEnabled = false };
        var commit = new Button { Content = "Commit" };
        var window = new Window
        {
            Width = 360, Height = 290,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 10,
                Children = { search, summary, description, disabled, commit }
            }
        };
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("Panel"));
        window.Show();
        try
        {
            void Check(TextBox field, string key, int thickness = 1)
            {
                var border = field.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_BorderElement");
                Assert.Equal(window.FindResource(window.ActualThemeVariant, key), border.BorderBrush);
                Assert.Equal(new Thickness(thickness), border.BorderThickness);
            }

            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                window.UpdateLayout();
                Assert.True(commit.Focus(NavigationMethod.Tab));
                window.MouseMove(new Point(2, 2));
                Check(search, "FieldBorder");
                Check(summary, "FieldBorder");
                Check(description, "FieldBorder");
                Check(disabled, "Border");
                Capture(window, $"{theme.Key}-fields");
                window.MouseMove(search.TranslatePoint(new Point(12, 12), window)!.Value);
                Check(search, "Faint");
                Assert.True(search.Focus(NavigationMethod.Tab));
                Check(search, "FocusRing", 2);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void NewControlsUseTokensInEveryState(int mode)
    {
        var off = new ToggleButton { Classes = { "switch" } };
        var on = new ToggleButton { Classes = { "switch" }, IsChecked = true };
        var locked = new ToggleButton { Classes = { "switch" }, IsChecked = true, IsEnabled = false };
        var segments = new ListBox { Classes = { "segmented" }, ItemsSource = new[] { "System", "Light", "Dark" } };
        var none = new CheckBox { Content = "None" };
        var some = new CheckBox { Content = "Some", IsThreeState = true, IsChecked = null };
        var all = new CheckBox { Content = "All", IsChecked = true };
        var undo = new Button { Content = "Undo", Classes = { "onMessage" } };
        var dismiss = new Button { Content = new LineIcon { Data = Icons.Close }, Classes = { "onMessage", "close" } };
        var message = new Border
        {
            Classes = { "message" },
            Child = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 16,
                Children = { new TextBlock { Text = "Committed 3 files", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, undo, dismiss }
            }
        };
        var move = new Button { Content = "Move to a new branch", Classes = { "small" } };
        var warning = new Border
        {
            Classes = { "warning" },
            Child = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "main is protected, so the remote will refuse a direct push." }, move } }
        };
        var icons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        icons.Children.AddRange(new[] { Icons.Sliders, Icons.SidePanel, Icons.Lock, Icons.ArrowRight, Icons.Check, Icons.Warning }
            .Select(data => new LineIcon { Data = data }));
        var switches = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, Children = { off, on, locked }
        };
        var window = new Window
        {
            Width = 360, Height = 420, RequestedThemeVariant = mode == 1 ? ThemeVariant.Light : ThemeVariant.Dark,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 12,
                Children = { switches, segments, none, some, all, message, warning, icons }
            }
        };
        window.Show();
        try
        {
            window.UpdateLayout();
            IBrush Token(string key) => Assert.IsAssignableFrom<IBrush>(window.FindResource(window.ActualThemeVariant, key));
            static T Part<T>(Visual control, string name) where T : Control =>
                control.GetVisualDescendants().OfType<T>().Single(part => part.Name == name);
            static ContentPresenter Face(Visual control) => control.GetVisualDescendants().OfType<ContentPresenter>().First();
            void Hover(Control control) => window.MouseMove(control.TranslatePoint(control.Bounds.WithX(0).WithY(0).Center, window)!.Value);

            Assert.Equal(new Size(42, 24), off.Bounds.Size);
            Assert.Equal(Token("Panel2"), Part<Border>(off, "PART_Track").Background);
            Assert.Equal(Token("Faint"), Part<Ellipse>(off, "PART_Knob").Fill);
            Assert.Equal(4, Part<Ellipse>(off, "PART_Knob").Bounds.X);
            Assert.Equal(Token("Accent"), Part<Border>(on, "PART_Track").Background);
            Assert.Equal(Token("OnAccent"), Part<Ellipse>(on, "PART_Knob").Fill);
            Assert.Equal(22, Part<Ellipse>(on, "PART_Knob").Bounds.X);
            Assert.Equal(0.5, locked.Opacity);

            Assert.Equal(0, segments.SelectedIndex);
            var chosen = segments.ContainerFromIndex(0)!;
            var other = segments.ContainerFromIndex(1)!;
            Assert.Equal(28, chosen.Bounds.Height);
            Assert.Equal(Token("SegmentSelected"), Face(chosen).Background);
            Assert.Equal(Token("Text"), Face(chosen).Foreground);
            Assert.Equal(Token("Muted"), Face(other).Foreground);

            Assert.Equal(new Size(18, 18), Part<Border>(none, "PART_Box").Bounds.Size);
            Assert.Equal(Token("Faint"), Part<Border>(none, "PART_Box").BorderBrush);
            Assert.False(Part<Path>(none, "PART_Tick").IsVisible);
            Assert.False(Part<Path>(none, "PART_Dash").IsVisible);
            Assert.Equal(Token("Accent"), Part<Border>(some, "PART_Box").Background);
            Assert.False(Part<Path>(some, "PART_Tick").IsVisible);
            Assert.True(Part<Path>(some, "PART_Dash").IsVisible);
            Assert.True(Part<Path>(all, "PART_Tick").IsVisible);
            Assert.False(Part<Path>(all, "PART_Dash").IsVisible);

            Assert.Equal(Token("MessageBg"), message.Background);
            Assert.Equal(Token("MessageText"), Face(undo).Foreground);
            Assert.Equal(28, undo.Bounds.Height);
            Assert.Equal(new Size(28, 28), dismiss.Bounds.Size);
            Assert.Equal(Token("WarnBg"), warning.Background);
            Assert.Equal(Token("Modified"), warning.BorderBrush);
            Assert.Equal(30, move.Bounds.Height);

            Capture(window, $"{window.ActualThemeVariant.Key}-new-controls");

            Hover(undo);
            Assert.Equal(Token("MessageText"), Face(undo).Background);
            Assert.Equal(Token("MessageBg"), Face(undo).Foreground);
            Hover(off);
            Assert.Equal(Token("Muted"), Part<Border>(off, "PART_Track").BorderBrush);
            Hover(on);
            Assert.Equal(Token("AccentHover"), Part<Border>(on, "PART_Track").Background);
            Hover(other);
            Assert.Equal(Token("Text"), Face(other).Foreground);

            // Space works the switch and the check box from the keyboard.
            Assert.True(off.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.True(off.IsChecked);
            Assert.True(none.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.True(none.IsChecked);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Capture(Window window, string name)
    {
        using var bitmap = window.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        if (Environment.GetEnvironmentVariable("REPOLARK_SCREENSHOTS") is { } folder)
            bitmap.Save(System.IO.Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}
