using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RepoLark.Core;
using static RepoLark.Infrastructure.HostRequests;

namespace RepoLark.Infrastructure;

// Pull requests through the REST API of Azure DevOps. It talks to dev.azure.com over https, in the organization of the
// account, and to nothing else: no redirect is followed at all. Nothing is sent twice.
public sealed class AzurePullRequests : IPullRequestHost, IDisposable
{
    internal const string ApiVersion = "7.1";
    // These two are only there as previews.
    internal const string PreviewVersion = "7.1-preview.1";
    internal const int PageSize = 20;
    private const int MostPages = 5;
    private const int MostReviewers = 20;
    // Whose requests they are when a request has no valid token.
    private const string Anonymous = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    private const string Heads = "refs/heads/";

    // The kinds of policy that say something about checks, and those about reviews.
    private static readonly string[] CheckPolicies = ["0609b952-1397-4640-95ec-e00a01b2c241", "cbdc66da-9728-4af8-aada-9a5a32e4a226"];
    private static readonly string[] ReviewPolicies = ["fa4e907d-c16b-4a4c-9dfa-4906e5d171dd", "fd2167ab-b0be-447a-8ec8-39368250530e"];

    private readonly HostRequests _requests;
    private readonly TimeProvider _clock;

    public AzurePullRequests(HttpMessageHandler? handler = null, TimeSpan? patience = null, TimeProvider? clock = null) =>
        (_requests, _clock) = (new(HostType.AzureDevOps, handler, patience), clock ?? TimeProvider.System);

    public HostType Type => HostType.AzureDevOps;

    public void Dispose() => _requests.Dispose();

    private sealed record Answer(JsonDocument Json, string? Next) : IDisposable
    {
        public JsonElement Body => Json.RootElement;
        public JsonElement[] Items => Body.GetProperty("value").EnumerateArray().ToArray();
        public void Dispose() => Json.Dispose();
    }

    // Names are escaped one by one, so none of them can lead to another place.
    private static string Project(HostedRepository repository) => Uri.EscapeDataString(repository.Path.Split('/')[1]);
    private static string Repository(HostedRepository repository) =>
        $"{Project(repository)}/_apis/git/repositories/{Uri.EscapeDataString(repository.Path.Split('/')[2])}";

    public Task<HostAccess> SignInAsync(string host, HostToken token, CancellationToken cancel) => _requests.ReadAsync(async () =>
    {
        using var data = await GetAsync(host, "_apis/connectionData", token, cancel, PreviewVersion);
        var user = data.Body.GetProperty("authenticatedUser");
        if (Text(user, "id") is not { } id || id.Equals(Anonymous, StringComparison.OrdinalIgnoreCase)) throw Failed(HostProblem.SignIn);
        // The address someone signs in with, else a name that is shown.
        var login = HostText.Line(Inside(user, "properties", "Account") is { } account ? Text(account, "$value") : null, 100);
        if (login.Length == 0) login = HostText.Line(Text(user, "providerDisplayName"), 100);
        if (login.Length == 0) throw Failed(HostProblem.Unreadable);
        var who = new HostAccount(HostType.AzureDevOps, host, login);
        // Azure DevOps does not say when the token ends. It lists only the projects the token and its user may see.
        var list = await AllowedAsync(async () =>
        {
            using var answer = await GetAsync(host, "_apis/git/repositories", token, cancel);
            return answer.Items.Select(entry => Named(host.Split('/')[1], entry)?.Path.Split('/', 2)[1]).OfType<string>()
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        });
        return new HostAccess(who, null, list, false);
    });

    public Task<HostedProject> ProjectAsync(HostedRepository repository, HostToken token, CancellationToken cancel) => _requests.ReadAsync(async () =>
    {
        using var answer = await GetAsync(repository.AccountHost, $"{Repository(repository)}?includeParent=true", token, cancel);
        var owner = repository.Path.Split('/')[0];
        // Another project than the one asked for is one that was renamed.
        var now = Named(owner, answer.Body) ?? throw Failed(HostProblem.Unreadable);
        // A fork is always in the organization of its parent.
        var parent = Inside(answer.Body, "parentRepository") is { } from ? Named(owner, from) : null;
        var branch = Branch(Text(answer.Body, "defaultBranch"));
        return new HostedProject(now, branch != null && BranchNames.Check(branch, []) == null ? branch : null, parent);
    });

