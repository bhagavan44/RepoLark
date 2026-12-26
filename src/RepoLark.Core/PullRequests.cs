using System.Text;

namespace RepoLark.Core;

// A repository on a host. Path is as the host names it: owner/name on GitHub, organization/project/name on Azure DevOps.
public sealed partial record HostedRepository(HostType Type, string Host, string Path)
{
    // Hosts take a name in any case.
    public bool IsSame(HostedRepository? other) => other != null && Type == other.Type
        && Host.Equals(other.Host, StringComparison.OrdinalIgnoreCase) && Path.Equals(other.Path, StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Path;

    // Which repository an address of a remote is, on a host that pull requests can be read from. Null for any other.
    // A GitHub server of one's own counts only when the user gave it that type: a name says nothing about who runs it.
    public static HostedRepository? Match(RemoteAddress address, IReadOnlyList<HostSetting> own)
    {
        // What is shown of an address has no scheme. A port for SSH says nothing about where the API is.
        var remote = address.Transport switch
        {
            RemoteTransport.Http => WebRemote.FromUrl("https://" + address.Display),
            RemoteTransport.Ssh => WebRemote.FromUrl("ssh://" + address.Display),
            _ => null
        };
        if (remote is not { Port: null }) return null;
        if (remote.Host == AzureHost || remote.Host.EndsWith(".visualstudio.com", StringComparison.Ordinal) || remote.Host == "ssh.dev.azure.com")
            return Azure(remote);
        var host = remote.Host == "ssh.github.com" ? "github.com" : remote.Host;
        var type = host == "github.com" ? HostType.GitHub : own.FirstOrDefault(entry => entry.Address == host)?.Type;
        return type == HostType.GitHub ? GitHub(host, remote.Path) : null;
    }

    // Null unless it is owner/name with nothing in it that could lead anywhere else.
    public static HostedRepository? GitHub(string host, string? path)
    {
        if (path?.Split('/') is not [var owner, var name]) return null;
        return Plain(owner) && Plain(name) ? new(HostType.GitHub, host, path) : null;

        static bool Plain(string part) => part.Length is > 0 and <= 100 && part is not ("." or "..")
            && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    }

    // The pages are put together here and never taken from an answer, so a link leads to the reviewed host.
    public Uri? PageOf(int number) => Type switch
    {
        HostType.GitHub => new($"https://{Host}/{Path}/pull/{number}"),
        HostType.AzureDevOps => new($"https://{Host}/{Escaped(0..2)}/_git/{Escaped(2..3)}/pullrequest/{number}"),
        _ => null
    };

    // Azure DevOps shows them on the page of the pull request itself.
    public Uri? ChecksOf(int number) => Type == HostType.GitHub ? new($"https://{Host}/{Path}/pull/{number}/checks") : PageOf(number);
}

// What a host knows of a repository. Parent is where it was forked from.
public sealed record HostedProject(HostedRepository Repository, string? DefaultBranch, HostedRepository? Parent)
{
    // Who can be asked to review. Null when RepoLark cannot offer anyone there.
    public IReadOnlyList<HostReviewer>? Reviewers { get; init; }
}

// Someone, or a team, to ask for a review. Id is for the host. Account tells two people of one name apart.
public sealed record HostReviewer(string Id, string Name, string? Account);

public enum ReviewerVote { Waiting, Approved, WaitsForAuthor, Rejected, Declined }

public sealed record PullRequestReviewer(string Name, bool IsRequired, ReviewerVote Vote);

// A rule a branch has for pull requests, or a pipeline that ran for one. Build is the run to look at.
public sealed record PullRequestPolicy(string Name, CheckState State, bool IsRequired, int? Build);

// Unknown when the host does not tell, as with a token that may not read it.
public enum ReviewState { Unknown, None, Waiting, Approved, ChangesRequested }
public enum CheckState { Unknown, None, Running, Passed, Failed }

public sealed record PullRequestState(ReviewState Review, CheckState Checks)
{
    // The worst of two answers. One that is not known hides nothing but a failure.
    public static CheckState Combine(CheckState one, CheckState other) =>
        new[] { CheckState.Failed, CheckState.Unknown, CheckState.Running, CheckState.Passed, CheckState.None }
            .First(state => one == state || other == state);

