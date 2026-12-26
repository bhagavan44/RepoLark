using System.ComponentModel;
using Avalonia.Platform.Storage;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop;

// The settings screen, its file pickers and the Git program it can change.
public partial class MainWindow
{
    private static readonly FilePickerFileType SettingsFiles = new("Settings") { Patterns = ["*.json"] };

    private string? _gitPath;
    private string _gitVersion = "";
    private GitReader? _git;
    private GitWriter? _gitWriter;
    // What Git said when a program last failed to report its version.
    private string? _gitFailure;

    // Null until Git is found. Tests put their own here.
    internal IGitConfig? GitSettings { get; set; }

    internal HostAccounts Accounts { get; private set; } = null!;

    // Tests put their own here.
    internal Func<Uri, Task<bool>>? OpenLink { get; set; }

    private void OpenHosts()
    {
        _shell.OpenSettings();
        if (Settings.DataContext is SettingsViewModel model) model.Section = model.Sections.First(section => section.Name == "Hosts");
    }

    private void WireSettings() => Settings.DataContext = new SettingsViewModel(_shell, OperatingSystem.IsMacOS(), Accounts = new(_state))
    {
        GitConfig = () => GitSettings,
        OpenLink = link => OpenLink?.Invoke(link) ?? Launcher.LaunchUriAsync(link),
        RemoteSync = () => RemoteSync,
        GitProgram = () => _gitPath is { } path ? (path, _gitVersion) : null,
        CheckGit = VersionOfAsync,
        PickExport = async () => (await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export settings", SuggestedFileName = "repolark-settings.json", FileTypeChoices = [SettingsFiles]
        }))?.TryGetLocalPath(),
        PickImport = () => PickFileAsync("Import settings", SettingsFiles),
        PickCloneFolder = () => PickOneFolderAsync("Choose where Clone puts new repositories"),
        AddFolder = PickAndAddFolderAsync,
        PickGit = () => PickFileAsync("Choose the Git program", FilePickerFileTypes.All),
        PickFolder = async () => (await StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose a folder" }))
            .FirstOrDefault()?.TryGetLocalPath()
    };

    private async Task<string?> PickFileAsync(string title, FilePickerFileType type) =>
        (await StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = [type] }))
            .FirstOrDefault()?.TryGetLocalPath();

    private async Task<string?> VersionOfAsync(string path)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var reader = new GitReader(path);
            var version = await reader.VersionAsync(timeout.Token);
            if (!GitVersions.IsSupported(version))
                _gitFailure = $"Git {version} at {path} is older than {GitVersions.Minimum}.";
            else if (await reader.MissingCommandAsync(timeout.Token) is { } missing)
                _gitFailure = $"Git {version} lacks git {missing}. Choose a full Git installation in Settings.";
            else return version;
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or Win32Exception or OperationCanceledException)
        {
            _gitFailure = (ex as GitException)?.Detail;
            return null;
        }
    }

    // The program the user chose, or the one found on this computer when that no longer works.
    private async Task StartGitAsync()
    {
        var chosen = _state.Settings.GitPath;
        var path = chosen;
        var version = path == null ? null : await VersionOfAsync(path);
        if (version == null)
            (path, version) = await FindGitAsync();
        if (version == null)
        {
            // The home tab is all there is without Git, and adding a repository is what it cannot do.
            Home.Problem.Text =
                $"Cannot run Git. Check that Git {GitVersions.Minimum} or later is installed and on PATH, then restart RepoLark.";
            Home.Problem.Detail = _gitFailure;
            _notice = "";
            ShowStatus();
            return;
        }
        UseProgram(path!, version);
        if (chosen != null && chosen != path) StatusBar.Warn("The Git program you chose cannot be used, so the detected one is in use.");
    }

    // The first installed Git that runs and is new enough.
    private async Task<(string? Path, string? Version)> FindGitAsync()
    {
        foreach (var path in await Task.Run(() => GitReader.Installed().Distinct().ToArray(), _lifetime.Token))
            if (await VersionOfAsync(path) is { } version) return (path, version);
        return (null, null);
    }

    private void UseProgram(string path, string version)
    {
        (_gitPath, _gitVersion) = (path, version);
        StatusBar.VersionLabel.Text = $"Git {version}";
        if (_git == null)
        {
            _git = new(path);
            _gitWriter = new(path);
            GitSettings = new GitConfig(path);
            RemoteSync = new GitRemoteSync(path);
            Initializer = new GitInitializer(path);
            Home.Problem.Text = null;
            UseGit(_git, _gitWriter);
            return;
        }
        // Open tabs keep their reader, so what is typed in them stays.
        _git.Executable = _gitWriter!.Executable = path;
        if (GitSettings is GitConfig config) config.Executable = path;
        if (RemoteSync is GitRemoteSync sync) sync.Executable = path;
        if (Initializer is GitInitializer initializer) initializer.Executable = path;
    }

    // Follows a change of the Git program in the settings.
    private async void FollowGitSetting(string? before)
    {
        var chosen = _state.Settings.GitPath;
        // A test's reader is never replaced. Without any Git yet, a chosen program starts it.
        if (chosen == before || _git == null && _reader != null) return;
        var (path, version) = chosen == null ? await FindGitAsync() : (chosen, await VersionOfAsync(chosen));
        if (path != null && version != null) UseProgram(path, version);
        (Settings.DataContext as SettingsViewModel)?.ShowGit();
    }
}
