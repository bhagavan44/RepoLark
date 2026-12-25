using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// The settings of remotes. Git renames and removes one in several steps, so once it has started it is not stopped, and
// the repository is read afterwards to say what it did.
public sealed partial class GitWriter : IRemoteEditor
{
    public async Task<RemoteChanged> AddRemoteAsync(Repository trustedRoot, string name, string address, CancellationToken token)
    {
        address = Allowed(address);
        if (RemoteNames.Check(name, await RemoteNamesAsync(trustedRoot, token)) is { } reason) throw new RefusedException(reason);
        var detail = await StepsAsync(trustedRoot, token, "remote", "add", "--", name, address);
        var after = await SetupAsync(trustedRoot, name);
        if (after == null) throw NothingDone(detail);
        if (after.Address != address || after.Remote.FetchUrls.Count == 0)
            throw new RemotePartlyException($"Git stopped part way. {name} is there now, but not set up in full. Remove it before you add it again.", detail ?? "");
        // Without branches of an earlier remote of that name, and settings that wait for one, removing it leaves nothing changed.
        return new(after, detail)
        {
            CanUndo = after is { Branches.Count: 0, Others.Count: 0, Followers.Count: 0, Pushers.Count: 0, PushDefault: false, Blocked: null }
        };
    }

    public async Task<RemoteChanged> RenameRemoteAsync(Repository trustedRoot, RemoteSetup reviewed, string name, CancellationToken token)
    {
        var (now, old) = (await ReviewedAsync(trustedRoot, reviewed, token), reviewed.Name);
        if (now.Blocked is { } blocked) throw new RefusedException($"{old} cannot be renamed. {blocked}");
        if (RemoteNames.Check(name, await RemoteNamesAsync(trustedRoot, token)) is { } reason) throw new RefusedException(reason);
        // Git would stop half way at one it cannot write over.
        if (await LineAsync(trustedRoot, token, "for-each-ref", "--count=1", "refs/remotes/" + name) != null)
            throw new RefusedException($"Branches of an earlier remote named {name} are still here. Choose another name.");
        var waiting = Encoding.UTF8.GetString(await OutputAsync(trustedRoot, token, "config", "-z", "--list")).Split('\0')
            .Any(entry => entry.EndsWith("\n" + name, StringComparison.Ordinal) && (entry.StartsWith("branch.", StringComparison.Ordinal)
                || entry.StartsWith("remote.pushdefault\n", StringComparison.Ordinal)));

        var detail = await StepsAsync(trustedRoot, token, "remote", "rename", "--", old, name);
        var after = await SetupAsync(trustedRoot, name);
        var here = now.Branches.Concat(now.Others).ToHashSet(StringComparer.Ordinal);
        if (after is { OwnRules: true, Branches.Count: 0, Others.Count: 0 } && here.Count > 0 && !waiting)
        {
            // Newer Git moves all branches or none. Then only the remote itself has the new name, and what it fetches
            // into and what follows it have the old one, so giving it back restores everything.
            await StepsAsync(trustedRoot, CancellationToken.None, "remote", "rename", "--", name, old);
            after = await SetupAsync(trustedRoot, name);
        }
        if (after == null)
        {
            if ((await SetupAsync(trustedRoot, old))?.Fingerprint == now.Fingerprint) throw NothingDone(detail);
            throw new RemotePartlyException($"Git stopped part way. {old} still has its name, but not all of its settings. Check it before trying again.", detail ?? "");
        }
        var missing = here.Except(after.Branches.Concat(after.Others)).Count();
        var lost = now.Followers.Except(after.Followers).ToArray();
        if (missing > 0 || lost.Length > 0)
            throw new RemotePartlyException($"Git stopped part way. The remote is named {name} now"
                + (after.OwnRules ? $", but its fetch rules and the branches remembered from it still have the name {old}. Correct this in a terminal."
                    : missing > 0 ? $", but {missing:N0} of the {here.Count:N0} branches remembered from it {(missing == 1 ? "was" : "were")} not moved. Fetch {name} to bring them back." : ".")
                + (lost.Length > 0 ? $" No longer following it: {string.Join(", ", lost)}." : ""), detail ?? "");
        // Older Git leaves the push settings as they were.
        var left = now.Pushers.Except(after.Pushers).Select(branch => $"branch.{branch}.pushRemote")
            .Concat(now is { PushDefault: true, PushDefaultOutside: false } && !after.PushDefault ? ["remote.pushDefault"] : []).ToArray();
        return new(after, left.Length > 0 ? $"{string.Join(", ", left)} still names {old}." : detail)
        {
            CanUndo = !waiting && left.Length == 0 && detail == null && after.Blocked == null
        };
    }

