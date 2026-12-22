namespace RepoLark.Core;

// Empty means not set.
public sealed record GitIdentity(string Name, string Email)
{
    public static GitIdentity None { get; } = new("", "");
}

// An identity used for repositories inside one folder. Condition and IncludePath are the config
// entry as Git holds it, so the same entry can be taken out and put back.
public sealed record FolderIdentity(string Folder, GitIdentity Identity, string Condition, string IncludePath);

public sealed record GitSettings(GitIdentity Identity, bool SignCommits, IReadOnlyList<FolderIdentity> Folders);

// The few keys of the user's global Git config that RepoLark reads and writes.
public interface IGitConfig
{
    Task<GitSettings> ReadAsync(CancellationToken token);
    Task SetIdentityAsync(GitIdentity identity, CancellationToken token);
    Task SetSigningAsync(bool sign, CancellationToken token);
    Task SetFolderIdentityAsync(string folder, GitIdentity identity, CancellationToken token);
    // Takes the folder rule out of the config. The file it points to is left alone.
    Task RemoveFolderIdentityAsync(FolderIdentity folder, CancellationToken token);
    Task RestoreFolderIdentityAsync(FolderIdentity folder, CancellationToken token);
}
