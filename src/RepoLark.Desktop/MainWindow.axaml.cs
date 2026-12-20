using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _operation;
    private IRepositoryReader? _reader;
    private Repository? _current;
    private HistoryViewModel? _history;
    private readonly ChangesViewModel _changes = new();
    private string? _lastRefresh;

    public MainWindow()
    {
        InitializeComponent();
        ChangePanel.DataContext = _changes;
        Opened += DetectGit;
        Closed += (_, _) => _lifetime.Cancel();
    }

    internal MainWindow(IRepositoryReader reader) : this()
    {
        _reader = reader;
        Open.IsEnabled = true;
        Message.Text = "Ready";
    }

    private void ThemeChanged(object? sender, SelectionChangedEventArgs e)
    {
        RequestedThemeVariant = ((ComboBox)sender!).SelectedIndex switch
        {
            1 => ThemeVariant.Light,
            2 => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

    private async void DetectGit(object? sender, EventArgs e)
    {
        if (_reader != null) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var path = await Task.Run(GitReader.Discover, timeout.Token);
            if (path == null) throw new FileNotFoundException();
            var git = new GitReader(path);
            VersionLabel.Text = $"Git {await git.VersionAsync(timeout.Token)}";
            _reader = git;
            Message.Text = "Ready";
            Open.IsEnabled = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or OperationCanceledException)
        {
            Message.Text = "Git unavailable. Install Git on PATH and restart RepoLark.";
        }
    }

    private async void Pick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose a Git working tree root" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            ConfirmFolder(path);
        }
    }

    internal void ConfirmFolder(string path)
    {
        Candidate.Text = path;
        Welcome.IsVisible = Workspace.IsVisible = false;
        Trust.IsVisible = true;
    }

    private void Dismiss(object? sender, RoutedEventArgs e)
    {
        Trust.IsVisible = false;
        Welcome.IsVisible = _current is null;
        Workspace.IsVisible = _current != null;
    }

    private async void Approve(object? sender, RoutedEventArgs e)
    {
        Dismiss(sender, e);
        await LoadAsync(new Repository(Candidate.Text!));
    }

    private async void Reload(object? sender, RoutedEventArgs e) => await LoadAsync(_current!);

    private void Stop(object? sender, RoutedEventArgs e) => _operation?.Cancel();

    private void ShowHistory(bool visible)
    {
        Details.IsVisible = false;
        History.SelectedIndex = -1;
        History.IsVisible = HistoryHeader.IsVisible = visible;
        ChangePanel.IsVisible = Summary.IsVisible = !visible;
        ToggleView.Content = visible ? "Changes" : "History";
    }

    private void BackToHistory(object? sender, RoutedEventArgs e)
    {
        var index = History.SelectedIndex;
        ShowHistory(true);
        History.ScrollIntoView(index);
        History.Focus();
    }

    private async void SelectCommit(object? sender, SelectionChangedEventArgs e)
    {
        if (History.SelectedItem is GraphRow row && _current != null)
            await LoadAsync(_current, selected: row.Commit);
    }

    private async void ChangeView(object? sender, RoutedEventArgs e)
    {
        ShowHistory(ChangePanel.IsVisible);
        if (History.IsVisible && _history is { Rows.Count: 0, HasMore: true })
            await LoadAsync(_current!, historyOnly: true);
    }

    private async void Older(object? sender, RoutedEventArgs e) => await LoadAsync(_current!, historyOnly: true);

    internal async Task LoadAsync(Repository repository, bool historyOnly = false, Commit? selected = null)
    {
        if (_operation != null || _reader == null) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        HistorySearch.IsEnabled = History.IsEnabled = Back.IsEnabled = false;
        ToggleView.IsEnabled = More.IsEnabled = Open.IsEnabled = Switch.IsEnabled = Refresh.IsEnabled = false;
        Cancel.IsVisible = true;
        var readingHistory = historyOnly;
        Message.Text = historyOnly ? "Reading history…" : $"Reading {repository.Name}…";
        try
        {
            if (selected != null)
            {
                Message.Text = "Reading changed files…";
                var files = await _reader.CommitFilesAsync(repository, selected, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                Details.DataContext = selected;
                CommitFilePanel.DataContext = ChangesViewModel.ForCommit(files);
                var count = files.Count switch { 0 => "No changes", 1 => "1 changed file", _ => $"{files.Count:N0} changed files" };
                Comparison.Text = selected.Parents.Length switch
                {
                    0 => $"{count} · Root commit",
                    1 => $"{count} · Parent {selected.Parents[0][..8]}",
                    _ => $"{count} · Compared with first parent {selected.Parents[0][..8]}"
                };
                History.IsVisible = HistoryHeader.IsVisible = false;
                Details.IsVisible = true;
                Message.Text = _lastRefresh;
                return;
            }
            if (historyOnly)
            {
                await _history!.LoadAsync(_reader, repository, operation.Token);
                Message.Text = _lastRefresh;
                return;
            }

            var status = await _reader.ReadAsync(repository, operation.Token);
            var history = new HistoryViewModel(status.Head);
            if (_current == repository && status.Head != null && _history != null)
            {
                history.Query = _history.Query;
                history.Kind = _history.Kind;
            }
            var keepHistory = _current == repository && (History.IsVisible || Details.IsVisible);
            if (keepHistory)
            {
                readingHistory = true;
                await history.LoadAsync(_reader, repository, operation.Token);
            }
            operation.Token.ThrowIfCancellationRequested();
            _history = history;
            HistorySearch.DataContext = History.DataContext = HistoryHeader.DataContext = history;
            ShowHistory(keepHistory);
            _changes.Update(status.Files, reset: _current != repository);
            _current = repository;
            Project.Text = repository.Name;
            Location.Text = repository.RootPath;
            ToolTip.SetTip(Location, repository.RootPath);
            Branch.Text = status.Branch;
            Tracking.Text = status.Tracking;
            Summary.Text = status.Summary;
            Welcome.IsVisible = false;
            Workspace.IsVisible = true;
            _lastRefresh = $"Updated {DateTime.Now:T}";
            Message.Text = _lastRefresh;
        }
        catch (OperationCanceledException)
        {
            Message.Text = "Canceled. " + _lastRefresh;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            Message.Text = (ex switch
            {
                DirectoryNotFoundException => "Choose a working tree root containing .git.",
                FileNotFoundException => "Git unavailable. Check PATH and restart.",
                _ when selected != null => "Cannot read changed files. Select the commit to retry.",
                _ when readingHistory => "Cannot read history. Refresh to check for a new HEAD.",
                InvalidDataException => "Git status is incomplete or too large to display.",
                _ => "Cannot read status. Check repository access and Git ownership."
            }) + " " + _lastRefresh;
        }
        finally
        {
            _operation = null;
            HistorySearch.IsEnabled = History.IsEnabled = Back.IsEnabled = true;
            if (selected != null && !Details.IsVisible) History.SelectedIndex = -1;
            Cancel.IsVisible = false;
            ToggleView.IsEnabled = More.IsEnabled = Open.IsEnabled = Switch.IsEnabled = Refresh.IsEnabled = true;
        }
    }
}
