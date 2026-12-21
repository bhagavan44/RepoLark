using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private IWorkspaceStore? _store;
    private WorkspaceState _saved = new();

    public MainWindow()
    {
        InitializeComponent();
        Workspace.StatusChanged += ShowStatus;
        Workspace.RepositoryOpened += () =>
        {
            Welcome.IsVisible = false;
            Workspace.IsVisible = true;
        };
        Workspace.ThemeToggle.Click += ToggleTheme;
        Workspace.Settings.Flyout = (Flyout)Resources["SettingsFlyout"]!;
        Opened += DetectGit;
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            Workspace.Close();
        };
    }

    internal MainWindow(IRepositoryReader? reader = null, IWorkspaceStore? store = null) : this()
    {
        if (store != null)
        {
            _saved = store.Load();
            ThemePicker.SelectedIndex = (int)_saved.Theme;
            _store = store; // Set last, so restoring the theme does not save it again.
        }
        if (reader != null) UseReader(reader);
    }

    private void UseReader(IRepositoryReader reader)
    {
        Workspace.Reader = reader;
        Message.Text = "Ready";
        Open.IsEnabled = true;
    }

    private void ShowStatus()
    {
        Message.Text = Workspace.Message;
        Cancel.IsVisible = Workspace.IsBusy;
        Open.IsEnabled = Switch.IsEnabled = !Workspace.IsBusy;
    }

    private async void ThemeChanged(object? sender, SelectionChangedEventArgs e)
    {
        var theme = (ThemePreference)((ComboBox)sender!).SelectedIndex;
        RequestedThemeVariant = theme switch
        {
            ThemePreference.Light => ThemeVariant.Light,
            ThemePreference.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
        if (_store == null || theme == _saved.Theme) return;
        _saved = _saved with { Theme = theme };
        try
        {
            await _store.SaveAsync(_saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message.Text = "Cannot save the theme. It applies until you close RepoLark.";
        }
    }

    private void ToggleTheme(object? sender, RoutedEventArgs e) => ThemePicker.SelectedIndex =
        (int)(ActualThemeVariant == ThemeVariant.Dark ? ThemePreference.Light : ThemePreference.Dark);

    private async void DetectGit(object? sender, EventArgs e)
    {
        if (Workspace.Reader != null) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var path = await Task.Run(GitReader.Discover, timeout.Token);
            if (path == null) throw new FileNotFoundException();
            var git = new GitReader(path);
            VersionLabel.Text = $"Git {await git.VersionAsync(timeout.Token)}";
            UseReader(git);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or OperationCanceledException)
        {
            Message.Text = "Cannot run Git. Check that Git is installed and on PATH, then restart RepoLark.";
        }
    }

    private async void Pick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose the folder containing .git" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            ConfirmFolder(path);
        }
    }

    internal void ConfirmFolder(string path)
    {
        Trust.Folder = path;
        Welcome.IsVisible = Workspace.IsVisible = false;
        Trust.IsVisible = true;
    }

    private void Dismiss(object? sender, EventArgs e)
    {
        Trust.IsVisible = false;
        Welcome.IsVisible = Workspace.Repository is null;
        Workspace.IsVisible = Workspace.Repository != null;
    }

    private async void Approve(object? sender, EventArgs e)
    {
        Dismiss(sender, e);
        await Workspace.LoadAsync(new Repository(Trust.Folder!));
    }

    private void Stop(object? sender, RoutedEventArgs e) => Workspace.Cancel();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.F5 || !Workspace.IsVisible) return;
        Workspace.Reload();
        e.Handled = true;
    }
}
