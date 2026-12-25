using Avalonia.Controls;
using Avalonia.Threading;

namespace RepoLark.Desktop;

// The status bar and the activity list, both from the one stream of operations.
public partial class MainWindow
{
    private void WireActivity()
    {
        var activity = new ActivityViewModel(_state.Activity);
        StatusBar.Activity.DataContext = StatusBar.ActivityList.DataContext = activity;
        _state.Activity.Changed += change => OnUiThread(() =>
        {
            activity.Take(change);
            if (ActiveView?.Workspace.Activity?.Id == change.Id) ShowStatus();
        });
        // Elapsed times move only while someone is looking.
        var clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => activity.Tick();
        var flyout = StatusBar.ActivityFlyout;
        flyout.Opened += (_, _) =>
        {
            activity.Tick();
            clock.Start();
            StatusBar.ActivityList.Focus();
        };
        flyout.Closed += (_, _) => clock.Stop();
        Closed += (_, _) => clock.Stop();
    }

    // In order either way: everything the app itself starts reports here already.
    private static void OnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }
}
