using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Desktop.Tests;

[assembly: AvaloniaTestApplication(typeof(WindowTests))]

namespace RepoLark.Desktop.Tests;

public class WindowTests
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            UseHeadlessDrawing = false
        });

    [AvaloniaFact]
    public async Task StartupFindsInstalledGitAndCanSwitchThemes()
    {
        var window = new MainWindow();
        window.Show();
        try
        {
            for (var i = 0; i < 200 && !window.Open.IsEnabled; i++)
                await Task.Delay(50, TestContext.Current.CancellationToken);

            Assert.True(window.Open.IsEnabled, window.Message.Text);
            Assert.StartsWith("Git ", window.VersionLabel.Text);
            window.ThemePicker.SelectedIndex = 2;
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            window.ThemePicker.SelectedIndex = 1;
            Assert.Equal(ThemeVariant.Light, window.ActualThemeVariant);
            window.ThemePicker.SelectedIndex = 0;
            Assert.Equal(ThemeVariant.Default, window.RequestedThemeVariant);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TrustStatusAndRefreshInEachTheme(int mode)
    {
        var reader = new Reader();
        var window = new MainWindow(reader);
        window.Show();
        try
        {
            window.ThemePicker.SelectedIndex = mode;
            var theme = mode == 1 ? ThemeVariant.Light : ThemeVariant.Dark;
            Assert.Equal(theme, window.ActualThemeVariant);
            Assert.Equal(mode == 1 ? "#fff6f8fa" : "#ff15191e",
                Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color.ToString().ToLowerInvariant());
            Capture(window, $"{theme.Key}-welcome");
            var repository = new Repository("Projects/Orchard");
            window.ConfirmFolder(repository.RootPath);
            Assert.True(window.Trust.IsVisible);
            Assert.Equal(0, reader.Calls);
            Capture(window, $"{theme.Key}-trust");
            var approve = window.Trust.GetVisualDescendants().OfType<Button>().First();
            approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.Workspace.IsVisible);
            Assert.Equal(1, reader.Calls);
            Assert.Equal("1 staged    2 unstaged    1 untracked    0 conflicts", window.Summary.Text);
            Capture(window, $"{theme.Key}-workspace");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Capture(window, $"{theme.Key}-small");
            var refresh = window.LoadAsync(repository);
            Assert.True(window.Cancel.IsVisible);
            window.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await refresh;
            Assert.StartsWith("Canceled", window.Message.Text);
            Assert.True(window.Refresh.IsEnabled);
            await window.LoadAsync(repository);
            Assert.StartsWith("Cannot read", window.Message.Text);
            Assert.Equal(3, window.Changes.ItemCount);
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
            bitmap.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private sealed class Reader : IRepositoryReader
    {
        public int Calls { get; private set; }

        public async Task<RepositoryStatus> ReadAsync(Repository trustedRoot, CancellationToken token)
        {
            if (++Calls == 2) await Task.Delay(Timeout.Infinite, token);
            if (Calls > 2) throw new IOException();
            return new("feature/sidebar", "origin/feature/sidebar  +2 -0",
                [new("src/Sidebar.cs", "MM"), new("README.md", ".M"), new("icons/leaf.svg", "??")]);
        }
    }
}