    // Null when the host does not have them or does not tell.
    public IReadOnlyList<PullRequestPolicy>? Policies { get; init; }
}

// Title, author and branches are safe to show. Source is null when the repository it came from is gone.
public sealed record PullRequest(HostedRepository Repository, int Number, string Title, string Author)
{
    public HostedRepository? Source { get; init; }
    public string SourceBranch { get; init; } = "";
    public string? SourceCommit { get; init; }
    public string TargetBranch { get; init; } = "";
    public bool IsDraft { get; init; }
    // Someone was asked to review it and has not yet.
    public bool AwaitsReview { get; init; }
    // Null when the list does not say who they are.
    public IReadOnlyList<PullRequestReviewer>? Reviewers { get; init; }
    // For the host alone to understand.
    public string? Key { get; init; }
}

// Next is for the host alone to understand. Null after the last page.
public sealed record PullRequestPage(IReadOnlyList<PullRequest> Items, string? Next);

// One new pull request, exactly as the user reviewed it. Commit is where the source branch was then.
public sealed record PullRequestDraft(HostedRepository Source, string SourceBranch, string Commit, HostedRepository Target,
    string TargetBranch, string Title, string Description, bool IsDraft)
{
    public IReadOnlyList<HostReviewer> Reviewers { get; init; } = [];

    // Leaves out what the user wrote.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"{Source.Path}:{SourceBranch} to {Target.Path}:{TargetBranch}");
        return true;
    }
}

// One kind of host. Every call makes requests to the host of the account or repository and to no other, and throws
// HostException. The token is given each time, so an adapter keeps none.
public interface IPullRequestHost
{
    HostType Type { get; }
    // Asks whose the token is. The host is that of an account: with the organization where each has its own.
    Task<HostAccess> SignInAsync(string host, HostToken token, CancellationToken cancel);
    Task<HostedProject> ProjectAsync(HostedRepository repository, HostToken token, CancellationToken cancel);
    // The open ones, the latest first. Next comes from the page before.
    Task<PullRequestPage> OpenAsync(HostedRepository repository, string? next, HostToken token, CancellationToken cancel);
    Task<PullRequestState> StateAsync(PullRequest request, HostToken token, CancellationToken cancel);
    // Whom to offer as reviewers there. Null when this kind of host is not asked.
    Task<IReadOnlyList<HostReviewer>?> ReviewersAsync(HostedRepository repository, HostToken token, CancellationToken cancel) =>
        Task.FromResult<IReadOnlyList<HostReviewer>?>(null);
    // The open one with the same two branches, or null.
    Task<PullRequest?> FindAsync(PullRequestDraft draft, HostToken token, CancellationToken cancel);
    // Sends it once. When MayHaveHappened is set on what it throws, or it is canceled, nobody can say whether it is there.
    Task<PullRequest> CreateAsync(PullRequestDraft draft, HostToken token, CancellationToken cancel);
}

public enum CreationOutcome
{
    Created,
    // There was one already, so nothing was sent or the host turned it down.
    Existing,
    // The answer was lost, and the host does not list it.
    NotFound,
    // The answer was lost, and the host cannot be asked either.
    Unknown
}

public sealed record CreationResult(CreationOutcome Outcome, PullRequest? Request);

public static class PullRequestCreation
{
    // Long enough for a host that was slow to answer, and short enough to wait for after a cancel.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    // Looks for one first, sends at most one request to create, and looks again when its answer was lost. It throws only
    // when nothing was created. Sending is called right before the request goes out.
    public static async Task<CreationResult> CreateOnceAsync(IPullRequestHost host, PullRequestDraft draft, HostToken token,
        Action? sending, CancellationToken cancel)
    {
        if (await host.FindAsync(draft, token, cancel) is { } existing) return new(CreationOutcome.Existing, existing);
        cancel.ThrowIfCancellationRequested();
        sending?.Invoke();
        try
        {
            return new(CreationOutcome.Created, await host.CreateAsync(draft, token, cancel));
        }
        catch (HostException ex) when (ex is { MayHaveHappened: false, Problem: HostProblem.Refused })
        {
            // Someone else can have made it just now.
            if (await LookAsync(host, draft, token) is { Request: { } made }) return new(CreationOutcome.Existing, made);
            throw;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HostException { MayHaveHappened: true })
        {
            return await LookAsync(host, draft, token);
        }
    }

    // What became of a request whose answer was lost. Sends nothing.
    public static async Task<CreationResult> LookAsync(IPullRequestHost host, PullRequestDraft draft, HostToken token)
    {
        using var limit = new CancellationTokenSource(Patience);
        try
        {
            return await host.FindAsync(draft, token, limit.Token) is { } found ? new(CreationOutcome.Created, found)
                : new(CreationOutcome.NotFound, null);
        }
        catch (Exception ex) when (ex is HostException or OperationCanceledException)
        {
            return new(CreationOutcome.Unknown, null);
        }
    }
}

// Asks a remote where one of its branches is now, over Git itself. Changes nothing here or there.
public interface IPublishedBranchReader
{
    // Null when the address has no such branch. The request says what was reviewed, and address is one of its addresses.
    Task<string?> PublishedTipAsync(Repository trustedRoot, PushRequest request, RemoteAddress address, bool interactive,
        CancellationToken token);
}

public interface IPullRequestTemplateReader
{
    // The template for descriptions in that commit, or null without one. It is text to edit and nothing else.
    Task<string?> PullRequestTemplateAsync(Repository trustedRoot, string commit, CancellationToken token);
}
