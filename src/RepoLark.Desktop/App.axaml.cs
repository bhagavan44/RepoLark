using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = new JsonSettingsStore(JsonSettingsStore.DefaultPath, JsonWorkspaceStore.DefaultPath);
            var discards = new DiscardStore(DiscardStore.DefaultPath);
            // Copies past their time go even when nothing new is discarded.
            var days = settings.Load().KeepDiscardedDays;
            _ = Task.Run(() => discards.Purge(days));
            desktop.MainWindow = new MainWindow(store: new JsonWorkspaceStore(JsonWorkspaceStore.DefaultPath),
                settings: settings, discards: discards, workflows: new JsonWorkflowStore(JsonWorkflowStore.DefaultPath));
        }

        base.OnFrameworkInitializationCompleted();
    }
}