    public async Task<RemoteChanged> ChangeAddressAsync(Repository trustedRoot, RemoteSetup reviewed, string address, bool push,
        CancellationToken token)
    {
        address = Allowed(address);
        var (now, name) = (await ReviewedAsync(trustedRoot, reviewed, token), reviewed.Name);
        if (now.AddressBlocked(push) is { } blocked) throw new RefusedException($"The address of {name} cannot be changed. {blocked}");
        var before = push ? now.PushAddress : now.Address;
        var detail = await StepsAsync(trustedRoot, token, ["remote", "set-url", .. push ? new[] { "--push" } : [], "--", name, address]);
        if (await SetupAsync(trustedRoot, name) is not { } after || (push ? after.PushAddress : after.Address) != address) throw NothingDone(detail);
        return new(after, detail) { CanUndo = before != null };
    }

    public async Task RemoveRemoteAsync(Repository trustedRoot, RemoteSetup reviewed, CancellationToken token)
    {
        var (now, name) = (await ReviewedAsync(trustedRoot, reviewed, token), reviewed.Name);
        if (now.Blocked is { } blocked) throw new RefusedException($"{name} cannot be removed. {blocked}");
        if (await StepsAsync(trustedRoot, token, "remote", "remove", "--", name) is not { } detail) return;
        // Git can fail over a setting that names the remote after the remote itself is gone.
        if (await SetupAsync(trustedRoot, name) is not { } after) return;
        if (after.Fingerprint == now.Fingerprint) throw NothingDone(detail);
        var (gone, lost) = (now.Branches.Except(after.Branches).Count(), now.Followers.Except(after.Followers).ToArray());
        throw new RemotePartlyException($"Git stopped part way. {name} is still there."
            + (gone > 0 ? $" {gone:N0} of the {now.Branches.Count:N0} branches remembered from it {(gone == 1 ? "is" : "are")} gone, until you fetch it." : "")
            + (lost.Length > 0 ? $" No longer following it: {string.Join(", ", lost)}." : ""), detail);
    }

    private static string Allowed(string address)
    {
        address = address.Trim();
        return RemoteAddresses.Check(address) is { } reason ? throw new RefusedException(reason) : address;
    }

    private static GitException NothingDone(string? detail) => new("Git could not do it. Nothing was changed.", detail ?? "");

    private async Task<string[]> RemoteNamesAsync(Repository repository, CancellationToken token) =>
        Encoding.UTF8.GetString(await OutputAsync(repository, token, "remote"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();

    private async Task<RemoteSetup> ReviewedAsync(Repository repository, RemoteSetup reviewed, CancellationToken token)
    {
        var now = await new GitReader(Executable).RemoteSetupAsync(repository, reviewed.Name, token)
            ?? throw new RefusedException($"There is no remote named {reviewed.Name} any more. Nothing was changed.");
        return now.Fingerprint == reviewed.Fingerprint ? now
            : throw new RefusedException($"{reviewed.Name} changed since you reviewed it, so nothing was changed. Close this and look again.");
    }

    private Task<RemoteSetup?> SetupAsync(Repository repository, string name) =>
        new GitReader(Executable).RemoteSetupAsync(repository, name, CancellationToken.None);

    // Runs to its end once it has started. Returns null, or what Git said when it failed.
    private async Task<string?> StepsAsync(Repository repository, CancellationToken token, params string[] arguments)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await RunAsync(repository, [], CancellationToken.None, arguments);
            return null;
        }
        catch (GitException ex)
        {
            return ex.Detail;
        }
    }
}
