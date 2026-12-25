using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// Making a repository from the home tab.
public partial class MainWindow
{
    private readonly NewRepositoryViewModel _newRepository = new();
    private IRepositoryInitializer? _initializer;

    // Null until Git is found. Tests put their own here.
    internal IRepositoryInitializer? Initializer
    {
        get => _initializer;
        set
        {
            _initializer = value;
            Home.New.IsEnabled = value != null;
        }
    }

    internal NewRepositoryViewModel NewRepository => _newRepository;

    private void WireNewRepository()
    {
        _newRepository.Initializer = () => Initializer;
        _newRepository.Activity = _state.Activity;
        _newRepository.PickFolder = () => PickOneFolderAsync("Choose an empty folder");
        _newRepository.Created = AddNewRepositoryAsync;
        Home.Attach(_newRepository);
        Closed += (_, _) => _newRepository.CancelCommand.Execute(null);
    }

    // The user approved this folder by name and RepoLark made what is in it, so no second trust prompt.
    private async Task AddNewRepositoryAsync(string folder)
    {
        var item = _state.Get(folder);
        // A tab left from what was at this path before would go on showing it.
        if (_shell.Tabs.OfType<RepositoryTab>().FirstOrDefault(tab => tab.Item == item) is { } stale) _shell.Close(stale);
        item.Target = RepositoryInspector.Locate(item.Path) ?? throw new IOException("The new repository cannot be read.");
        var status = await _reader!.ReadAsync(item.Repository, _lifetime.Token);
        _state.Remember(item, status);
        _shell.Open(item.Path);
        RefreshRepositories([item]);
    }
}
