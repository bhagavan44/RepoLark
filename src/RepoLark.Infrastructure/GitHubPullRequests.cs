using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// Pull requests through GitHub's REST API. It talks to the API address of the reviewed host over https and to no
// other, so neither a redirect nor a link in an answer can take the token elsewhere. Nothing is sent twice.
public sealed class GitHubPullRequests : IPullRequestHost, IDisposable
{
    internal const string ApiVersion = "2022-11-28";
    internal const int PageSize = 20;
    // For the reviews and checks of one pull request, a hundred to a page. With more, the state is not known.
    private const int MostPages = 5;
    private const int MostRedirects = 3;
    private const int LongestAnswer = 8 * 1024 * 1024;

    // Made for the first request, so an app without an account has none.
    private readonly Lazy<HttpClient> _http;
    private readonly TimeSpan _patience;
    private readonly TimeProvider _clock;

    public GitHubPullRequests(HttpMessageHandler? handler = null, TimeSpan? patience = null, TimeProvider? clock = null)
    {
        (_patience, _clock) = (patience ?? TimeSpan.FromSeconds(30), clock ?? TimeProvider.System);
        _http = new(() => new(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = LongestAnswer });
    }

    public HostType Type => HostType.GitHub;

    public void Dispose()
    {
        if (_http.IsValueCreated) _http.Value.Dispose();
    }

    internal static Uri Api(string host) => new(host == "github.com" ? "https://api.github.com/"
        // GitHub's own servers for a company, on a name for each.
        : host.EndsWith(".ghe.com", StringComparison.Ordinal) ? $"https://api.{host}/"
        : $"https://{host}/api/v3/");

    private sealed record Answer(JsonDocument Json, HttpResponseHeaders Headers) : IDisposable
    {
        public JsonElement Body => Json.RootElement;
        public void Dispose() => Json.Dispose();
    }

    public Task<HostAccess> SignInAsync(string host, HostToken token, CancellationToken cancel) => ReadAsync(async () =>
    {
        using var user = await GetAsync(host, "user", token, cancel);
        var login = HostText.Line(Text(user.Body, "login"), 100);
        if (login.Length == 0) throw Unreadable();
        var account = new HostAccount(HostType.GitHub, host, login);
        var expires = Header(user.Headers, "github-authentication-token-expiration") is { } said
            && DateTimeOffset.TryParse(said.Replace(" UTC", "Z", StringComparison.Ordinal), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ends)
            ? ends : (DateTimeOffset?)null;
        try
        {
            using var list = await GetAsync(host, "user/repos?sort=pushed&per_page=100", token, cancel);
            var names = list.Body.EnumerateArray().Select(entry => HostedRepository.GitHub(host, Text(entry, "full_name"))?.Path)
                .OfType<string>().ToArray();
            return new HostAccess(account, expires, names, NextPage(host, list.Headers) != null);
        }
        catch (HostException ex) when (ex.Problem is HostProblem.Forbidden or HostProblem.NotFound)
        {
            return new HostAccess(account, expires, null, false);
        }
    });

    public Task<HostedProject> ProjectAsync(HostedRepository repository, HostToken token, CancellationToken cancel) => ReadAsync(async () =>
    {
        using var answer = await GetAsync(repository.Host, $"repos/{repository.Path}", token, cancel);
        // Another name than the one asked for is where a repository was moved to.
        var now = HostedRepository.GitHub(repository.Host, Text(answer.Body, "full_name")) ?? throw Unreadable();
        var parent = answer.Body.TryGetProperty("parent", out var from) && from.ValueKind == JsonValueKind.Object
            ? HostedRepository.GitHub(repository.Host, Text(from, "full_name")) : null;
        var branch = Text(answer.Body, "default_branch");
        return new HostedProject(now, branch != null && BranchNames.Check(branch, []) == null ? branch : null, parent);
    });

    public Task<PullRequestPage> OpenAsync(HostedRepository repository, string? next, HostToken token, CancellationToken cancel) => ReadAsync(async () =>
    {
        var page = next == null ? 1 : int.Parse(next, NumberStyles.None, CultureInfo.InvariantCulture);
        using var answer = await GetAsync(repository.Host,
            $"repos/{repository.Path}/pulls?state=open&sort=created&direction=desc&per_page={PageSize}&page={page}", token, cancel);
        return new PullRequestPage(answer.Body.EnumerateArray().Select(entry => Read(repository, entry)).ToArray(),
            NextPage(repository.Host, answer.Headers)?.ToString(CultureInfo.InvariantCulture));
    });

