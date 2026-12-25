using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// The New repository panel: an empty folder, and the name of the first branch.
internal sealed partial class NewRepositoryViewModel : ObservableObject
{
    private CancellationTokenSource? _stop;
    private int _checks;

    public Func<IRepositoryInitializer?> Initializer { get; set; } = () => null;
    // Set by the window, which owns the picker. Null when the user cancels.
    public Func<Task<string?>> PickFolder { get; set; } = () => Task.FromResult<string?>(null);
    // Lists and opens the repository that was just made.
    public Func<string, Task> Created { get; set; } = _ => Task.CompletedTask;
    public OperationFeed Activity { get; set; } = new();

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Folder { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BranchProblem), nameof(Approval))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string Branch { get; set; } = "";

    // The folder that passed the checks, with links followed. Null until one has.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Approval))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string? Destination { get; private set; }

    [ObservableProperty]
    public partial string? FolderProblem { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial bool IsRunning { get; private set; }

    public bool IsIdle => !IsRunning;

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial string? ErrorDetail { get; private set; }

    public string? BranchProblem => Branch.Trim() is { Length: > 0 } name
        && (!WorkflowRules.IsBranchName(name) || BranchPattern.IsPattern(name)) ? $"Git does not allow a branch named {name}." : null;

    // What selecting the button approves.
    public string? Approval => Destination != null && BranchProblem == null && Branch.Trim() is { Length: > 0 } branch
        ? $"Creates a repository in {Destination} on the branch {branch}. RepoLark will trust it and run Git in it."
        : null;

    // The check of the folder typed last, for tests to await.
    internal Task Checking { get; private set; } = Task.CompletedTask;

    public async Task OpenAsync()
    {
        IsOpen = true;
        if (IsRunning) return;
        (Folder, Branch, Error, ErrorDetail) = ("", "", null, null);
        var name = "main";
        try
        {
            if (Initializer() is { } initializer) name = await initializer.DefaultBranchAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            // Only the suggestion is missing. Making the repository says what is wrong with Git.
        }
        // Not over a name typed while Git was asked.
        if (Branch.Length == 0) Branch = name;
    }

    partial void OnFolderChanged(string value)
    {
        (Error, ErrorDetail) = (null, null);
        Checking = CheckAsync(value.Trim());
    }

    // Off the UI thread: the folder can be on a slow disk.
    private async Task CheckAsync(string folder)
    {
        var check = ++_checks;
        (Destination, FolderProblem) = (null, null);
        if (folder.Length == 0) return;
        var (problem, resolved) = await Task.Run(() =>
        {
            var problem = NewRepositoryFolder.Problem(folder);
            return (problem, problem == null ? NewRepositoryFolder.Resolve(folder) : null);
        });
        if (check == _checks) (Destination, FolderProblem) = (resolved, problem);
    }

    private bool CanCreate => !IsRunning && Approval != null;

    [RelayCommand]
    private async Task Choose() => Folder = await PickFolder() ?? Folder;

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task Create()
    {
        if (!CanCreate || Destination is not { } folder || Initializer() is not { } initializer) return;
        using var stop = _stop = new();
        using var run = Activity.Start(OperationKind.CreateRepository, System.IO.Path.GetFileName(folder), folder, stop.Cancel);
        (IsRunning, Error, ErrorDetail) = (true, null, null);
        var made = false;
        try
        {
            run.Begin();
            await initializer.InitializeAsync(new(folder, Branch.Trim()) { Verify = () => NewRepositoryFolder.Require(folder) },
                stop.Token);
            made = true;
            run.Succeed();
            await Created(folder);
            IsOpen = false;
        }
        catch (OperationCanceledException) when (!made)
        {
            run.Stop();
            Error = "Stopped. No repository was made.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception
            or OperationCanceledException)
        {
            run.Fail(ex);
            Error = made
                ? $"The repository was made in {folder}, but RepoLark could not add it. Close this, select Add repository and choose that folder."
                : ex is UnauthorizedAccessException ? "RepoLark cannot write to that folder." : ex.Message;
            ErrorDetail = (ex as GitException)?.Detail;
            // The folder is taken now, so the button must not offer it again.
            if (made) (_checks, Destination) = (_checks + 1, null);
        }
        finally
        {
            (IsRunning, _stop) = (false, null);
        }
    }

    // Stops a run, or closes the panel.
    [RelayCommand]
    private void Cancel()
    {
        if (IsRunning) _stop?.Cancel();
        else IsOpen = false;
    }
}
