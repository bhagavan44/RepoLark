using Avalonia.Input;
using Avalonia.Platform.Storage;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// Trusted folders: confirming one, and listing what is in them.
public partial class MainWindow
{
    private readonly FolderViewModel _folder = new();
    private bool _scanning;
    private bool _scanAgain;

    internal FolderViewModel AddingFolder => _folder;

    private void WireFolders()
    {
        FolderPanel.DataContext = _folder;
        _folder.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(FolderViewModel.IsOpen)) return;
            FolderPanel.IsVisible = _folder.IsOpen;
            // Nothing behind the panel can be reached with the keyboard while it is open.
            TabStrip.IsEnabled = Home.IsEnabled = Workspaces.IsEnabled = Settings.IsEnabled = !_folder.IsOpen;
            if (!_folder.IsOpen) return;
            UpdateLayout(); // The first time, its controls are not there to take the focus until then.
            FolderPanel.Cancel.Focus(NavigationMethod.Tab);
        };
        _folder.Confirmed = folder =>
        {
            _state.AddFolder(folder);
            ScanFolders();
        };
        Home.AddFolder.Click += async (_, _) => await PickAndAddFolderAsync();
        WireReview();
    }

    private async Task<string?> PickOneFolderAsync(string title) =>
        (await StorageProvider.OpenFolderPickerAsync(new() { Title = title })).FirstOrDefault()?.TryGetLocalPath();

    private async Task PickAndAddFolderAsync()
    {
        if (await PickOneFolderAsync("Choose the folder that holds your repositories") is { } folder)
            await _folder.OpenAsync(folder);
    }

    // Finds what is in the folders now, lists it and reads it. One scan at a time.
    private async void ScanFolders()
    {
        if (_reader == null || _state.Folders.Count == 0) return;
        if (_scanning)
        {
            _scanAgain = true;
            return;
        }
        _scanning = true;
        try
        {
            do
            {
                _scanAgain = false;
                var folders = _state.Folders.ToArray();
                var found = await Task.Run(() => folders.SelectMany(folder => RepositoryScanner.Scan(folder, _lifetime.Token))
                    .Distinct().ToArray(), _lifetime.Token);
                // A folder removed meanwhile covers nothing, so what was found in it is left out.
                RefreshRepositories(_state.Found(found));
            } while (_scanAgain);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _scanning = false;
        }
    }
}
