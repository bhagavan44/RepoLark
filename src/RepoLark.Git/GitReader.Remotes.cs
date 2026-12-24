using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitReader : IRemoteReader
{
    public Task<IReadOnlyList<GitRemote>> RemotesAsync(Repository trustedRoot, CancellationToken token) =>
        Task.Run(() =>
        {
            var root = ValidateRoot(trustedRoot);
            return RemoteConfig.ReadAsync(async arguments =>
            {
                var (code, output, _) = await ExecuteAsync(root, token, 16 * 1024 * 1024, arguments);
                return (output, code);
            });
        }, token);
}
