using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// The submodules of a repository, from its index, its last commit, .gitmodules and its config. Git runs inside one only
// when the user trusts it, and never in what is inside that one.
public sealed partial class GitReader : ISubmoduleReader
{
    // More than this many are not asked about their own state each time the list is read.
    internal const int SubmoduleReads = 20;
    private const int SubmoduleLimit = 1000;
    private const string Link = "160000";

    // The addresses as they are written, which can hold a password. They never leave this project.
    private sealed record SubmoduleEntry(Submodule Shown, string? Name, string? Listed, string? Configured, string? Update);

    // A plan with what carrying it out needs and nobody is shown.
    internal sealed record SubmoduleSteps(SubmodulePlan Plan, string? Name, string? Address, bool Local, string? Written, Repository? Folder);

    public Task<IReadOnlyList<Submodule>> SubmodulesAsync(Repository trustedRoot, SubmoduleAccess access, CancellationToken token) =>
        Task.Run<IReadOnlyList<Submodule>>(async () =>
        {
            var entries = await EntriesAsync(ValidateRoot(trustedRoot), access, token);
            var shown = new List<Submodule>();
            var reads = 0;
            foreach (var entry in entries)
            {
                var submodule = entry.Shown;
                if (submodule is { Refused: null, Place.Kind: SubmodulePlaceKind.Repository } && await access.Trusted(submodule.Path) is { } folder)
                {
                    submodule = submodule with { IsTrusted = true };
                    if (reads++ >= SubmoduleReads) submodule = submodule with { Unread = "Its changes were not looked for, as there are many submodules." };
                    else
                        try
                        {
                            submodule = submodule with { Work = await WorkAsync(ValidateRoot(folder), folder, submodule, token) };
                        }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
                        {
                            submodule = submodule with { Unread = ex is RepositoryRefusedException ? ex.Message : "Git cannot read its state. Open it to see why." };
                        }
                }
                shown.Add(submodule);
            }
            return shown;
        }, token);

    private async Task<SubmoduleWork> WorkAsync(string place, Repository folder, Submodule submodule, CancellationToken token)
    {
        await RequirePlaceAsync(folder, place, token);
        // Git would look inside the submodules of this one too, which is a decision of its own.
        var status = StatusParser.Parse(await RunAsync(place, token, "--no-optional-locks", "-c", "core.fsmonitor=false", "status",
            "--porcelain=v2", "--branch", "-z", "--untracked-files=all", "--ignore-submodules=dirty"), token);
        var work = new SubmoduleWork(status.Files.Count(file => file is { Untracked: false, Conflict: false }),
            status.Files.Count(file => file.Untracked), status.Files.Count(file => file.Conflict))
        {
            Operation = (await OperationAsync(place, token)).Operation
        };
        if (submodule.Recorded is not { } recorded || submodule.Place.Commit is not { } actual || recorded == actual
            || !await HasCommitAsync(place, recorded, token) || !await HasCommitAsync(place, actual, token)) return work;
        var counts = Encoding.ASCII.GetString(await RunAsync(place, token, "rev-list", "--left-right", "--count", $"{actual}...{recorded}", "--")).Trim().Split('\t');
        return work with { Ahead = int.Parse(counts[0], CultureInfo.InvariantCulture), Behind = int.Parse(counts[1], CultureInfo.InvariantCulture) };
    }

    private async Task<bool> HasCommitAsync(string root, string commit, CancellationToken token) =>
        (await ExecuteAsync(root, token, 4096, ["cat-file", "-e", commit + "^{commit}"])).Code == 0;

