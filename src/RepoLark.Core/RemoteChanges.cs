namespace RepoLark.Core;

public static class RemoteNames
{
    // Why a remote cannot have this name, or null when it can. Git has the last word when it is made.
    public static string? Check(string name, IEnumerable<string> remotes)
    {
        // The name becomes part of the names of the branches remembered from it.
        if (!WorkflowRules.IsBranchName(name) || BranchPattern.IsPattern(name)) return $"Git does not allow a remote named {name}.";
        if (name.Contains('/')) return "Choose a name without a slash.";
        foreach (var remote in remotes)
        {
            if (remote == name) return $"A remote named {name} already exists.";
            if (remote.Equals(name, StringComparison.OrdinalIgnoreCase))
                return $"There is a remote named {remote}. Some systems cannot keep both apart, so choose another name.";
            if (remote.StartsWith(name + "/", StringComparison.Ordinal))
                return $"Git cannot keep {name} beside the remote {remote}. Choose another name.";
        }
        return null;
    }
}

public static class RemoteAddresses
{
    // Why a remote cannot be given this address, or null when it can. Never repeats the address.
    public static string? Check(string address) =>
        RemoteAddress.Parse(address).Blocked is { } reason
            ? reason.StartsWith("Its ", StringComparison.Ordinal) ? "This " + reason[4..] : reason
            : CloneAddress.IsAllowed(address) ? null
            : "Enter an address without a password, a token, a query or a fragment. Sign in through Git or use SSH.";
}

// What a repository has set up for one remote, and what hangs on it. Read from the config and refs, without
// contacting anything. Secrets in an address stay out of it.
public sealed record RemoteSetup(string Name, string Fingerprint, GitRemote Remote)
{
    // The addresses as they are stored, before Git's rewriting rules. Push addresses only when it has its own.
    public IReadOnlyList<RemoteAddress> Stored { get; init; } = [];
    public IReadOnlyList<RemoteAddress> StoredPush { get; init; } = [];
    // The one stored address, to edit. Null when there are several, or when RepoLark would not accept it as a new one,
    // such as one with a password in it.
    public string? Address { get; init; }
    public string? PushAddress { get; init; }

    // The branches remembered from it, such as main, that Git deletes along with it. Others are kept under its
    // name although its fetch rules leave them out. They move with it, and stay when it is removed.
    public IReadOnlyList<string> Branches { get; init; } = [];
    public IReadOnlyList<string> Others { get; init; } = [];
    // Local branches that follow one of its branches, and those that only push to it.
    public IReadOnlyList<string> Followers { get; init; } = [];
    public IReadOnlyList<string> Pushers { get; init; } = [];
    // Named by remote.pushDefault: here, or in settings outside this repository, which are left as they are.
    public bool PushDefault { get; init; }
    public bool PushDefaultOutside { get; init; }
    // Commits that only its branches have, and the branches that end in one.
    public int OnlyHere { get; init; }
    public IReadOnlyList<string> OnlyHereBranches { get; init; } = [];

    // Whether this repository's own config file sets it up, and which of its settings come from anywhere else.
    public bool IsOwn { get; init; } = true;
    public IReadOnlyList<string> Outside { get; init; } = [];
    public bool Mirror { get; init; }
    // Fetch rules that write anywhere but under the remote's own name.
    public bool OwnRules { get; init; }
    // Another remote that keeps its branches in the same place.
    public string? Shares { get; init; }
    // Git gets objects from it that a partial clone left out.
    public bool Supplies { get; init; }

    private string? Untouchable => Name.StartsWith('-') ? "Its name starts with a hyphen."
        : !IsOwn ? "It is not set up in this repository's own Git config."
        : Outside.Count > 0 ? $"Part of it is set outside this repository's own Git config: {string.Join(", ", Outside)}."
        : Mirror ? "It is set up as a mirror, which writes to your own branches." : null;

    // Why it can be neither renamed nor removed, or null when it can.
    public string? Blocked => Untouchable ?? (OwnRules ? "It has fetch rules of its own, which would be lost."
        : Shares != null ? $"{Shares} keeps its branches in the same place."
        : Supplies ? "This is a partial clone, and Git gets the files it left out from this remote." : null);

    // Why an address cannot be changed, or null when it can.
    public string? AddressBlocked(bool push) => Untouchable
        ?? (Remote.UsesHelper ? "It is set up to use a helper program, which decides what its address means."
        : (push ? StoredPush : Stored) switch
        {
            [] => push ? "It has no push address of its own." : "It has no address of its own.",
            [_] => null,
            var several => $"It has {several.Count} {(push ? "push" : "fetch")} addresses, and the others would be lost."
        });
}

// After is what is set up now, to compare with before this is undone. Problem says what Git left undone.
public sealed record RemoteChanged(RemoteSetup After, string? Problem = null)
{
    // Going back restores everything as it was.
    public bool CanUndo { get; init; }
}

// Git stopped after it had begun. The message says what the repository has now.
public sealed class RemotePartlyException(string message, string detail) : GitException(message, detail);

public interface IRemoteSetupReader
{
    // Null when there is no such remote.
    Task<RemoteSetup?> RemoteSetupAsync(Repository trustedRoot, string name, CancellationToken token);
}

// Changes the settings of remotes. Contacts nothing. Each change is refused when the remote is no longer as it was
// reviewed, and can only be canceled before Git starts: Git does several things one after the other.
public interface IRemoteEditor
{
    Task<RemoteChanged> AddRemoteAsync(Repository trustedRoot, string name, string address, CancellationToken token);
    Task<RemoteChanged> RenameRemoteAsync(Repository trustedRoot, RemoteSetup reviewed, string name, CancellationToken token);
    Task<RemoteChanged> ChangeAddressAsync(Repository trustedRoot, RemoteSetup reviewed, string address, bool push,
        CancellationToken token);
    // Deletes the branches remembered from it too, and local branches stop following it.
    Task RemoveRemoteAsync(Repository trustedRoot, RemoteSetup reviewed, CancellationToken token);
}
