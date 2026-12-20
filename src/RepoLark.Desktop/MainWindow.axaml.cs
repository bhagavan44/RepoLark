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
    private string? _lastRefresh;

    public MainWindow()
    {
        InitializeComponent();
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

    internal async Task LoadAsync(Repository repository)
    {
        if (_operation != null || _reader == null) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        Open.IsEnabled = Switch.IsEnabled = Refresh.IsEnabled = false;
        Cancel.IsVisible = true;
        Message.Text = $"Reading {repository.Name}…";
        try
        {
            var status = await _reader.ReadAsync(repository, operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            _current = repository;
            Project.Text = repository.Name;
            Location.Text = repository.RootPath;
            ToolTip.SetTip(Location, repository.RootPath);
            Branch.Text = status.Branch;
            Tracking.Text = status.Tracking;
            Changes.ItemsSource = status.Files;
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
                InvalidDataException => "Git status is incomplete or too large to display.",
                _ => "Cannot read status. Check repository access and Git ownership."
            }) + " " + _lastRefresh;
        }
        finally
        {
            _operation = null;
            Cancel.IsVisible = false;
            Open.IsEnabled = Switch.IsEnabled = Refresh.IsEnabled = true;
        }
    }
}