    public Task<PullRequestPage> OpenAsync(HostedRepository repository, string? next, HostToken token, CancellationToken cancel) => _requests.ReadAsync(async () =>
    {
        var skip = next == null ? 0 : int.Parse(next, NumberStyles.None, CultureInfo.InvariantCulture);
        // One more than is shown tells whether there is another page.
        using var answer = await GetAsync(repository.AccountHost,
            $"{Repository(repository)}/pullrequests?searchCriteria.status=active&$top={PageSize + 1}&$skip={skip}", token, cancel);
        var found = answer.Items;
        return new PullRequestPage(found.Take(PageSize).Select(entry => Read(repository, entry)).ToArray(),
            found.Length > PageSize ? checked(skip + PageSize).ToString(CultureInfo.InvariantCulture) : null);
    });

    public Task<PullRequestState> StateAsync(PullRequest request, HostToken token, CancellationToken cancel) => _requests.ReadAsync(async () =>
    {
        var review = ReviewOf(request.Reviewers ?? []);
        if (request.Key?.Split('/') is not [var project, var repository]) return new PullRequestState(review, CheckState.Unknown);
        var policies = await AllowedAsync(() => PoliciesAsync(request, project, token, cancel));
        var builds = await AllowedAsync(() => BuildsAsync(request, repository, token, cancel));
        // A pipeline that a policy asks for is in both answers.
        var others = builds?.Where(build => policies?.Any(policy => policy.Definition == build.Definition || policy.Shown.Build == build.Shown.Build) != true).ToArray();
        var checks = policies == null || builds == null ? CheckState.Unknown : CheckState.None;
        foreach (var check in (policies ?? []).Where(policy => CheckPolicies.Contains(policy.Kind)).Concat(others ?? []))
            checks = PullRequestState.Combine(checks, check.Shown.State);
        // One approval can be less than the branch asks for.
        if (review == ReviewState.Approved && policies?.Any(policy => ReviewPolicies.Contains(policy.Kind)
            && policy.Shown is { IsRequired: true, State: not CheckState.Passed }) == true) review = ReviewState.Waiting;
        return new PullRequestState(review, checks)
        {
            Policies = policies == null && builds == null ? null : (policies ?? []).Concat(others ?? []).Select(entry => entry.Shown).ToArray()
        };
    });

    private static ReviewState ReviewOf(IReadOnlyList<PullRequestReviewer> reviewers) =>
        reviewers.Any(one => one.Vote is ReviewerVote.Rejected or ReviewerVote.WaitsForAuthor) ? ReviewState.ChangesRequested
        : reviewers.Any(one => one is { IsRequired: true, Vote: not ReviewerVote.Approved }) ? ReviewState.Waiting
        : reviewers.Any(one => one.Vote == ReviewerVote.Approved) ? ReviewState.Approved
        : reviewers.Any(one => one.Vote == ReviewerVote.Waiting) ? ReviewState.Waiting : ReviewState.None;

    private sealed record Rule(PullRequestPolicy Shown, string Kind, int? Definition);

    // Null when there are more than are worth reading.
    private async Task<IReadOnlyList<Rule>?> PoliciesAsync(PullRequest request, string project, HostToken token, CancellationToken cancel)
    {
        var rules = new List<Rule>();
        for (var page = 0; page < MostPages; page++)
        {
            using var answer = await GetAsync(request.Repository.AccountHost, $"{Project(request.Repository)}/_apis/policy/evaluations"
                + $"?artifactId={Uri.EscapeDataString($"vstfs:///CodeReview/CodeReviewId/{project}/{request.Number}")}&$top=100&$skip={page * 100}",
                token, cancel, PreviewVersion);
            var found = answer.Items;
            rules.AddRange(found.Select(ReadRule).OfType<Rule>());
            if (found.Length < 100) return rules;
        }
        return null;
    }

    private static Rule? ReadRule(JsonElement entry)
    {
        var configuration = entry.GetProperty("configuration");
        if (Is(configuration, "isEnabled", false) || Is(configuration, "isDeleted", true) || Text(entry, "status") == "notApplicable") return null;
        var (kind, settings, context) = (Inside(configuration, "type"), Inside(configuration, "settings"), Inside(entry, "context"));
        // The user's own name for it, else what kind of policy it is.
        var name = new[] { Named(settings, "displayName"), Named(settings, "statusName"), Named(context, "buildDefinitionName"), Named(kind, "displayName") }
            .FirstOrDefault(text => text.Length > 0) ?? "Policy";
        return new(new(name, Text(entry, "status") switch
        {
            "approved" => CheckState.Passed,
            "queued" or "running" => CheckState.Running,
            "rejected" or "broken" => CheckState.Failed,
            _ => CheckState.Unknown
        }, !Is(configuration, "isBlocking", false), Number(context, "buildId")),
            kind is { } type ? Text(type, "id")?.ToLowerInvariant() ?? "" : "", Number(settings, "buildDefinitionId"));

        static string Named(JsonElement? from, string property) => from is { } there ? HostText.Line(Text(there, property), 100) : "";
    }

