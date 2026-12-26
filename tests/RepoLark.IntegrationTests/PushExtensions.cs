using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Reads what a push would send and pushes it at once, for tests that are not about the review.
internal static class PushExtensions
{
    public static async Task<PushResult> PushAsync(this GitRemoteSync sync, Repository repository, bool interactive,
        IProgress<string>? progress, CancellationToken token) =>
        await sync.PushAsync(repository, (await PlanAsync(repository, token)).Request(follow: false), interactive, progress, token);

    public static async Task<PushResult> PublishAsync(this GitRemoteSync sync, Repository repository, bool interactive,
        IProgress<string>? progress, CancellationToken token) =>
        await sync.PushAsync(repository, (await PlanAsync(repository, token)).Request(follow: true), interactive, progress, token);

    private static Task<PushPlan> PlanAsync(Repository repository, CancellationToken token) =>
        new GitReader(GitReader.Discover()!).PlanPushAsync(repository, null, null, token);
}
