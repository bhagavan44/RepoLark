namespace RepoLark.Core;

public enum SubmodulePlaceKind { Missing, Empty, Files, Repository, Unsafe }

// What is at a submodule's path, read from its files alone. Git did not run there.
public sealed record SubmodulePlace(SubmodulePlaceKind Kind)
{
    // Why RepoLark does not go there. Only for Unsafe.
    public string? Problem { get; init; }
    // The commit that is checked out. Null when the files do not say.
    public string? Commit { get; init; }
    // The local branch that is checked out, or null when it is on a commit by itself.
    public string? Branch { get; init; }
    public RepositoryTarget? Target { get; init; }
}

// What Git says about a submodule that the user trusts. Ahead and Behind are null unless both commits are there.
public sealed record SubmoduleWork(int Changed, int Untracked, int Conflicted)
{
    public int? Ahead { get; init; }
    public int? Behind { get; init; }
    public GitOperation Operation { get; init; }
}

// A submodule as the repository around it records it. Path has "/" between its parts.
public sealed record Submodule(string Path)
{
    // The commit in the index. Null when only .gitmodules or the last commit knows it.
    public string? Recorded { get; init; }
    // The commit in HEAD, which is another one when a change is staged.
    public string? Committed { get; init; }
    public bool IsConflicted { get; init; }
    // False when .gitmodules has nothing on this path.
    public bool IsListed { get; init; }
    // Where .gitmodules says that it comes from. Null when it names no address.
    public RemoteAddress? Source { get; init; }
    public SubmodulePlace Place { get; init; } = new(SubmodulePlaceKind.Missing);
    public bool IsTrusted { get; init; }
    // Null when Git was not asked: it is not trusted, not there, or Unread says why.
    public SubmoduleWork? Work { get; init; }
    public string? Unread { get; init; }
    // Why RepoLark never touches it, whatever its state is.
    public string? Refused { get; init; }

    public bool IsAtRecorded => Recorded != null && Place.Commit == Recorded;
}

// What an update of one submodule would do.
public sealed record SubmodulePlan(Submodule Submodule)
{
    // Why it cannot be updated, or null.
    public string? Blocked { get; init; }
    // It is cloned first. Otherwise what is there moves to the recorded commit.
    public bool IsNew { get; init; }
    // The only address that is contacted, as Git uses it. Null when nothing is.
    public RemoteAddress? Contacts { get; init; }
    // It goes unencrypted.
    public bool IsPlain { get; init; }
    // What each place names: .gitmodules, .git/config of this repository, and the submodule's own remote.
    public RemoteAddress? Listed { get; init; }
    public RemoteAddress? Configured { get; init; }
    public RemoteAddress? Remote { get; init; }
    // They do not all name the same address.
    public bool Differs { get; init; }
    // What the settings say an update should do instead of a checkout, which is not done.
    public string? OtherWay { get; init; }
    // Commits that only the submodule's checked-out commit leads to. They are kept in it first.
    public StrandedCommits? Stranded { get; init; }
    // Another one whenever something that the plan was made from changes, also a part of an address that is not shown.
    public string Key { get; init; } = "";
}

public sealed record UpdatedSubmodule(string Path, string Commit)
{
    public RecoveryRef? Kept { get; init; }
    // It is at the commit, but something else went wrong, as in a hook.
    public string? Problem { get; init; }
    public string? Detail { get; init; }
}

// One submodule was not updated. The message names it, says how it was left, and what to do next.
public sealed class SubmoduleException(string message, Exception cause) : GitException(message, (cause as GitException)?.Detail ?? "")
{
    public Exception Cause { get; } = cause;
}

// How a submodule's own folder is reached. Look reads files only. Trusted gives the repository there when the user
// trusts it, and null otherwise: then Git does not run in it. Both take the path as the repository around it has it.
public sealed record SubmoduleAccess(Func<string, SubmodulePlace> Look, Func<string, Task<Repository?>> Trusted);

public interface ISubmoduleReader
{
    // Those of this repository only, never what is inside them. Contacts nothing.
    Task<IReadOnlyList<Submodule>> SubmodulesAsync(Repository trustedRoot, SubmoduleAccess access, CancellationToken token);
    Task<IReadOnlyList<SubmodulePlan>> PreviewSubmodulesAsync(Repository trustedRoot, IReadOnlyList<string> paths, SubmoduleAccess access,
        CancellationToken token);
}

