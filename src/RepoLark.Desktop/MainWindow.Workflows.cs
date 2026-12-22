using System.ComponentModel;
using Avalonia.Platform.Storage;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The Workflows screen, its file pickers and what it reads from the repositories.
public partial class MainWindow
{
    private static readonly FilePickerFileType WorkflowFiles = new("Workflows") { Patterns = ["*.json"] };

    private WorkflowSetupViewModel _setup = null!;

    private void WireWorkflows()
    {
        Workflows.DataContext = _setup = new(_state)
        {
            ReadBranches = ReadRemoteBranchesAsync,
            PickExport = async () => (await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Export workflows", SuggestedFileName = "repolark-workflows.json", FileTypeChoices = [WorkflowFiles]
            }))?.TryGetLocalPath(),
            PickImport = () => PickFileAsync("Import workflows", WorkflowFiles)
        };
        _setup.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkflowSetupViewModel.Status)) ShowStatus();
        };
        Workflows.DoneRequested += _shell.CloseWorkflows;
        _state.WorkflowsChanged += () =>
        {
            foreach (var view in _views.Values) view.Workspace.ApplyWorkflow();
        };
    }

    private void ShowWorkflows(bool show)
    {
        var opening = show && !Workflows.IsVisible;
        Workflows.IsVisible = show;
        if (opening) OpenWorkflowScreen();
    }

    private async void OpenWorkflowScreen()
    {
        try
        {
            await _setup.OpenAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    // The branches a release can be compared across are the fetched remote ones, never local ones.
    private async Task<IReadOnlyList<string>?> ReadRemoteBranchesAsync(RepositoryItem item)
    {
        if (_reader == null || !_state.IsTrusted(item)) return null;
        try
        {
            var refs = await _reader.RefsAsync(item.Repository, _lifetime.Token);
            return refs.RemoteBranches.Select(branch => branch.Name).Distinct().ToArray();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
