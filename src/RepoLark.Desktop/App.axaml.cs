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
        SqliteWorkspaceStore? store = null;
        try
        {
            store = await SqliteWorkspaceStore.OpenAsync(SqliteWorkspaceStore.DefaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Never replace damaged data or silently reimport an older trust list.
        }
        var discards = new DiscardStore(DiscardStore.DefaultPath);
        if (store != null)
        {
            var days = ((RepoLark.Core.ISettingsStore)store).Load().KeepDiscardedDays;
            _ = Task.Run(() => discards.Purge(days));
        }
        var window = new MainWindow(store: store, settings: store, discards: discards,
            workflows: new JsonWorkflowStore(JsonWorkflowStore.DefaultPath));
        window.Shell.State.Activity.Changed += new OperationLog(OperationLog.DefaultPath).Record;
        desktop.MainWindow = window;
        window.Show();
        if (store == null)
            window.StatusBar.Warn("Workspace unavailable. Check for a lock or damaged data and restart. Changes are temporary.");
    }
}
