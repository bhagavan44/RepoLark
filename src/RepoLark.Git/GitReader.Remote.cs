using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitReader : IRemoteAddressReader
{
    public Task<string?> RemoteAddressAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run<string?>(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            string[] Lines(byte[] output) => Encoding.UTF8.GetString(output)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
            var names = Lines(await RunAsync(root, token, "remote"));
            // The line of the checked-out branch starts with "*".
            var followed = Lines(await RunAsync(root, token, "for-each-ref", "--format=%(HEAD)%(upstream:remotename)",
                "refs/heads")).FirstOrDefault(line => line.StartsWith('*'))?[1..];
            var name = names.FirstOrDefault(n => n == followed) ?? names.FirstOrDefault(n => n == "origin")
                ?? (names.Length == 1 ? names[0] : null);
            // Git applies the user's rewrites of addresses, so this is where it would really go.
            return name == null ? null
                : Lines(await RunAsync(root, token, "remote", "get-url", "--", name)).FirstOrDefault();
        }, token);
}
