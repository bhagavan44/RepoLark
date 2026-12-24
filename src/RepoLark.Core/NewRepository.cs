namespace RepoLark.Core;

// An empty folder the user approved for a new repository, and the name of its first branch.
public sealed record NewRepository(string Folder, string Branch)
{
    // Throws RepositoryRefusedException when a repository must not be made there. Run just before Git is.
    public Action? Verify { get; init; }
}

public interface IRepositoryInitializer
{
    // The name Git is set to give a first branch.
    Task<string> DefaultBranchAsync(CancellationToken token);

    // Makes a repository with nothing committed. Nothing already in the folder is changed or removed.
    Task InitializeAsync(NewRepository repository, CancellationToken token);
}