    // The last run of each pipeline for the merge that Azure DevOps makes of the pull request.
    private async Task<IReadOnlyList<Rule>?> BuildsAsync(PullRequest request, string repository, HostToken token, CancellationToken cancel)
    {
        var last = new Dictionary<int, Rule>();
        string? next = null;
        for (var page = 0; page < MostPages; page++)
        {
            using var answer = await GetAsync(request.Repository.AccountHost, $"{Project(request.Repository)}/_apis/build/builds"
                + $"?repositoryId={repository}&repositoryType=TfsGit&branchName=refs/pull/{request.Number}/merge&queryOrder=queueTimeDescending"
                + $"&maxBuildsPerDefinition=1&$top=100{(next == null ? "" : $"&continuationToken={Uri.EscapeDataString(next)}")}", token, cancel);
            foreach (var entry in answer.Items)
            {
                var (definition, id) = (entry.GetProperty("definition"), entry.GetProperty("id").GetInt32());
                var state = Text(entry, "status") != "completed" ? CheckState.Running : Text(entry, "result") switch
                {
                    "succeeded" => CheckState.Passed,
                    "partiallySucceeded" or "failed" or "canceled" => CheckState.Failed,
                    _ => CheckState.Unknown
                };
                var name = HostText.Line(Text(definition, "name"), 100);
                var number = definition.GetProperty("id").GetInt32();
                last.TryAdd(number, new(new(name.Length > 0 ? name : "Pipeline", state, false, id > 0 ? id : null), "", number));
            }
            if (answer.Next == null) return last.Values.ToArray();
            if (answer.Next == next) throw Failed(HostProblem.Unreadable);
            next = answer.Next;
        }
        return null;
    }

    // Looking for people needs a wider scope. Those of the latest pull requests come with leave to read code.
    public Task<IReadOnlyList<HostReviewer>?> ReviewersAsync(HostedRepository repository, HostToken token, CancellationToken cancel) =>
        _requests.ReadAsync<IReadOnlyList<HostReviewer>?>(async () =>
        {
            using var answer = await GetAsync(repository.AccountHost, $"{Repository(repository)}/pullrequests?searchCriteria.status=all&$top=100", token, cancel);
            return answer.Items.SelectMany(entry => People(entry, "reviewers").Append(entry.GetProperty("createdBy")))
                .Where(person => !Is(person, "inactive", true) && Text(person, "descriptor")?.StartsWith("svc.", StringComparison.Ordinal) != true)
                .Select(person => (Id: Guid.TryParse(Text(person, "id"), out var id) ? id : Guid.Empty,
                    Name: HostText.Line(Text(person, "displayName"), 100), Account: HostText.Line(Text(person, "uniqueName"), 100)))
                .Where(person => person.Id != Guid.Empty && person.Name.Length > 0)
                .GroupBy(person => person.Id).OrderByDescending(group => group.Count()).ThenBy(group => group.First().Name, StringComparer.CurrentCultureIgnoreCase)
                .Take(MostReviewers).Select(group => group.First())
                // A team has an address of another kind, which says nothing to anyone.
                .Select(person => new HostReviewer(person.Id.ToString(), person.Name,
                    person.Account.Length == 0 || person.Account.Contains("://", StringComparison.Ordinal) ? null : person.Account)).ToArray();
        });

    public Task<PullRequest?> FindAsync(PullRequestDraft draft, HostToken token, CancellationToken cancel) => _requests.ReadAsync<PullRequest?>(async () =>
    {
        using var answer = await GetAsync(draft.Target.AccountHost, $"{Repository(draft.Target)}/pullrequests?searchCriteria.status=active"
            + $"&searchCriteria.sourceRefName={Uri.EscapeDataString(Heads + draft.SourceBranch)}"
            + $"&searchCriteria.targetRefName={Uri.EscapeDataString(Heads + draft.TargetBranch)}&$top=100", token, cancel);
        // Whatever the filter did, it has to be the same one. A fork can have a branch of the same name.
        return answer.Items.Where(entry => Text(entry, "sourceRefName") == Heads + draft.SourceBranch && Text(entry, "targetRefName") == Heads + draft.TargetBranch)
            .Select(entry => Read(draft.Target, entry)).FirstOrDefault(found => draft.Source.IsSame(found.Source));
    });

