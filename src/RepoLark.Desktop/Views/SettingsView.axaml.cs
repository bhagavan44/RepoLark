using Avalonia.Controls;

namespace RepoLark.Desktop;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private void Commit(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        (((Control)sender!).DataContext as InputRow)?.CommitCommand.Execute(null);
}
