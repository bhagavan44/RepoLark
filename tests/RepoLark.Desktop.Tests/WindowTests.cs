using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using RepoLark.Desktop.Tests;

[assembly: AvaloniaTestApplication(typeof(WindowTests))]

namespace RepoLark.Desktop.Tests;

public class WindowTests
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());

    [AvaloniaFact]
    public void MainWindowOpens()
    {
        var window = new MainWindow();
        window.Show();
        Assert.True(window.IsVisible);
        Assert.Equal("RepoLark", window.Title);
        window.Close();
    }
}