    public async Task<PullRequest> CreateAsync(PullRequestDraft draft, HostToken token, CancellationToken cancel)
    {
        var body = new JsonObject
        {
            ["sourceRefName"] = Heads + draft.SourceBranch, ["targetRefName"] = Heads + draft.TargetBranch,
            ["title"] = draft.Title, ["description"] = draft.Description, ["isDraft"] = draft.IsDraft,
            ["reviewers"] = new JsonArray(draft.Reviewers.Select(person => (JsonNode)new JsonObject { ["id"] = person.Id }).ToArray())
        };
        if (!draft.Source.IsSame(draft.Target))
        {
            if (draft.Source.AccountHost != draft.Target.AccountHost) throw Failed(HostProblem.Refused);
            // A fork is named by its number, which is read first. Nothing is sent when it cannot be.
            var fork = await _requests.ReadAsync(async () =>
            {
                using var answer = await GetAsync(draft.Source.AccountHost, Repository(draft.Source), token, cancel);
                return Guid.Parse(Text(answer.Body, "id") ?? "");
            });
            body["forkSource"] = new JsonObject
                { ["name"] = Heads + draft.SourceBranch, ["repository"] = new JsonObject { ["id"] = fork.ToString() } };
        }
        return await _requests.ReadAsync(async () =>
        {
            using var answer = await SendAsync(draft.Target.AccountHost, HttpMethod.Post, $"{Repository(draft.Target)}/pullrequests", token, body, ApiVersion, cancel);
            return Read(draft.Target, answer.Body);
        }, sends: true);
    }

    private static PullRequest Read(HostedRepository repository, JsonElement entry)
    {
        var number = entry.GetProperty("pullRequestId").GetInt32();
        if (number <= 0) throw new FormatException();
        var reviewers = People(entry, "reviewers").Select(person => new PullRequestReviewer(
            HostText.Line(Text(person, "displayName"), 100) is { Length: > 0 } name ? name : "Someone", Is(person, "isRequired", true),
            Number(person, "vote") switch
            {
                > 0 => ReviewerVote.Approved,
                -10 => ReviewerVote.Rejected,
                < 0 => ReviewerVote.WaitsForAuthor,
                _ => Is(person, "hasDeclined", true) ? ReviewerVote.Declined : ReviewerVote.Waiting
            })).ToArray();
        var own = Inside(entry, "repository");
        var fork = Inside(entry, "forkSource");
        return new(repository, number, HostText.Line(Text(entry, "title")),
            Inside(entry, "createdBy") is { } author && HostText.Line(Text(author, "displayName"), 100) is { Length: > 0 } by ? by : "Someone")
        {
            Source = fork is not { } from ? repository : Inside(from, "repository") is { } other ? Named(repository.Path.Split('/')[0], other) : null,
            SourceBranch = HostText.Line(Branch(Text(entry, "sourceRefName"))), TargetBranch = HostText.Line(Branch(Text(entry, "targetRefName"))),
            SourceCommit = Inside(entry, "lastMergeSourceCommit") is { } tip && Text(tip, "commitId") is { Length: 40 or 64 } id && id.All(char.IsAsciiHexDigit) ? id : null,
            IsDraft = Is(entry, "isDraft", true), Reviewers = reviewers, AwaitsReview = reviewers.Any(one => one.Vote == ReviewerVote.Waiting),
            Key = own is { } there && Inside(there, "project") is { } project && Guid.TryParse(Text(project, "id"), out var inside)
                && Guid.TryParse(Text(there, "id"), out var itself) ? $"{inside}/{itself}" : null
        };
    }

    private static HostedRepository? Named(string organization, JsonElement repository) =>
        Inside(repository, "project") is { } project ? HostedRepository.Azure(organization, Text(project, "name"), Text(repository, "name")) : null;

    private static string? Branch(string? name) => name?.StartsWith(Heads, StringComparison.Ordinal) == true ? name[Heads.Length..] : name;

    private static JsonElement[] People(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var people) && people.ValueKind == JsonValueKind.Array ? people.EnumerateArray().ToArray() : [];

