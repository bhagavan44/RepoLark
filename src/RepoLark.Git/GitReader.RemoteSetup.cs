using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Everything that a change to one remote would touch.
public sealed partial class GitReader : IRemoteSetupReader
{
    private const string RemoteSettings = @"^(remote\.|extensions\.partialclone$|branch\..*\.(remote|merge|pushremote)$)";

    public Task<RemoteSetup?> RemoteSetupAsync(Repository trustedRoot, string name, CancellationToken token) =>
        Task.Run<RemoteSetup?>(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            // Git's message can quote an address, so it is left out.
            async Task<string> Answer(int alsoAllowed, params string[] arguments)
            {
                var (code, output, _) = await ExecuteAsync(root, token, 16 * 1024 * 1024, arguments);
                return code == 0 || code == alsoAllowed ? Encoding.UTF8.GetString(output)
                    : throw new GitException("Git command failed.", "Cannot read the remote.") { ExitCode = code };
            }
            async Task<string[]> Lines(int alsoAllowed, params string[] arguments) => (await Answer(alsoAllowed, arguments))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
            async Task<(string Key, string Value)[]> Settings(params string[] from) =>
                (await Answer(1, ["config", .. from, "-z", "--get-regexp", RemoteSettings]))
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(entry => entry.Split('\n', 2))
                .Select(parts => (parts[0], parts.Length == 2 ? parts[1] : "true")).ToArray();

            var names = await Lines(0, "remote");
            if (!names.Contains(name)) return null;
            // The repository's own file, and then everything that applies, with what other files add to it.
            var own = await Settings("--local", "--no-includes");
            var all = await Settings();
            var outside = all.ToList();
            foreach (var setting in own) outside.Remove(setting);

            var section = $"remote.{name}.";
            string? Variable(string key, string remote) =>
                key.StartsWith($"remote.{remote}.", StringComparison.Ordinal) && key[(remote.Length + 8)..] is var rest && !rest.Contains('.')
                    ? rest : null;
            string[] Values(string variable) => own.Where(s => s.Key == section + variable).Select(s => s.Value).ToArray();
            bool IsOn(string variable) => all.Any(s => s.Key == section + variable && s.Value is not ("false" or "no" or "off" or "0" or ""));
            // The last one wins, as for Git.
            string? Last(string key) => all.LastOrDefault(s => s.Key == key).Value;

            var place = $"refs/remotes/{name}/";
            var rules = Values("fetch").Select(rule => rule.TrimStart('+').Split(':')).ToArray();
            var usual = rules.All(sides => sides is [var from, var to] && !from.StartsWith('^') && to.StartsWith(place, StringComparison.Ordinal));
            var refs = (await Lines(0, "for-each-ref", "--format=%(refname)%00%(objectname)%00%(symref)", "refs/remotes/" + name))
                .Select(line => line.Split('\0')).Where(f => f is [_, _, _] && f[0].StartsWith(place, StringComparison.Ordinal)).ToArray();
            bool Kept(string reference) => usual && rules.Any(sides => Matches(sides[1], reference));
            var branches = refs.Where(f => f[2].Length == 0).ToArray();
            var deleted = branches.Where(f => Kept(f[0])).ToArray();

            var shares = names.FirstOrDefault(other => other != name && all.Any(s => Variable(s.Key, other) == "fetch"
                && s.Value.Split(':') is [_, var to] && to.Split('*')[0] is var start
                && (start.StartsWith(place, StringComparison.Ordinal) || place.StartsWith(start, StringComparison.Ordinal))));

            // A branch without a commit has no ref, and can follow the remote all the same.
            var heads = (await Lines(0, "for-each-ref", "--format=%(refname)", "refs/heads"))
                .Concat(await Lines(1, "symbolic-ref", "--quiet", "HEAD"))
                .Where(head => head.StartsWith("refs/heads/", StringComparison.Ordinal)).Select(head => head[11..]).Distinct().ToArray();
            var last = all.GroupBy(s => s.Key).ToDictionary(group => group.Key, group => group.Last().Value);
            string[] Naming(string variable) =>
                heads.Where(head => last.GetValueOrDefault($"branch.{head}.{variable}") == name).ToArray();
            var followers = Naming("remote");

            var (count, tips) = deleted.Length == 0 ? (0, []) : await OnlyHereAsync(root, deleted, rules.Select(sides => sides[1]).ToArray(), token);
            var remote = await RemoteConfig.ReadAsync(async arguments =>
            {
                var (code, output, _) = await ExecuteAsync(root, token, 16 * 1024 * 1024, arguments);
                return (output, code);
            }, name);

            var (urls, pushUrls) = (Values("url"), Values("pushurl"));
            static string? Editable(string[] stored) => stored is [var only] && RemoteAddresses.Check(only) == null ? only : null;
            var facts = names.Select(n => "remote " + n).Concat(own.Select(s => $"own {s.Key}\n{s.Value}")).Concat(all.Select(s => $"all {s.Key}\n{s.Value}"))
                // Newer Git makes an alias such as origin/HEAD by itself when it fetches.
                .Concat(branches.Select(f => "ref " + string.Join('\n', f))).Concat(followers.Select(f => "follower " + f))
                // Rewriting rules, and other branches that have the commits, are not among the settings above.
                .Concat(remote.FetchUrls.Concat(remote.PushUrls).Select(u => $"address {u.Display}")).Append($"only here {count}");
            return new RemoteSetup(name, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', facts)))), remote)
            {
                Stored = urls.Select(RemoteAddress.Parse).ToArray(), StoredPush = pushUrls.Select(RemoteAddress.Parse).ToArray(),
                Address = Editable(urls), PushAddress = Editable(pushUrls),
                Branches = deleted.Select(f => f[0][place.Length..]).ToArray(),
                Others = branches.Except(deleted).Select(f => f[0][place.Length..]).ToArray(),
                Followers = followers, Pushers = Naming("pushremote"),
                PushDefault = Last("remote.pushdefault") == name,
                PushDefaultOutside = outside.Any(s => s.Key == "remote.pushdefault" && s.Value == name),
                OnlyHere = count,
                OnlyHereBranches = deleted.Where(f => tips.Contains(f[1])).Select(f => f[0][place.Length..]).ToArray(),
                IsOwn = own.Any(s => Variable(s.Key, name) != null),
                Outside = outside.Where(s => Variable(s.Key, name) != null
                    || s.Value == name && s.Key.StartsWith("branch.", StringComparison.Ordinal)).Select(s => s.Key).Distinct().ToArray(),
                Mirror = IsOn("mirror") || rules.Any(sides => sides is [_, var to] && !to.StartsWith("refs/remotes/", StringComparison.Ordinal)),
                // Without any rule, Git would leave behind what is remembered from it.
                OwnRules = !usual || rules.Length == 0 && branches.Length > 0, Shares = shares,
                Supplies = IsOn("promisor") || Last("extensions.partialclone") == name
            };
        }, token);