    private async Task<IReadOnlyList<SubmoduleEntry>> EntriesAsync(string root, SubmoduleAccess access, CancellationToken token)
    {
        var listed = Path.Combine(root, ".gitmodules");
        var linked = new FileInfo(listed).LinkTarget != null;
        // Paths of the index with every stage, and what of it differs from the last commit.
        var index = await RunLimitedAsync(root, token, 128 * 1024 * 1024, ["ls-files", "-s", "-z"]);
        if (!linked && !File.Exists(listed) && index.AsSpan().IndexOf("160000 "u8) < 0) return [];
        var links = new SortedDictionary<string, Submodule>(StringComparer.Ordinal);
        var paths = Encoding.UTF8.GetString(index).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in paths.Where(line => line.StartsWith(Link, StringComparison.Ordinal)))
        {
            var (id, stage, path) = (line.Split(' ')[1], line[line.IndexOf('\t') - 1], line[(line.IndexOf('\t') + 1)..]);
            links[path] = stage == '0' ? new(path) { Recorded = id, Committed = id }
                : (links.GetValueOrDefault(path) ?? new(path)) with { IsConflicted = true };
        }
        if ((await ExecuteAsync(root, token, 4096, ["rev-parse", "--quiet", "--verify", "HEAD^{commit}"])).Code == 0)
        {
            var changed = Encoding.UTF8.GetString(await RunAsync(root, token, "diff-index", "--cached", "--raw", "-z", "--no-abbrev",
                "--no-renames", "--no-ext-diff", "--ignore-submodules=none", "HEAD", "--")).Split('\0');
            for (var i = 0; i + 1 < changed.Length; i += 2)
            {
                if (changed[i].TrimStart(':').Split(' ') is not [var from, var to, var before, ..] || from != Link && to != Link) continue;
                var path = changed[i + 1];
                links[path] = (links.GetValueOrDefault(path) ?? new(path)) with { Committed = from == Link ? before : null };
            }
        }
        else
            foreach (var path in links.Keys.ToArray()) links[path] = links[path] with { Committed = null };

