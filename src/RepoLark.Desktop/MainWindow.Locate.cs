using System.ComponentModel;
using Avalonia.Input;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// Finding a repository that is no longer where it was. What is found goes through the trust prompt first.
public partial class MainWindow
{
    private (RepositoryItem Old, string Path, RepositoryTarget Target)? _locating;
    private bool _relocating;

    private void WireLocate()
    {
        Home.Attach(new GroupViewModel(_state));
        Home.LocateRequested += async item =>
        {
            if (await PickOneFolderAsync($"Choose where {item.Name} is now") is { } folder) await LocateAsync(item, folder);
        };
        LocateTrust.TrustButton.Content = "Trust and use this folder";
        LocateTrust.Dismissed += (_, _) => CancelLocate();
        LocateTrust.Approved += async (_, _) => await RelocateAsync();
    }

    internal async Task LocateAsync(RepositoryItem old, string folder)
    {
        Home.Problem.Text = null;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        RepositoryTarget? target = null;
        try
        {
            target = await Task.Run(() => RepositoryScanner.IsRepository(path) ? RepositoryInspector.Locate(path) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        if (target == null)
        {
            Home.Problem.Text = $"{RepositoryItem.Shorten(path)} is not a Git repository. Nothing was changed for {old.Name}.";
            return;
        }
        _locating = (old, path, target);
        EnableBehindPanels(false);
        LocatePanel.IsVisible = true;
        LocateTrust.Folder = path;
        UpdateLayout(); // The first time, its controls are not there to take the focus until then.
        LocateTrust.CancelButton.Focus(NavigationMethod.Tab);
        await LocateTrust.LoadAsync();
    }

    private void CancelLocate()
    {
        if (_relocating) return;
        _locating = null;
        LocatePanel.IsVisible = false;
        EnableBehindPanels(true);
        Home.Search.Focus(NavigationMethod.Tab);
    }

    private async Task RelocateAsync()
    {
        if (_relocating || _locating is not var (old, path, target) || _reader == null) return;
        _relocating = true;
        LocateTrust.IsEnabled = false;
        var found = _state.Get(path);
        var (previous, oldTarget) = (found.Target, old.Target);
        var done = false;
        try
        {
            if (RepositoryInspector.Locate(found.Path) != target)
                throw new RepositoryRefusedException("The folder changed.");
            found.Target = target;
            var status = await _reader.ReadAsync(found.Repository, _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (RepositoryInspector.Locate(found.Path) != target)
                throw new RepositoryRefusedException("The folder changed.");
            // The old tab shows the old place. It comes back where it was, on the new one.
            var index = _shell.Tabs.IndexOf(_shell.Tabs.OfType<RepositoryTab>().FirstOrDefault(t => t.Item == old)!);
            if (index > 0) _shell.Close(_shell.Tabs[index]);
            _state.Relocate(old, found, oldTarget, status);
            done = true;
            if (index > 0) _shell.Reopen(found, index);
            _shell.Save();
            RefreshRepositories([found]);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception
            or UnauthorizedAccessException or ArgumentException)
        {
            Home.Problem.Text = $"Could not use {RepositoryItem.Shorten(path)}. Check the folder and try again.";
        }
        finally
        {
            if (!done) found.Target = previous;
            _relocating = false;
            LocateTrust.IsEnabled = true;
            if (!_lifetime.IsCancellationRequested) CancelLocate();
        }
    }
}
