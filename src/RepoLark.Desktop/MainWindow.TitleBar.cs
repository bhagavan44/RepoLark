using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The title bar, the application menu and quick jump.
public partial class MainWindow
{
    private NativeMenuItem? _addNative;
    private NativeMenuItem? _closeTabNative;
    private NativeMenuItem[] _themeNative = [];

    private void WireTitleBar()
    {
        TitleBar.AddRepository.Click += Pick;
        TitleBar.RefreshItem.Click += (_, _) => Refresh();
        TitleBar.CloseTabItem.Click += (_, _) => CloseActiveTab();
        TitleBar.CloseTabItem.InputGesture = new(Key.W, CommandModifiers);
        TitleBar.SystemTheme.Click += (_, _) => ApplyTheme(ThemePreference.System);
        TitleBar.LightTheme.Click += (_, _) => ApplyTheme(ThemePreference.Light);
        TitleBar.DarkTheme.Click += (_, _) => ApplyTheme(ThemePreference.Dark);
        TitleBar.SettingsButton.Click += (_, _) => _shell.OpenSettings();
        TitleBar.SettingsItem.Click += (_, _) => _shell.OpenSettings();
        TitleBar.SettingsItem.InputGesture = new(Key.OemComma, CommandModifiers);
        TitleBar.Quit.Click += (_, _) => Close();
        TitleBar.ThemeToggle.Click += (_, _) =>
            ApplyTheme(ActualThemeVariant == ThemeVariant.Dark ? ThemePreference.Light : ThemePreference.Dark);
        TitleBar.JumpFlyout.Opening += (_, _) => StartJump();
        TitleBar.JumpFlyout.Opened += (_, _) => TitleBar.JumpView.FocusSearch();
        TitleBar.JumpView.Chosen += Jump;
        ApplyChrome(OperatingSystem.IsMacOS() ? ChromeStyle.MacOS
            : OperatingSystem.IsWindows() ? ChromeStyle.Windows : ChromeStyle.Linux);
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty) TitleBar.Show(WindowState);
        };
    }

    internal void ApplyChrome(ChromeStyle style)
    {
        // macOS keeps its traffic lights. Elsewhere only the border stays, for resizing and snapping.
        WindowDecorations = style == ChromeStyle.MacOS ? WindowDecorations.Full : WindowDecorations.BorderOnly;
        TitleBar.Apply(style);
        if (style == ChromeStyle.MacOS) NativeMenu.SetMenu(this, CreateNativeMenu());
        UpdateMenu();
    }

    private NativeMenu CreateNativeMenu()
    {
        static NativeMenuItem Item(string header, Action action, KeyGesture? gesture = null)
        {
            var item = new NativeMenuItem(header) { Gesture = gesture };
            item.Click += (_, _) => action();
            return item;
        }
        _addNative = Item("Add repository…", () => Pick(this, new()));
        _closeTabNative = Item("Close tab", CloseActiveTab, new(Key.W, CommandModifiers));
        _themeNative = Enum.GetValues<ThemePreference>().Select(theme =>
        {
            var item = Item(theme.ToString(), () => ApplyTheme(theme));
            item.ToggleType = MenuItemToggleType.Radio;
            return item;
        }).ToArray();
        var themes = new NativeMenu();
        foreach (var item in _themeNative) themes.Add(item);
        // The application menu already offers Quit.
        return new()
        {
            new NativeMenuItem("File")
            {
                Menu = new() { _addNative, Item("Refresh", Refresh, new(Key.F5)), _closeTabNative }
            },
            new NativeMenuItem("View")
            {
                Menu = new()
                {
                    Item("Search", TitleBar.OpenJump, new(Key.K, CommandModifiers)),
                    new NativeMenuItem("Theme") { Menu = themes },
                    Item("Settings", _shell.OpenSettings, new(Key.OemComma, CommandModifiers))
                }
            }
        };
    }

    private void UpdateMenu()
    {
        var canAdd = _reader != null;
        var canClose = _shell.ActiveTab is not HomeTab;
        TitleBar.AddRepository.IsEnabled = canAdd;
        TitleBar.CloseTabItem.IsEnabled = canClose;
        if (_addNative != null) _addNative.IsEnabled = canAdd;
        if (_closeTabNative != null) _closeTabNative.IsEnabled = canClose;
        MenuItem[] themes = [TitleBar.SystemTheme, TitleBar.LightTheme, TitleBar.DarkTheme];
        for (var i = 0; i < themes.Length; i++) themes[i].IsChecked = i == (int)_state.Theme;
        for (var i = 0; i < _themeNative.Length; i++) _themeNative[i].IsChecked = i == (int)_state.Theme;
    }

    // Takes what is in memory when the search opens.
    private void StartJump()
    {
        var workspace = ActiveView?.Workspace;
        TitleBar.JumpView.DataContext = new QuickJumpViewModel(_state.Repositories, workspace?.Item?.Name ?? workspace?.Repository?.Name,
            workspace?.Refs, workspace?.LoadedCommits);
    }

    private void Jump(JumpResult result)
    {
        TitleBar.JumpFlyout.Hide();
        if (result.Repository is { } repository) _shell.Open(repository.Path);
        else if (result.Branch is { } branch) ActiveView?.Workspace.ShowBranch(branch);
        else if (result.Row is { } row) ActiveView?.Workspace.ShowCommit(row);
    }
}
