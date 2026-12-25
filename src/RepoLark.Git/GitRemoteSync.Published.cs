using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitRemoteSync : IPublishedBranchReader
{
    // It reads only, so it does not take the turn of a fetch or a pull.
    public Task<string?> PublishedTipAsync(Repository trustedRoot, PushRequest request, RemoteAddress address, bool interactive,
        CancellationToken token) => Task.Run(async () =>
    {
        trustedRoot.Verify?.Invoke();
        var root = trustedRoot.RootPath;
        if (!Path.IsPathFullyQualified(root) || !Path.Exists(Path.Combine(root, ".git")))
            throw new DirectoryNotFoundException("Select a Git working tree root.");
        await RequireTargetAsync(root, request, token);
        var index = request.Addresses.ToList().IndexOf(address);
        var places = await PlacesAsync(root, request.Remote, token);
        if (index < 0 || places.Length != request.Addresses.Count)
            throw new RefusedException($"The address of {request.Remote} changed since you reviewed it.");
        return await TipAsync(root, places[index], request.Target, interactive, null, token);
    }, token);
}