public interface ISubmoduleUpdater
{
    // Clones one submodule that is not there yet, or moves one to the recorded commit. Looks again first, and refuses when
    // anything is not as reviewed. Never forces, merges, rebases, tries twice or goes into submodules inside it. The token
    // stops a clone, which leaves nothing behind, or a fetch, but not the checkout after it.
    Task<UpdatedSubmodule> UpdateSubmoduleAsync(Repository trustedRoot, SubmodulePlan reviewed, SubmoduleAccess access, bool interactive,
        IProgress<string>? progress, CancellationToken token);
}

// .gitmodules comes with the repository, so whoever wrote it chose every name, path and address in it.
public static class SubmoduleRules
{
    // Null when the path stays inside the working tree on every system.
    public static string? PathProblem(string path)
    {
        if (path.Length == 0 || path.Any(char.IsControl) || path.Contains('\uFFFD')) return "Its path cannot be used.";
        if (path.StartsWith('-')) return "Its path starts with a hyphen, which Git could take for an option.";
        if (path.StartsWith('/') || path.Contains('\\') || path.Length > 1 && path[1] == ':') return "Its path is not inside this repository.";
        foreach (var part in path.Split('/'))
        {
            if (part is "" or "." or "..") return "Its path leads out of this repository.";
            // Other systems leave out what is at the end, and some characters that cannot be seen.
            var plain = new string(part.Where(c => c is not (>= '\u200B' and <= '\u200F' or >= '\u202A' and <= '\u202E' or >= '\u2060' and <= '\u206F' or '\uFEFF')).ToArray())
                .Split(':')[0].TrimEnd('.', ' ');
            if (plain.Equals(".git", StringComparison.OrdinalIgnoreCase) || plain.Equals("git~1", StringComparison.OrdinalIgnoreCase) || plain.Length == 0)
                return "Its path leads into a Git folder.";
        }
        return null;
    }

    // The name is a folder below .git/modules.
    public static string? NameProblem(string name) =>
        name.Length == 0 || name.Any(char.IsControl) || name.Contains('\uFFFD') || name.Contains('\\') || name.Contains(':')
            || name.Split('/').Any(part => part.TrimEnd('.', ' ').Length == 0)
            ? "Its name in .gitmodules would lead out of the folder where Git keeps submodules." : null;

    // The full address for one that starts with "./" or "../", which counts from the address of the repository around it,
    // as Git reads it. Null when it cannot, or when it leads to another server than that one.
    public static string? Resolve(string address, string from)
    {
        if (!IsRelative(address)) return address;
        var start = from.TrimEnd('/');
        var colon = false;
        while (IsRelative(address))
        {
            if (address.StartsWith("./", StringComparison.Ordinal))
            {
                address = address[2..];
                continue;
            }
            address = address[3..];
            var cut = start.LastIndexOf('/');
            if (cut < 0)
            {
                if (colon || (cut = start.LastIndexOf(':')) < 0) return null;
                colon = true;
            }
            start = start[..cut];
        }
        var resolved = $"{start}{(colon ? ":" : "/")}{address}".TrimEnd('/');
        return Server(from) is { } server && !resolved.StartsWith(server, StringComparison.Ordinal) ? null : resolved;

        static string? Server(string url)
        {
            var scheme = url.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) return url.IndexOf('/', scheme + 3) is var end and > 0 ? url[..(end + 1)] : url + "/";
            var host = url.IndexOf(':');
            return host > 0 && !url.AsSpan(0, host).Contains('/') ? url[..(host + 1)] : null;
        }
    }

    public static bool IsRelative(string address) =>
        address.StartsWith("./", StringComparison.Ordinal) || address.StartsWith("../", StringComparison.Ordinal);

    // What the clone form takes, without folders on this computer unless Git is set to allow them for submodules.
    public static string? AddressProblem(string address, bool allowLocal)
    {
        var parsed = RemoteAddress.Parse(address);
        if (parsed.Blocked != null) return parsed.Blocked;
        // Git hands the host to other programs, and an encoded line break can end up in a request for a password.
        if (address.Contains("://-", StringComparison.Ordinal) || address.Contains("@-", StringComparison.Ordinal)
            || address.Contains("%0a", StringComparison.OrdinalIgnoreCase) || address.Contains("%0d", StringComparison.OrdinalIgnoreCase))
            return "Its address cannot be used.";
        if (!CloneAddress.IsAllowed(address)) return "Its address has a user name, password or query in it. Sign in through Git or use SSH instead.";
        return parsed.Transport != RemoteTransport.Local || allowLocal ? null
            : "Its address is a folder on this computer. Git takes submodules from there only when protocol.file.allow is set to always.";
    }
}
