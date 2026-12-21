using Avalonia;

namespace RepoLark.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect()
#pragma warning disable AVALONIA_X11_CSD // Experimental in Avalonia 12.2, and the only way to keep resize edges on X11.
            .With(new X11PlatformOptions { EnableDrawnDecorations = true })
#pragma warning restore AVALONIA_X11_CSD
            .StartWithClassicDesktopLifetime(args);
}