    public Task<PullRequestState> StateAsync(PullRequest request, HostToken token, CancellationToken cancel) => ReadAsync(async () =>
    {
        var review = await AllowedAsync(() => ReviewAsync(request, token, cancel), ReviewState.Unknown);
        if (request.SourceCommit is not { } commit) return new PullRequestState(review, CheckState.Unknown);
        var runs = await AllowedAsync(() => RunsAsync(request.Repository, commit, token, cancel), CheckState.Unknown);
        var statuses = await AllowedAsync(() => StatusesAsync(request.Repository, commit, token, cancel), CheckState.Unknown);
        return new PullRequestState(review, PullRequestState.Combine(runs, statuses));

        // A token without leave to read one of these still shows the others.
        static async Task<T> AllowedAsync<T>(Func<Task<T>> read, T unknown)
        {
            try
            {
                return await read();
            }
            catch (HostException ex) when (ex.Problem is HostProblem.Forbidden or HostProblem.NotFound or HostProblem.Refused)
            {
                return unknown;
            }
        }
    });

    // What counts is the last word of each reviewer. A comment is none.
    private async Task<ReviewState> ReviewAsync(PullRequest request, HostToken token, CancellationToken cancel)
    {
        var last = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int? page = 1; page != null;)
        {
            if (page > MostPages) return ReviewState.Unknown;
            using var answer = await GetAsync(request.Repository.Host,
                $"repos/{request.Repository.Path}/pulls/{request.Number}/reviews?per_page=100&page={page}", token, cancel);
            foreach (var entry in answer.Body.EnumerateArray())
                if (Text(entry, "state") is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED" && entry.TryGetProperty("user", out var user))
                    last[Text(user, "login") ?? ""] = Text(entry, "state")!;
            page = NextPage(request.Repository.Host, answer.Headers, after: page.Value);
        }
        return last.ContainsValue("CHANGES_REQUESTED") ? ReviewState.ChangesRequested
            : request.AwaitsReview ? ReviewState.Waiting
            : last.ContainsValue("APPROVED") ? ReviewState.Approved : ReviewState.None;
    }

    private async Task<CheckState> RunsAsync(HostedRepository repository, string commit, HostToken token, CancellationToken cancel)
    {
        var state = CheckState.None;
        for (int? page = 1; page != null;)
        {
            if (page > MostPages) return PullRequestState.Combine(state, CheckState.Unknown);
            using var answer = await GetAsync(repository.Host,
                $"repos/{repository.Path}/commits/{commit}/check-runs?per_page=100&page={page}", token, cancel);
            foreach (var run in answer.Body.GetProperty("check_runs").EnumerateArray())
                state = PullRequestState.Combine(state, Text(run, "status") != "completed" ? CheckState.Running : Text(run, "conclusion") switch
                {
                    "success" or "neutral" or "skipped" => CheckState.Passed,
                    "failure" or "timed_out" or "cancelled" or "action_required" or "startup_failure" => CheckState.Failed,
                    _ => CheckState.Unknown
                });
            page = NextPage(repository.Host, answer.Headers, after: page.Value);
        }
        return state;
    }

    // The older way for other services to report on a commit.
    private async Task<CheckState> StatusesAsync(HostedRepository repository, string commit, HostToken token, CancellationToken cancel)
    {
        using var answer = await GetAsync(repository.Host, $"repos/{repository.Path}/commits/{commit}/status?per_page=1", token, cancel);
        // It also reads "pending" when there are none.
        if (answer.Body.GetProperty("total_count").GetInt32() == 0) return CheckState.None;
        return Text(answer.Body, "state") switch
        {
            "success" => CheckState.Passed,
            "pending" => CheckState.Running,
            "failure" or "error" => CheckState.Failed,
            _ => CheckState.Unknown
        };
    }

    private static string Owner(HostedRepository repository) => repository.Path.Split('/')[0];

    public Task<PullRequest?> FindAsync(PullRequestDraft draft, HostToken token, CancellationToken cancel) => ReadAsync<PullRequest?>(async () =>
    {
        using var answer = await GetAsync(draft.Target.Host, $"repos/{draft.Target.Path}/pulls?state=open&per_page=100"
            + $"&head={Uri.EscapeDataString($"{Owner(draft.Source)}:{draft.SourceBranch}")}&base={Uri.EscapeDataString(draft.TargetBranch)}",
            token, cancel);
        // GitHub leaves the filter out when it cannot make sense of it, and it names an owner but not the repository.
        return answer.Body.EnumerateArray().Select(entry => (Request: Read(draft.Target, entry), Branch: Ref(entry, "head"), Target: Ref(entry, "base")))
            .FirstOrDefault(found => found.Branch == draft.SourceBranch && found.Target == draft.TargetBranch && draft.Source.IsSame(found.Request.Source))
            .Request;

        static string? Ref(JsonElement entry, string side) => Text(entry.GetProperty(side), "ref");
    });

