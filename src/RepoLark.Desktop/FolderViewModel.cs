using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// The confirmation before a folder is trusted. It shows what was found, without running Git in any of it.
internal sealed partial class FolderViewModel : ObservableObject
{
    private const int Shown = 50;
    private CancellationTokenSource? _scan;

    // The folder the user confirmed.
    public Action<string> Confirmed { get; set; } = _ => { };

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Folder { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial bool IsScanning { get; private set; }

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<string> Found { get; private set; } = [];

    // Said for a folder that holds far more than projects.
    [ObservableProperty]
    public partial string? Warning { get; private set; }

    public async Task OpenAsync(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        _scan?.Cancel();
        var scan = _scan = new();
        (Folder, Found, Summary, Warning) = (folder, [], "Looking for repositories…", Broad(folder));
        (IsOpen, IsScanning) = (true, true);
        try
        {
            var found = await Task.Run(() => RepositoryScanner.Scan(folder, scan.Token), scan.Token);
            if (scan != _scan) return;
            var names = found.Select(path => path == folder ? Path.GetFileName(path) : Path.GetRelativePath(folder, path)).ToList();
            if (names.Count > Shown) names = [.. names.Take(Shown), $"and {names.Count - Shown:N0} more"];
            Found = names;
            Summary = found.Count switch
            {
                0 => "No repositories found yet. Ones added later will be listed.",
                1 => "1 repository found.",
                _ => $"{found.Count:N0} repositories found."
            };
            IsScanning = false;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static string? Broad(string folder)
    {
        var home = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        return Path.GetPathRoot(folder)!.TrimEnd(Path.DirectorySeparatorChar) == folder.TrimEnd(Path.DirectorySeparatorChar)
                || TrustRule.Covers(folder, home, StringComparison.OrdinalIgnoreCase)
            ? "This covers much more than your projects, including anything you download. A folder that only holds your projects is safer."
            : null;
    }

    private bool CanConfirm => !IsScanning;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        IsOpen = false;
        Confirmed(Folder);
    }

    [RelayCommand]
    private void Cancel()
    {
        _scan?.Cancel();
        IsOpen = false;
    }
}
