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
        async Task<IReadOnlyList<RemoteAddress>> AddressesAsync(params string[] push) =>
            Lines(await AnswerAsync(run, 0, ["remote", "get-url", .. push, "--all", "--", name])).Select(RemoteAddress.Parse).ToArray();
        // Without an address of its own, Git answers with the remote's name.
        var fetch = keys.Contains($"remote.{name}.url") ? await AddressesAsync() : [];
        var push = fetch.Count > 0 || keys.Contains($"remote.{name}.pushurl") ? await AddressesAsync("--push") : [];
        return new(name, fetch, push) { UsesHelper = keys.Contains($"remote.{name}.vcs") };
    }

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