    public Task<PullRequest> CreateAsync(PullRequestDraft draft, HostToken token, CancellationToken cancel) => ReadAsync(async () =>
    {
        var inside = draft.Source.IsSame(draft.Target);
        var body = new JsonObject
        {
            ["title"] = draft.Title, ["body"] = draft.Description, ["draft"] = draft.IsDraft, ["base"] = draft.TargetBranch,
            ["head"] = inside ? draft.SourceBranch : $"{Owner(draft.Source)}:{draft.SourceBranch}"
        };
        // The owner alone does not say which when both are in one organization.
        if (!inside && Owner(draft.Source).Equals(Owner(draft.Target), StringComparison.OrdinalIgnoreCase))
            body["head_repo"] = draft.Source.Path.Split('/')[1];
        using var answer = await SendAsync(draft.Target.Host, HttpMethod.Post, $"repos/{draft.Target.Path}/pulls", token, body, cancel);
        return Read(draft.Target, answer.Body);
    }, sends: true);

    private static PullRequest Read(HostedRepository repository, JsonElement entry)
    {
        var number = entry.GetProperty("number").GetInt32();
        if (number <= 0) throw new FormatException();
        var (head, target) = (entry.GetProperty("head"), entry.GetProperty("base"));
        bool Asks(string name) => entry.TryGetProperty(name, out var asked) && asked.ValueKind == JsonValueKind.Array && asked.GetArrayLength() > 0;
        return new(repository, number, HostText.Line(Text(entry, "title")),
            // An account that was deleted.
            entry.TryGetProperty("user", out var user) && HostText.Line(Text(user, "login"), 100) is { Length: > 0 } login ? login : "ghost")
        {
            Source = head.TryGetProperty("repo", out var from) ? HostedRepository.GitHub(repository.Host, Text(from, "full_name")) : null,
            SourceBranch = HostText.Line(Text(head, "ref")), TargetBranch = HostText.Line(Text(target, "ref")),
            SourceCommit = Text(head, "sha") is { Length: 40 or 64 } id && id.All(char.IsAsciiHexDigit) ? id : null,
            IsDraft = entry.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True,
            AwaitsReview = Asks("requested_reviewers") || Asks("requested_teams")
        };
    }

