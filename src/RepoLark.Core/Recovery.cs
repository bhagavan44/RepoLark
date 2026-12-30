using System.Globalization;

namespace RepoLark.Core;

// What still keeps a commit in the repository.
public enum CommitKeeper
{
    // Git could not tell.
    Unknown,
    // A branch, tag, remote branch, stash or checked-out commit leads to it.
    Ref,
    // Nothing but a recovery ref of RepoLark's own leads to it.
    Recovery,
    // Only the log names it, so Git deletes it some time after the entry expires.
    LogOnly,
    // Git has deleted it, or it was never in this clone. It cannot be recovered here.
    Gone
}

// Why a log has nothing to show. Read means that it was read, and the page has its entries.
public enum RefLogState
{
    Read,
    // There is no log, and Git is set not to keep any.
    Off,
    // There is no log, although Git would write one.
    None,
    // The log is there, but every entry has expired or was removed.
    Empty,
    // The repository keeps its logs in a format that RepoLark does not read.
    Unsupported
}

// Where HEAD or a branch was. Commit is the full ID, and Details is null when the commit is gone. Recorded is what Git
// wrote down, without user names, passwords or tokens. It is for the screen only: never save or log it.
public sealed record RefLogEntry(string Commit, DateTimeOffset? When, string Recorded, CommitKeeper Keeper)
{
    public Commit? Details { get; init; }
}

// Where the next page starts, and the commit of the entry just before it, to notice that the log was rewritten.
public sealed record RefLogCursor(long Offset, string Commit);

// Newest first. Next is null at the end.
public sealed record RefLogPage(RefLogState State, IReadOnlyList<RefLogEntry> Entries, RefLogCursor? Next = null)
{
    public const int Size = 100;
    // The commit HEAD is at, which entries are compared with. Null when there is none yet.
    public Commit? Head { get; init; }
}

// The write that a recovery ref was made for. Other is one that this version does not know.
public enum RecoveryKind { Other, Amend, Reset, Rebase, Replace, Worktree, Submodule, Branch }

// A private ref that keeps one commit. When is null for those that do not record it.
public sealed record RecoveryRef(string Name, string Commit, RecoveryKind Kind, DateTimeOffset? When);

// Details is null when the commit is gone.
public sealed record KeptCommit(RecoveryRef Ref, CommitKeeper Keeper)
{
    public Commit? Details { get; init; }
}

public static class RecoveryRefs
{
    // Outside refs/heads, refs/tags and refs/remotes, so nothing lists, pushes or fetches them.
    public const string Folder = "refs/repolark/recovery/";
    // The commits that Replace commits took off a remote, each under its own ID.
    public const string Replaced = "refs/repolark/replaced/";
    private const string Time = "yyyyMMdd'T'HHmmssfff'Z'";

    // refs/repolark/recovery/20261225T101500123Z-1a2b3c4d-amend
    public static string Name(RecoveryKind kind, string commit, DateTimeOffset now)
    {
        if (kind is not (RecoveryKind.Amend or RecoveryKind.Reset or RecoveryKind.Rebase or RecoveryKind.Worktree
            or RecoveryKind.Submodule or RecoveryKind.Branch))
            throw new ArgumentOutOfRangeException(nameof(kind));
        return $"{Folder}{now.UtcDateTime.ToString(Time, CultureInfo.InvariantCulture)}-{commit[..8]}-{kind.ToString().ToLowerInvariant()}";
    }

    // Null for a ref that is not one of these.
    public static RecoveryRef? Read(string name, string commit)
    {
        if (name.StartsWith(Replaced, StringComparison.Ordinal)) return new(name, commit, RecoveryKind.Replace, null);
        if (!name.StartsWith(Folder, StringComparison.Ordinal)) return null;
        var parts = name[Folder.Length..].Split('-', 3);
        var when = DateTimeOffset.TryParseExact(parts[0], Time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time : (DateTimeOffset?)null;
        var kind = parts is [_, _, var last] ? last switch
        {
            "amend" => RecoveryKind.Amend,
            "reset" => RecoveryKind.Reset,
            "rebase" => RecoveryKind.Rebase,
            "worktree" => RecoveryKind.Worktree,
            "submodule" => RecoveryKind.Submodule,
            "branch" => RecoveryKind.Branch,
            _ => RecoveryKind.Other
        } : RecoveryKind.Other;
        return new(name, commit, kind, when);
    }
}

// The old commit could not be kept for certain. What was going to replace it must not go on. Detail is what Git said.
public sealed class RecoveryException(string message, string detail = "") : GitException(message, detail);

public interface IRecoveryReader
{
    // Reads one page of the log of HEAD, which each working tree has for itself, or of a local branch by its full
    // name. A null cursor starts at the newest entry. Changes nothing and contacts nothing. Throws RefusedException
    // when the log was rewritten since the page before.
    Task<RefLogPage> LogAsync(Repository trustedRoot, string reference, RefLogCursor? from, CancellationToken token);
    // Every recovery ref, the newest first.
    Task<IReadOnlyList<KeptCommit>> KeptAsync(Repository trustedRoot, CancellationToken token);
}

public interface IRecoveryKeeper
{
    // Keeps a commit the user reviewed, before a write that would leave it without a branch. Call it under the same
    // write lease, right before that write. Returns only once the new ref was read back, and otherwise throws
    // RecoveryException. Never replaces a ref.
    Task<RecoveryRef> KeepAsync(Repository trustedRoot, string commit, RecoveryKind kind, CancellationToken token);
    // Removes one recovery ref, only while it still holds that commit.
    Task RemoveKeptAsync(Repository trustedRoot, RecoveryRef kept, CancellationToken token);
}
