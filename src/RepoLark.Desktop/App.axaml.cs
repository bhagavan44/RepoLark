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
            Avalonia.Threading.Dispatcher.UIThread.Post(() => OpenWindow(desktop));
        base.OnFrameworkInitializationCompleted();
    }

    private static async void OpenWindow(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var (store, problem) = await StartUp.OpenWorkspaceAsync(SqliteWorkspaceStore.DefaultPath);
        var discards = new DiscardStore(DiscardStore.DefaultPath);
        if (store != null)
        {
            var days = ((RepoLark.Core.ISettingsStore)store).Load().KeepDiscardedDays;
            _ = Task.Run(() => discards.Purge(days));
        }
        var window = new MainWindow(store: store, settings: store, discards: discards,
            workflows: new JsonWorkflowStore(JsonWorkflowStore.DefaultPath));
        var log = new OperationLog(OperationLog.DefaultPath);
        window.Shell.State.Activity.Changed += log.Record;
        _ = Task.Run(async () =>
        {
            if (await log.Alone) TemporaryFolders.RemoveLeftovers();
        });
        // An outcome that is not written by then would look like an interruption at the next launch.
        desktop.Exit += (_, _) => log.CloseAsync().Wait(TimeSpan.FromSeconds(2));
        desktop.MainWindow = window;
        window.Show();
        if (problem != null) window.Notify(problem);
        if (StartUp.Interrupted(await log.Interrupted) is { } interrupted) window.Notify(interrupted);
    }
}