    private static JsonElement? Inside(JsonElement from, params string[] names)
    {
        foreach (var name in names)
            if (from.ValueKind != JsonValueKind.Object || !from.TryGetProperty(name, out from)) return null;
        return from.ValueKind == JsonValueKind.Object ? from : null;
    }

    private static bool Is(JsonElement from, string name, bool value) => from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var said)
        && said.ValueKind == (value ? JsonValueKind.True : JsonValueKind.False);

    private static int? Number(JsonElement? from, string name) => from is { ValueKind: JsonValueKind.Object } there && there.TryGetProperty(name, out var said)
        && said.ValueKind == JsonValueKind.Number && said.TryGetInt32(out var number) ? number : null;

    private static HostException Failed(HostProblem problem, string? said = null) => new(HostType.AzureDevOps, problem, said);

    // Null when the token may not read it. Azure DevOps also turns a token down as a whole for a scope it does not have.
    private static async Task<T?> AllowedAsync<T>(Func<Task<T?>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (HostException ex) when (ex.Problem is HostProblem.Forbidden or HostProblem.NotFound or HostProblem.Refused or HostProblem.SignIn)
        {
            return null;
        }
    }

    private Task<Answer> GetAsync(string account, string path, HostToken token, CancellationToken cancel, string version = ApiVersion) =>
        SendAsync(account, HttpMethod.Get, path, token, null, version, cancel);

    private async Task<Answer> SendAsync(string account, HttpMethod method, string path, HostToken token, JsonObject? body, string version, CancellationToken cancel)
    {
        if (!HostedRepository.IsAzureAccount(account)) throw Failed(HostProblem.NotFound);
        var sends = method != HttpMethod.Get;
        // The user name is left empty: the token says who it is.
        var proof = Convert.ToBase64String(Encoding.ASCII.GetBytes(":" + token.Reveal()));
        using var request = new HttpRequestMessage(method, $"https://{account}/{path}{(path.Contains('?') ? '&' : '?')}api-version={version}");
        request.Headers.Authorization = new("Basic", proof);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("RepoLark");
        // Asks for a plain refusal in place of a page to sign in on. It does not always help.
        request.Headers.Add("X-TFS-FedAuthRedirect", "Suppress");
        if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _requests.SendAsync(request, cancel);
        var status = response.StatusCode;
        // Both of these come with a page to sign in on, which is not read.
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.NonAuthoritativeInformation) throw Failed(HostProblem.SignIn);
        if ((int)status is >= 300 and < 400) throw Failed(IsSignIn(request.RequestUri!, response.Headers.Location) ? HostProblem.SignIn : HostProblem.Moved);
        if (response.IsSuccessStatusCode)
        {
            if (response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) != true)
                throw new HostException(HostType.AzureDevOps, HostProblem.Unreadable) { MayHaveHappened = sends };
            return new(JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel)), Header(response.Headers, "x-ms-continuationtoken") is { Length: > 0 } next ? next : null);
        }
        if ((int)status >= 500) throw new HostException(HostType.AzureDevOps, HostProblem.Unavailable) { MayHaveHappened = sends };
        var said = Said(await response.Content.ReadAsByteArrayAsync(cancel), token, proof);
        if (status == HttpStatusCode.TooManyRequests)
        {
            var wait = response.Headers.RetryAfter;
            throw new HostException(HostType.AzureDevOps, HostProblem.RateLimited, said)
                { RetryAt = wait?.Delta is { } delta ? _clock.GetUtcNow() + delta : wait?.Date };
        }
        throw Failed(status switch
        {
            HttpStatusCode.Forbidden => HostProblem.Forbidden,
            HttpStatusCode.NotFound or HttpStatusCode.Gone => HostProblem.NotFound,
            _ => HostProblem.Refused
        }, said);
    }

    // Where Azure DevOps sends someone who is not signed in. It is only looked at, never followed.
    private static bool IsSignIn(Uri asked, Uri? to)
    {
        if (to == null) return false;
        var address = new Uri(asked, to);
        return address.Scheme == Uri.UriSchemeHttps && (address.AbsolutePath.Contains("/_signin", StringComparison.OrdinalIgnoreCase)
            || address.Host is "login.microsoftonline.com" or "login.live.com" or "app.vssps.visualstudio.com");
    }

    private static string? Said(byte[] body, HostToken token, string proof)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var said = HostText.Line(token.RemoveFrom(Text(json.RootElement, "message") ?? "").Replace(proof, "…", StringComparison.Ordinal), 400);
            return said.Length > 0 ? said : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