    private static bool Matches(string rule, string reference)
    {
        var star = rule.IndexOf('*');
        return star < 0 ? rule == reference : reference.Length >= rule.Length - 1
            && reference.StartsWith(rule[..star], StringComparison.Ordinal) && reference.EndsWith(rule[(star + 1)..], StringComparison.Ordinal);
    }

    // How many commits only these refs lead to, and the latest of them. The places are where the refs are kept.
    private async Task<(int Count, HashSet<string> Latest)> OnlyHereAsync(string root, string[][] refs, string[] places, CancellationToken token)
    {
        string[] range =
        [
            // A place without a star would be read as a folder.
            .. places.Where(place => place.Contains('*')).Select(place => "--glob=" + place),
            .. places.Where(place => refs.Any(f => f[0] == place)),
            "--not", .. places.Select(place => "--exclude=" + place),
            // What RepoLark keeps for itself is on no branch or tag.
            "--exclude=refs/repolark/*", "--all"
        ];
        var count = int.Parse(Encoding.ASCII.GetString(await RunAsync(root, token, ["rev-list", "--count", .. range])).Trim(),
            CultureInfo.InvariantCulture);
        if (count == 0) return (0, []);
        var latest = Encoding.ASCII.GetString(await RunAsync(root, token, ["rev-list", "--max-count=1000", .. range]));
        return (count, latest.Split('\n').Select(line => line.TrimEnd('\r')).ToHashSet(StringComparer.Ordinal));
    }
}