    private static string? Text(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Header(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out var values) ? values.FirstOrDefault()?.Trim() : null;

    // Only the number is taken from the link to the next page, and only when it leads to the same host.
    private static int? NextPage(string host, HttpResponseHeaders headers, int after = 0)
    {
        if (!headers.TryGetValues("Link", out var values)) return null;
        foreach (var link in string.Join(',', values).Split(','))
        {
            var parts = link.Split(';', StringSplitOptions.TrimEntries);
            if (!parts.Skip(1).Any(part => part is "rel=\"next\"" or "rel=next")) continue;
            if (parts[0] is not ['<', .. var address, '>'] || !Uri.TryCreate(address, UriKind.Absolute, out var next)) throw Unreadable();
            if (!IsApi(host, next)) throw new HostException(HostType.GitHub, HostProblem.Moved);
            var page = next.Query.TrimStart('?').Split('&').FirstOrDefault(part => part.StartsWith("page=", StringComparison.Ordinal))?[5..];
            return int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > after ? number : throw Unreadable();
        }
        return null;
    }

    private static bool IsApi(string host, Uri address)
    {
        var api = Api(host);
        return address.Scheme == Uri.UriSchemeHttps && address.Host.Equals(api.Host, StringComparison.OrdinalIgnoreCase) && address.Port == api.Port
            && address.UserInfo.Length == 0 && address.AbsolutePath.StartsWith(api.AbsolutePath, StringComparison.Ordinal);
    }

    private static HostException Unreadable() => new(HostType.GitHub, HostProblem.Unreadable);

    // An answer of another shape than GitHub's. After a request that changes something, it says nothing about the outcome.
    private static async Task<T> ReadAsync<T>(Func<Task<T>> read, bool sends = false)
    {
        try
        {
            return await read();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            // The parser's own words can quote the answer.
            throw new HostException(HostType.GitHub, HostProblem.Unreadable) { MayHaveHappened = sends };
        }
    }

    private Task<Answer> GetAsync(string host, string path, HostToken token, CancellationToken cancel) =>
        SendAsync(host, HttpMethod.Get, path, token, null, cancel);

    private async Task<Answer> SendAsync(string host, HttpMethod method, string path, HostToken token, JsonObject? body, CancellationToken cancel)
    {
        var sends = method != HttpMethod.Get;
        var address = new Uri(Api(host), path);
        for (var redirects = 0; ; redirects++)
        {
            using var response = await AskAsync(method, address, token, body, sends, cancel);
            var status = (int)response.StatusCode;
            if (status is >= 200 and < 300) return new(JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel)), response.Headers);
            if (status is 301 or 302 or 307 or 308)
            {
                // GitHub answers so for a repository that was renamed. What changes something is not sent on.
                if (sends || redirects == MostRedirects || response.Headers.Location is not { } to
                    || new Uri(address, to) is var next && !IsApi(host, next)) throw new HostException(HostType.GitHub, HostProblem.Moved);
                address = next;
                continue;
            }
            throw Failure(response, await response.Content.ReadAsByteArrayAsync(cancel), token, sends);
        }
    }

    private async Task<HttpResponseMessage> AskAsync(HttpMethod method, Uri address, HostToken token, JsonObject? body, bool sends, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new("Bearer", token.Reveal());
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("RepoLark");
        request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
        if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(_patience);
        // What the network says is left out, as it can name proxies and addresses.
        try
        {
            return await _http.Value.SendAsync(request, limit.Token);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new HostException(HostType.GitHub, HostProblem.Unavailable) { MayHaveHappened = sends };
        }
        catch (HttpRequestException ex)
        {
            // These end it before anything was sent.
            var unsent = ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError;
            throw new HostException(HostType.GitHub, ex.HttpRequestError switch
            {
                HttpRequestError.SecureConnectionError => HostProblem.Insecure,
                HttpRequestError.ConfigurationLimitExceeded => HostProblem.Unreadable,
                _ => HostProblem.Offline
            }) { MayHaveHappened = sends && !unsent };
        }
        catch (IOException)
        {
            throw new HostException(HostType.GitHub, HostProblem.Offline) { MayHaveHappened = sends };
        }
    }

    private HostException Failure(HttpResponseMessage response, byte[] body, HostToken token, bool sends)
    {
        var status = response.StatusCode;
        if (status == HttpStatusCode.Unauthorized) return new(HostType.GitHub, HostProblem.SignIn);
        if ((int)status >= 500) return new(HostType.GitHub, HostProblem.Unavailable) { MayHaveHappened = sends };
        var said = Said(body, token);
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            var now = _clock.GetUtcNow();
            var wait = response.Headers.RetryAfter;
            DateTimeOffset? retry = wait?.Delta is { } delta ? now + delta : wait?.Date;
            var used = Header(response.Headers, "x-ratelimit-remaining") == "0";
            if (retry == null && used && long.TryParse(Header(response.Headers, "x-ratelimit-reset"), NumberStyles.None, CultureInfo.InvariantCulture, out var reset)
                && reset <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()) retry = DateTimeOffset.FromUnixTimeSeconds(reset);
            if (retry != null || used || status == HttpStatusCode.TooManyRequests)
                return new(HostType.GitHub, HostProblem.RateLimited, said) { RetryAt = retry };
            // The header also has a link to do so, which is not one to pass on.
            if (Header(response.Headers, "X-GitHub-SSO")?.StartsWith("required", StringComparison.OrdinalIgnoreCase) == true)
                return new(HostType.GitHub, HostProblem.SingleSignOn);
            return new(HostType.GitHub, HostProblem.Forbidden, said);
        }
        return new(HostType.GitHub, status is HttpStatusCode.NotFound or HttpStatusCode.Gone ? HostProblem.NotFound : HostProblem.Refused, said);
    }

    // The reasons GitHub gives, such as that there are no commits between the two branches.
    private static string? Said(byte[] body, HostToken token)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var reasons = new List<string?> { Text(json.RootElement, "message") };
            if (json.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                foreach (var error in errors.EnumerateArray().Take(5))
                    reasons.Add(error.ValueKind == JsonValueKind.String ? error.GetString() : Text(error, "message")
                        ?? (Text(error, "field") is { } field ? $"{field}: {Text(error, "code")}" : null));
            var said = HostText.Line(token.RemoveFrom(string.Join(". ", reasons.OfType<string>())), 400);
            return said.Length > 0 ? said : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
