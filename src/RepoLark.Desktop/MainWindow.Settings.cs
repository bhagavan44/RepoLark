using Avalonia.Platform.Storage;

namespace RepoLark.Desktop;

// The settings screen and the file pickers it needs.
public partial class MainWindow
{
    private static readonly FilePickerFileType SettingsFiles = new("Settings") { Patterns = ["*.json"] };

    private void WireSettings() => Settings.DataContext = new SettingsViewModel(_shell, OperatingSystem.IsMacOS())
    {
        PickExport = async () => (await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export settings", SuggestedFileName = "repolark-settings.json", FileTypeChoices = [SettingsFiles]
        }))?.TryGetLocalPath(),
        PickImport = async () => (await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Import settings", FileTypeFilter = [SettingsFiles]
        })).FirstOrDefault()?.TryGetLocalPath()
    };
}