        // Git reads the one in the index when there is no file.
        var settings = linked ? [] : await SettingsAsync(root, token, File.Exists(listed) ? ["--file", ".gitmodules"] : ["--blob", ":.gitmodules"]);
        var own = await SettingsAsync(root, token);
        var start = settings.Count == 0 ? null : await AddressAsync(root, token);
        var names = settings.Select(entry => entry.Name).Distinct().ToArray();
        var entries = new List<SubmoduleEntry>();
        string? Value(string name, string key) => settings.LastOrDefault(entry => entry.Name == name && entry.Key == key).Value;
        string? Own(string name, string key) => own.LastOrDefault(entry => entry.Name == name && entry.Key == key).Value;
        foreach (var path in links.Keys.Concat(names.Select(name => Value(name, "path")).OfType<string>()).Distinct().Order(StringComparer.Ordinal).Take(SubmoduleLimit))
        {
            var submodule = links.GetValueOrDefault(path) ?? new(path);
            var called = names.Where(name => Value(name, "path") == path).ToArray();
            if (called.Length == 0)
            {
                entries.Add(new(submodule with { Place = access.Look(path), Refused = SubmoduleRules.PathProblem(path) }, null, null, null, null));
                continue;
            }
            var name = called[0];
            var url = Value(name, "url");
            var address = string.IsNullOrEmpty(url) ? null : SubmoduleRules.Resolve(url, start!);
            var configured = Own(name, "url") is { Length: > 0 } set ? SubmoduleRules.Resolve(set, start!) ?? set : null;
            var problem = SubmoduleRules.PathProblem(path) ?? SubmoduleRules.NameProblem(name)
                ?? (called.Length > 1 || new[] { "path", "url" }.Any(key => settings.Count(entry => entry.Name == name && entry.Key == key) > 1)
                    ? ".gitmodules has it more than once." : null)
                ?? (names.Any(other => other != name && (other.Equals(name, StringComparison.OrdinalIgnoreCase)
                    || other.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase) || name.StartsWith(other + "/", StringComparison.OrdinalIgnoreCase)))
                    ? "Its name in .gitmodules overlaps with the name of another one." : null)
                ?? (settings.Concat(own).Any(entry => entry.Name == name && entry.Key == "update" && entry.Value?.TrimStart().StartsWith('!') == true)
                    ? "It is set to run a command of its own when it is updated. RepoLark never runs that." : null)
                ?? (url?.Length > 0 && address == null ? "Its relative address leads away from the server of this repository." : null);
            entries.Add(new(submodule with
            {
                IsListed = true, Refused = problem, Place = access.Look(path),
                Source = address == null ? null : RemoteAddress.Parse(address)
            }, name, address, configured, Own(name, "update") ?? Value(name, "update")));
        }
        var clashes = Clashes(entries.Select(entry => entry.Shown.Path), paths.Select(line => line[(line.IndexOf('\t') + 1)..]));
        return entries.Select(entry =>
        {
            var problem = entry.Shown.Refused ?? (linked ? ".gitmodules is a link, which Git does not follow." : null)
                ?? (clashes.Any(clash => clash.Equals(entry.Shown.Path, StringComparison.OrdinalIgnoreCase)
                    || entry.Shown.Path.StartsWith(clash + "/", StringComparison.OrdinalIgnoreCase))
                    ? "Another path differs from its path only in capital letters, so on some systems both are the same place." : null)
                ?? entry.Shown.Place.Problem;
            return entry with { Shown = entry.Shown with { Refused = problem } };
        }).ToArray();
    }

    // Every part of a submodule's path that something else has too, written with other capital letters.
    private static HashSet<string> Clashes(IEnumerable<string> submodules, IEnumerable<string> tracked)
    {
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var clashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in submodules)
            foreach (var end in Ends(path))
                if (!parts.TryAdd(path[..end], path[..end]) && parts[path[..end]] != path[..end]) clashes.Add(path[..end]);
        var known = parts.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var path in tracked)
            foreach (var end in Ends(path))
                if (!known.TryGetValue(path.AsSpan(0, end), out var part)) break;
                else if (!path.AsSpan(0, end).SequenceEqual(part)) clashes.Add(part);
        return clashes;

        static IEnumerable<int> Ends(string path)
        {
            for (var at = path.IndexOf('/'); at > 0; at = path.IndexOf('/', at + 1)) yield return at;
            yield return path.Length;
        }
    }

    // "submodule.<name>.<key>" and its value. A name can have dots in it.
    private async Task<List<(string Name, string Key, string? Value)>> SettingsAsync(string root, CancellationToken token, params string[] from)
    {
        var (code, output, _) = await ExecuteAsync(root, token, 4 * 1024 * 1024, ["config", .. from, "-z", "--get-regexp", @"^submodule\."]);
        // It has none, or is not there at all.
        if (code != 0) return [];
        var entries = new List<(string, string, string?)>();
        foreach (var entry in Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = entry.IndexOf('\n');
            var key = line < 0 ? entry : entry[..line];
            var (first, last) = (key.IndexOf('.'), key.LastIndexOf('.'));
            if (last > first) entries.Add((key[(first + 1)..last], key[(last + 1)..], line < 0 ? null : entry[(line + 1)..]));
        }
        return entries;
    }

    // What a relative address counts from: the remote of the current branch, or the folder itself without one.
    private async Task<string> AddressAsync(string root, CancellationToken token)
    {
        async Task<string?> OneAsync(params string[] arguments) =>
            await ExecuteAsync(root, token, 64 * 1024, arguments) is (0, var output, _) ? Encoding.UTF8.GetString(output).TrimEnd('\r', '\n') : null;
        var branch = await OneAsync("symbolic-ref", "--quiet", "HEAD");
        var followed = branch?.StartsWith("refs/heads/", StringComparison.Ordinal) == true ? await OneAsync("config", "--get", $"branch.{branch[11..]}.remote") : null;
        var remotes = (await OneAsync("remote") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(name => name.TrimEnd('\r')).ToArray();
        var from = GitRemote.DefaultOf(remotes, followed) is { } remote && await OneAsync("config", "--get", $"remote.{remote}.url") is { Length: > 0 } url
            ? url : root;
        // A folder on Windows can be written with "\", which Git counts as a separator there too.
        return Path.IsPathFullyQualified(from) && OperatingSystem.IsWindows() ? from.Replace('\\', '/') : from;
    }

    public async Task<IReadOnlyList<SubmodulePlan>> PreviewSubmodulesAsync(Repository trustedRoot, IReadOnlyList<string> paths,
        SubmoduleAccess access, CancellationToken token) =>
        (await PlanSubmodulesAsync(trustedRoot, paths, access, token)).Select(steps => steps.Plan).ToArray();

    internal Task<IReadOnlyList<SubmoduleSteps>> PlanSubmodulesAsync(Repository trustedRoot, IReadOnlyList<string> paths,
        SubmoduleAccess access, CancellationToken token) =>
        Task.Run<IReadOnlyList<SubmoduleSteps>>(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var entries = await EntriesAsync(root, access, token);
            var local = await ExecuteAsync(root, token, 4096, ["config", "--get", "protocol.file.allow"]) is (0, var allow, _)
                && Encoding.UTF8.GetString(allow).Trim().Equals("always", StringComparison.OrdinalIgnoreCase);
            var plans = new List<SubmoduleSteps>();
            foreach (var path in paths)
                plans.Add(entries.FirstOrDefault(entry => entry.Shown.Path == path) is { } entry
                    ? await PlanAsync(root, entry, access, local, token)
                    : new(new(new Submodule(path)) { Blocked = "It is not a submodule of this repository any more." }, null, null, false, null, null));
            return plans;
        }, token);

    private async Task<SubmoduleSteps> PlanAsync(string root, SubmoduleEntry entry, SubmoduleAccess access, bool local, CancellationToken token)
    {
        var submodule = entry.Shown;
        var plan = new SubmodulePlan(submodule)
        {
            Listed = submodule.Source,
            Configured = entry.Configured is { } set ? RemoteAddress.Parse(set) : null,
            IsNew = submodule.Place.Kind is SubmodulePlaceKind.Missing or SubmodulePlaceKind.Empty,
            OtherWay = entry.Update?.Trim().ToLowerInvariant() is "merge" or "rebase" or "none" ? entry.Update.Trim().ToLowerInvariant() : null
        };
        var parts = new List<string?> { submodule.ToString(), entry.Name, entry.Listed, entry.Configured, entry.Update };
        SubmoduleSteps Result(SubmodulePlan made, string? address = null, string? written = null, Repository? folder = null)
        {
            parts.AddRange([address, written, made.Blocked, made.Stranded?.Tip.Id]);
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', parts.Select(part => part == null ? "-" : "+" + part)))));
            return new(made with { Key = key, IsPlain = made.Contacts != null && address?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true
                || made.Contacts?.Transport == RemoteTransport.Git }, entry.Name, address, local, written, folder);
        }

        var blocked = submodule.IsConflicted ? "It has a conflict in this repository. Choose which commit to keep first."
            : submodule.Refused ?? (submodule.Recorded == null ? "The index of this repository records no commit for it."
            : submodule.Recorded.All(c => c == '0') ? "The index of this repository records no commit for it."
            : submodule.Place.Kind == SubmodulePlaceKind.Files ? "There are files in its folder, but no repository. Move them out first." : null);
        if (blocked != null) return Result(plan with { Blocked = blocked });

        if (plan.IsNew)
        {
            // Git clones from what its config says, and from .gitmodules when that says nothing.
            var written = entry.Configured ?? entry.Listed;
            blocked = entry.Name == null ? "It has no entry in .gitmodules, so nothing says where it comes from."
                : written == null ? "It has no address in .gitmodules." : SubmoduleRules.AddressProblem(written, allowLocal: true) ?? await StoredAsync(root, entry.Name, token);
            if (blocked != null) return Result(plan with { Blocked = blocked }, null, written);
            var used = await RewrittenAsync(written!, token);
            var contacts = RemoteAddress.Parse(used);
            return Result(plan with { Contacts = contacts, Blocked = SubmoduleRules.AddressProblem(used, local), Differs = Differ(entry.Configured, entry.Listed) }, used, written);
        }

        if (submodule.IsAtRecorded) return Result(plan with { Blocked = "It is at the recorded commit already." });
        if (await access.Trusted(submodule.Path) is not { } folder)
            return Result(plan with { Blocked = "RepoLark cannot tell whether it has changes, as Git does not run there before you trust it. Open it first." });
        var place = ValidateRoot(folder);
        submodule = submodule with { IsTrusted = true, Work = await WorkAsync(place, folder, submodule, token) };
        parts.Add(submodule.ToString());
        plan = plan with { Submodule = submodule };
        var (remote, address) = await RemoteOfAsync(place, token);
        plan = plan with { Remote = remote, Differs = Differ(entry.Configured, entry.Listed) || Differ(entry.Configured ?? entry.Listed, address) };
        if (await BusyAsync(place, submodule.Work, token) is { } busy) return Result(plan with { Blocked = busy }, address);
        if (submodule.Place.Commit is not { } head) return Result(plan with { Blocked = "It has no commit checked out. Open it to see why." }, address);
        plan = plan with { Stranded = await StrandedAsync(place, new(place) { Head = head, Branch = submodule.Place.Branch }, token) };
        if (await HasCommitAsync(place, submodule.Recorded!, token))
            return Result(plan with { Blocked = await InTheWayAsync(place, head, submodule.Recorded!, token) }, address, null, folder);
        blocked = remote == null ? "It does not have the recorded commit, and has no remote to fetch it from."
            : (remote.Blocked ?? SubmoduleRules.AddressProblem(address!, local)) is { } wrong ? $"It does not have the recorded commit, and cannot be fetched here. {wrong}" : null;
        return Result(plan with { Contacts = remote, Blocked = blocked }, address, null, folder);
    }

    private static bool Differ(string? one, string? other)
    {
        return one != null && other != null && Plain(one) != Plain(other);

        static string Plain(string address)
        {
            address = address.TrimEnd('/');
            return address.EndsWith(".git", StringComparison.Ordinal) ? address[..^4] : address;
        }
    }

    // Changes, or something unfinished. A checkout has to find the files as they are in the commit.
    private async Task<string?> BusyAsync(string place, SubmoduleWork work, CancellationToken token)
    {
        if (OperationRules.Blocked(work.Operation, work.Conflicted > 0) is { } reason) return $"Something is unfinished in it. {reason}";
        async Task<string> PlaceAsync(string name) => Path.GetFullPath(await ValueAsync(place, token, "rev-parse", "--git-path", name) ?? throw new InvalidDataException(), place);
        if (File.Exists(await PlaceAsync("BISECT_LOG"))) return "Something is unfinished in it. Finish the bisect first.";
        if (File.Exists(await PlaceAsync("index.lock"))) return "Git is working in it, or was stopped there (index.lock). Wait for it, or look into it first.";
        if (work.Changed > 0)
            return $"It has {(work.Changed == 1 ? "1 changed file that is" : $"{work.Changed:N0} changed files that are")} in no commit. Open it, and commit, stash or discard them first.";
        return (await MarkedAsync(place, token)).Hidden;
    }

    // The same look once more, right before a checkout.
    internal Task<string?> StandingAsync(Repository folder, Submodule reviewed, SubmoduleAccess access, CancellationToken token) =>
        Task.Run<string?>(async () =>
        {
            var place = ValidateRoot(folder);
            var work = await WorkAsync(place, folder, reviewed, token);
            var now = access.Look(reviewed.Path);
            return now != reviewed.Place ? "Something else was checked out in it meanwhile. Review it again."
                : await BusyAsync(place, work, token) ?? await InTheWayAsync(place, now.Commit!, reviewed.Recorded!, token);
        }, token);

    // Files of the user's own, also ignored ones, where the other commit has a file.
    internal async Task<string?> InTheWayAsync(string place, string head, string commit, CancellationToken token)
    {
        var added = Encoding.UTF8.GetString(await RunAsync(place, token, "diff-tree", "-r", "-z", "--name-only", "--no-renames", "--no-ext-diff",
            "--diff-filter=A", head, commit, "--")).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var found = added.Where(path => File.Exists(Path.Combine(place, path)) || new FileInfo(Path.Combine(place, path)).LinkTarget != null).ToArray();
        return found.Length == 0 ? null : $"The recorded commit has files where it has ones that are in no commit: {MergeRules.Names(found)}. Move them first.";
    }

    // The remote that an update asks: the one the branch follows, else origin, else the only one.
    private async Task<(RemoteAddress? Remote, string? Address)> RemoteOfAsync(string place, CancellationToken token)
    {
        RemoteConfig.Run run = async arguments =>
        {
            var (code, output, _) = await ExecuteAsync(place, token, 4 * 1024 * 1024, arguments);
            return (output, code);
        };
        var chosen = (await RemoteConfig.ReadAsync(run)).FirstOrDefault(remote => remote.IsDefault);
        if (chosen == null || chosen.FetchUrls.Count == 0) return (null, null);
        return chosen.Blocked is { } reason ? (chosen.FetchUrls[0] with { Blocked = reason }, null)
            : (chosen.FetchUrls[0], (await RemoteConfig.RawAsync(run, chosen.Name)).Fetch);
    }

    // The address after the user's own rewriting rules, as a clone sees it: outside every repository.
    private async Task<string> RewrittenAsync(string address, CancellationToken token)
    {
        var directory = Directory.CreateTempSubdirectory("RepoLark-probe-");
        try { return Encoding.UTF8.GetString(await RunAsync(directory.FullName, token, "ls-remote", "--get-url", "--", address)).TrimEnd('\r', '\n'); }
        finally { directory.Delete(); }
    }

    internal async Task<string> GitFolderAsync(string root, CancellationToken token) =>
        Path.GetFullPath(await ValueAsync(root, token, "rev-parse", "--absolute-git-dir") ?? throw new InvalidDataException());

    // Where Git keeps the submodule's repository. Null when nothing is there or on the way that must not be.
    internal async Task<string?> StoredAsync(string root, string name, CancellationToken token)
    {
        var folder = Path.Combine(await GitFolderAsync(root, token), "modules");
        var parts = name.Split('/');
        for (var i = 0; i <= parts.Length; i++)
        {
            if (new DirectoryInfo(folder).LinkTarget != null) return $"{folder} is a link, which can lead anywhere.";
            if (i == parts.Length) break;
            if (i > 0 && File.Exists(Path.Combine(folder, "HEAD"))) return "Its name in .gitmodules leads into the repository of another submodule.";
            folder = Path.Combine(folder, parts[i]);
        }
        return Path.Exists(folder)
            ? $"Git still has an earlier copy of it in {folder}, which RepoLark does not take over. Run git submodule update --init for it in a terminal." : null;
    }
}
