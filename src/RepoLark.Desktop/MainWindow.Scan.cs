using System.ComponentModel;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

public partial class MainWindow
{
    private ScanReview _review = null!;
    private readonly Queue<ScanCandidate> _choices = [];
    private bool _adding;

    private void WireReview()
    {
        ScanPanel.DataContext = _review = new ScanReview(_state);
        Home.Scan.Click += async (_, _) => await PickScanAsync();
        Home.FirstScan.Click += async (_, _) => await PickScanAsync();
        CancelScan.Click += (_, _) => CancelReview();
        ReviewSelection.Click += (_, _) =>
        {
            foreach (var choice in _review.Choices.Where(c => c.Selected)) _choices.Enqueue(choice.Candidate);
            if (_choices.Count == 0)
            {
                _review.Status = "Select a working tree to review.";
                return;
            }
            ScanPanel.IsVisible = false;
            ReviewPanel.IsVisible = true;
            NextCandidate();
        };
        ScanTrust.TrustButton.Content = "Trust and add";
        ScanTrust.CancelButton.Content = "Skip";
        ScanTrust.Dismissed += (_, _) => { if (_choices.TryDequeue(out _)) NextCandidate(); };
        ScanTrust.Approved += async (_, _) => await AddReviewedAsync();
    }

    private async Task PickScanAsync()
    {
        var roots = (await StorageProvider.OpenFolderPickerAsync(new()
        {
            Title = "Scan for repositories", AllowMultiple = true
        })).Select(folder => folder.TryGetLocalPath()).OfType<string>().ToArray();
        if (roots.Length > 0) await ReviewAsync(roots);
    }

    internal async Task ReviewAsync(string[] roots)
    {
        TabStrip.IsEnabled = Home.IsEnabled = Workspaces.IsEnabled = Settings.IsEnabled = false;
        ScanPanel.IsVisible = true;
        CancelScan.Focus(NavigationMethod.Tab);
        await _review.FindAsync(roots, _lifetime.Token);
    }

    private void CancelReview()
    {
        if (_adding) return;
        _review.Cancel();
        _choices.Clear();
        ScanPanel.IsVisible = ReviewPanel.IsVisible = false;
        TabStrip.IsEnabled = Home.IsEnabled = Workspaces.IsEnabled = Settings.IsEnabled = true;
        Home.Scan.Focus(NavigationMethod.Tab);
    }

    private async void NextCandidate()
    {
        if (!_choices.TryPeek(out var candidate))
        {
            CancelReview();
            return;
        }
        ScanTrust.Folder = candidate.Path;
        ScanTrust.CancelButton.Focus(NavigationMethod.Tab);
        await ScanTrust.LoadAsync();
    }

    private async Task AddReviewedAsync()
    {
        if (_adding || !_choices.TryDequeue(out var candidate) || _reader == null) return;
        _adding = true;
        ScanTrust.IsEnabled = false;
        try
        {
            var item = _review.Approve(candidate);
            if (item == null) throw new RepositoryRefusedException("This folder changed or is already listed. Scan again.");
            // Admit just this one verified tree. The parent folder never becomes a trust root.
            var status = await _reader.ReadAsync(item.Repository, _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (RepositoryInspector.Locate(item.Path) != candidate.Target)
                throw new RepositoryRefusedException("The working tree changed. Scan again.");
            _state.Remember(item, status);
            RefreshRepositories([item]);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception
            or UnauthorizedAccessException or ArgumentException)
        {
            Home.Problem.Text = $"Could not add {RepositoryItem.Shorten(candidate.Path)}. Check the folder and scan again.";
        }
        finally
        {
            _adding = false;
            ScanTrust.IsEnabled = true;
            if (!_lifetime.IsCancellationRequested) NextCandidate();
        }
    }
}
