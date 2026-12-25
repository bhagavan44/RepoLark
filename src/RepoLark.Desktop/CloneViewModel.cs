using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The Clone panel: an address, and the folder the copy goes in.
internal sealed partial class CloneViewModel : ObservableObject
{
    private CancellationTokenSource? _stop;
    private bool _named;

    public Func<IRemoteSync?> Sync { get; set; } = () => null;
    // Where the settings say new clones go.
    public Func<string> DefaultParent { get; set; } = () => "";
    // Set by the window, which owns the picker. Null when the user cancels.
    public Func<Task<string?>> PickFolder { get; set; } = () => Task.FromResult<string?>(null);
    // The folder of a finished clone.
    public Action<string> Cloned { get; set; } = _ => { };
    public OperationFeed Activity { get; set; } = new();

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloneCommand))]
    public partial string Url { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloneCommand))]
    public partial string Parent { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloneCommand))]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(CloneCommand))]
    public partial bool IsRunning { get; private set; }

    public bool IsIdle => !IsRunning;

    [ObservableProperty]
    public partial string? Step { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial string? ErrorDetail { get; private set; }

    public void Open()
    {
        if (!IsRunning) (Url, Parent, Name, Error, ErrorDetail, Step, _named) = ("", DefaultParent(), "", null, null, null, false);
        IsOpen = true;
    }

    // The name Git would give the folder: the last part of the address, without ".git".
    internal static string NameFrom(string url)
    {
        var last = url.Trim().TrimEnd('/', '\\').Split('/', '\\', ':')[^1];
        return last.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? last[..^4] : last;
    }

    private string _suggested = "";

    partial void OnUrlChanged(string value)
    {
        var blocked = !string.IsNullOrWhiteSpace(value) && !CloneAddress.IsAllowed(value);
        Error = blocked ? CloneAddress.Guidance : null;
        ErrorDetail = null;
        _suggested = blocked ? "" : NameFrom(value);
        if (!_named) Name = _suggested;
    }

    // Typing a name of one's own stops it following the address.
    partial void OnNameChanged(string value) => _named = value.Length > 0 && value != _suggested;

    // One folder name, not a path, so the copy lands where the panel says.
    private bool CanClone => !IsRunning && CloneAddress.IsAllowed(Url) && System.IO.Path.IsPathFullyQualified(Parent.Trim())
        && Name.Trim() is { Length: > 0 } name && name is not ("." or "..") && System.IO.Path.GetFileName(name) == name;

    [RelayCommand]
    private async Task Choose() => Parent = await PickFolder() ?? Parent;

    [RelayCommand(CanExecute = nameof(CanClone))]
    private async Task Clone()
    {
        if (!CanClone || Sync() is not { } sync) return;
        var folder = System.IO.Path.Combine(Parent.Trim(), Name.Trim());
        using var stop = _stop = new();
        using var run = Activity.Start(OperationKind.Clone, Name.Trim(), folder, stop.Cancel);
        (IsRunning, Error, ErrorDetail, Step) = (true, null, null, "Cloning…");
        try
        {
            var progress = new Progress<string>(line =>
            {
                if (!IsRunning) return;
                Step = line;
                run.Report(line);
            });
            run.Begin();
            await sync.CloneAsync(Url.Trim(), folder, interactive: true, progress, stop.Token);
            run.Succeed();
            IsOpen = false;
            Cloned(folder);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            run.Stop();
            Error = "Stopped. Nothing was left behind.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception)
        {
            run.Fail(ex);
            Error = ex.Message;
            ErrorDetail = (ex as GitException)?.Detail;
        }
        finally
        {
            (IsRunning, Step, _stop) = (false, null, null);
        }
    }

    // Stops a clone that is running, or closes the panel.
    [RelayCommand]
    private void Cancel()
    {
        if (IsRunning) _stop?.Cancel();
        else IsOpen = false;
    }
}
