using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using RepoLark.Core;
using RepoLark.Desktop;

namespace RepoLark.Desktop.Tests;

public sealed class TrustTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-trust-");

    public void Dispose() => _root.Delete(recursive: true);

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task SaysWhatIsInTheFolderAndShowsTheHooksOnRequest(ThemePreference theme)
    {
        var folder = Path.Combine(_root.FullName, "web-portal");
        var hooks = Directory.CreateDirectory(Path.Combine(folder, ".git", "hooks")).FullName;
        File.WriteAllText(Path.Combine(folder, ".git", "config"), "[remote \"origin\"]\n\turl = https://me:secret@example.invalid/acme/web.git\n");
        var hook = Path.Combine(hooks, "pre-commit");
        File.WriteAllText(hook, "#!/bin/sh\necho checking\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var window = new MainWindow(new WindowTests.Reader(), new Store());
        window.Show();
        window.ThemeChoice = theme;
        window.OpenFolder(folder);
        var view = window.ActiveView!.Trust;

        await view.LoadAsync();

        Assert.Equal("Do you trust web-portal?", view.Question.Text);
        Assert.Equal("example.invalid/acme/web", view.Remote.Text);
        Assert.Equal("pre-commit", view.HookNames.Text);
        Assert.True(view.TrustButton.IsEnabled);
        Assert.True(view.HooksButton.IsVisible);
        Assert.False(view.HookPanel.IsVisible);
        WindowTests.Capture(window, $"{theme}-trust-repository");
        view.HooksButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(view.HookPanel.IsVisible);
        Assert.Equal("Hide hooks", view.HooksButton.Content);
        WindowTests.Capture(window, $"{theme}-trust-hooks");

        // Shown again, the prompt describes the folder as it is now.
        File.Delete(hook);
        await view.LoadAsync();
        Assert.Equal("None", view.HookNames.Text);
        Assert.False(view.HooksButton.IsVisible);
        Assert.False(view.HookPanel.IsVisible);
        window.Close();
    }
}
