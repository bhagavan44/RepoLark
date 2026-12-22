using Avalonia.Controls;

namespace RepoLark.Desktop;

// Which system's window controls the title bar draws.
internal enum ChromeStyle { Windows, MacOS, Linux }

public partial class TitleBarView : UserControl
{
    private ChromeStyle _style;

    public TitleBarView()
    {
        InitializeComponent();
        Minimize.Click += (_, _) => Window!.WindowState = WindowState.Minimized;
        Maximize.Click += (_, _) => Window!.WindowState =
            Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        CloseWindow.Click += (_, _) => Window!.Close();
    }

    private Window? Window => TopLevel.GetTopLevel(this) as Window;

    internal QuickJumpView JumpView => Results;
    internal Flyout JumpFlyout => (Flyout)Jump.Flyout!;

    internal void OpenJump() => JumpFlyout.ShowAt(Jump);

    internal void Apply(ChromeStyle style)
    {
        _style = style;
        var mac = style == ChromeStyle.MacOS;
        // macOS draws its own window buttons and keeps the menu in the system menu bar.
        Menu.IsVisible = Captions.IsVisible = !mac;
        SettingsButton.Margin = mac ? new(0, 0, 6, 0) : default; // 18px with the column gap.
        Captions.Classes.Set("windows", style == ChromeStyle.Windows);
        Captions.Classes.Set("linux", style == ChromeStyle.Linux);
        Shortcut.Text = mac ? "⌘K" : "Ctrl K";
        Show(Window?.WindowState ?? WindowState.Normal);
    }

    internal void Show(WindowState state)
    {
        var maximized = state == WindowState.Maximized;
        Captions.Classes.Set("maximized", maximized);
        Avalonia.Automation.AutomationProperties.SetName(Maximize, maximized ? "Restore" : "Maximize");
        // The traffic lights hide in full screen, so the name moves to the edge.
        var lights = _style == ChromeStyle.MacOS && state != WindowState.FullScreen;
        TrafficLights.IsVisible = lights;
        Brand.Margin = !lights && _style == ChromeStyle.MacOS ? new(14, 0, 0, 0) : default;
    }
}
