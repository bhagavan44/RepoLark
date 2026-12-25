using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Reads remotes the way Git will use them, so rewriting rules such as url.<base>.insteadOf are followed.
internal static class RemoteConfig
{
    // Runs a Git command that reads the config, and gives its output and exit code.
    public delegate Task<(byte[] Output, int Exit)> Run(params string[] arguments);

    public static async Task<IReadOnlyList<GitRemote>> ReadAsync(Run run)
    {
        var names = Lines(await AnswerAsync(run, 0, "remote"));
        if (names.Length == 0) return [];
        var branch = Lines(await AnswerAsync(run, 1, "symbolic-ref", "--quiet", "HEAD")).FirstOrDefault();
        var followed = branch?.StartsWith("refs/heads/", StringComparison.Ordinal) == true
            ? Lines(await AnswerAsync(run, 1, "config", "--get", $"branch.{branch[11..]}.remote")).FirstOrDefault() : null;
        var chosen = GitRemote.DefaultOf(names, followed);
        var keys = await KeysAsync(run);
        var remotes = new List<GitRemote>();
        foreach (var name in names) remotes.Add(await ReadAsync(run, name, keys) with { IsDefault = name == chosen });
        return remotes;
    }

    public static async Task<GitRemote> ReadAsync(Run run, string name) => await ReadAsync(run, name, await KeysAsync(run));

    private static async Task<GitRemote> ReadAsync(Run run, string name, HashSet<string> keys)
    {
        async Task<string[]> AddressesAsync(params string[] push) =>
            Lines(await AnswerAsync(run, 0, ["remote", "get-url", .. push, "--all", "--", name]));
        // Without an address of its own, Git answers with the remote's name.
        var fetch = keys.Contains($"remote.{name}.url") ? await AddressesAsync() : [];
        var push = fetch.Length > 0 || keys.Contains($"remote.{name}.pushurl") ? await AddressesAsync("--push") : [];
        return new(name, fetch.Select(RemoteAddress.Parse).ToArray(), push.Select(RemoteAddress.Parse).ToArray())
        {
            UsesHelper = keys.Contains($"remote.{name}.vcs"), FetchMark = fetch.Length == 0 ? null : Mark(fetch[0])
        };
    }

    // An address can hold a password, so its mark is made with a key that never leaves this process.
    private static readonly byte[] MarkKey = RandomNumberGenerator.GetBytes(32);
    private static string Mark(string address) => Convert.ToHexString(HMACSHA256.HashData(MarkKey, Encoding.UTF8.GetBytes(address)));

    // The ref here that remembers a branch of the remote, such as refs/remotes/origin/main, by the remote's own rules.
    // Null when it keeps none.
    public static async Task<string?> TrackingAsync(Run run, string remote, string branch)
    {
        string? tracking = null;
        var source = "refs/heads/" + branch;
        foreach (var rule in Lines(await AnswerAsync(run, 1, "config", "--get-all", $"remote.{remote}.fetch")))
        {
            var sides = rule.TrimStart('+', '^').Split(':');
            var star = sides[0].IndexOf('*');
            var matches = star < 0 ? sides[0] == source
                : source.Length >= sides[0].Length - 1 && source.StartsWith(sides[0][..star], StringComparison.Ordinal)
                    && source.EndsWith(sides[0][(star + 1)..], StringComparison.Ordinal);
            if (!matches) continue;
            if (rule.StartsWith('^')) return null;
            // A mirror writes to local branches, which remember nothing.
            if (sides is not [_, var target] || !target.StartsWith("refs/remotes/", StringComparison.Ordinal)) continue;
            tracking ??= star < 0 ? target : target.Replace("*", source[star..^(sides[0].Length - star - 1)]);
        }
        return tracking;
    }

    // The addresses a push goes to, as Git uses them. They can hold a password, so they are never shown.
    public static async Task<(string? Fetch, string[] Push)> RawAsync(Run run, string name) =>
        (Lines(await AnswerAsync(run, 2, "remote", "get-url", "--", name)).FirstOrDefault(),
            Lines(await AnswerAsync(run, 0, "remote", "get-url", "--push", "--all", "--", name)));

    private static async Task<HashSet<string>> KeysAsync(Run run) =>
        Encoding.UTF8.GetString(await AnswerAsync(run, 1, "config", "-z", "--name-only", "--get-regexp", @"^remote\..*\.(url|pushurl|vcs)$"))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    // alsoAllowed is the exit code Git uses to say "there is none".
    private static async Task<byte[]> AnswerAsync(Run run, int alsoAllowed, params string[] arguments)
    {
        var (output, exit) = await run(arguments);
        // Git's message can quote an address, so it is left out.
        return exit == 0 || exit == alsoAllowed ? output : throw new GitException("Git command failed.", "Cannot read the remotes.") { ExitCode = exit };
    }

    private static string[] Lines(byte[] output) =>
        Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
}
