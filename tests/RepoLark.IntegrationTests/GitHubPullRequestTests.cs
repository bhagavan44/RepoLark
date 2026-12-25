using System.Net;
using System.Text.Json;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

// The answers are made up here. Nothing is ever asked of GitHub.
public sealed class GitHubPullRequestTests : IDisposable
{
    private const string Secret = "github_pat_do_not_show_me";
    private static readonly HostToken Token = HostToken.Parse(Secret)!;
    private static readonly HostedRepository Orchard = new(HostType.GitHub, "github.com", "acme/orchard");
    private static readonly HostedRepository Fork = new(HostType.GitHub, "github.com", "octocat/orchard");

    private readonly FakeGitHub _hub = new();
    private readonly GitHubPullRequests _host;

    public GitHubPullRequestTests() => _host = new(_hub, TimeSpan.FromSeconds(30));
    public void Dispose() => _host.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static PullRequestDraft Draft(HostedRepository? from = null, HostedRepository? into = null) =>
        new(from ?? Orchard, "feature/login", FakeGitHub.Commit, into ?? Orchard, "main", "Add \"login\"", "Line one\nline two", true);

    private void Answers(HttpStatusCode status, string body = "{}", params (string, string)[] headers) =>
        _hub.Answer = (_, _) => Task.FromResult(FakeGitHub.Json(body, status, headers));

    private async Task<HostException> FailsAsync() =>
        await Assert.ThrowsAsync<HostException>(() => _host.OpenAsync(Orchard, null, Token, Cancel));

    [Fact]
    public async Task SigningInSaysWhoseTheTokenIsAndWhatItReaches()
    {
        var access = await _host.SignInAsync("github.com", Token, Cancel);
        Assert.Equal(new(HostType.GitHub, "github.com", "octocat"), access.Account);
        Assert.Equal(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero), access.Expires);
        Assert.Equal(["acme/orchard", "octocat/orchard"], access.Repositories!);
        Assert.All(_hub.Requests, asked => Assert.Equal(("api.github.com", "https", Secret, "2022-11-28"),
            (asked.Address.Host, asked.Address.Scheme, asked.Token, asked.Version)));

        // A server of one's own has its API elsewhere.
        await _host.SignInAsync("git.example.com", Token, Cancel);
        Assert.Equal("https://git.example.com/api/v3/user", _hub.Requests[2].Address.AbsoluteUri);
    }

    [Fact]
    public async Task ThePagesFollowEachOther()
    {
        _hub.Answer = (asked, _) => Task.FromResult(asked.Address.Query.EndsWith("&page=2")
            ? FakeGitHub.Json($"[{FakeGitHub.Pull(1, "Old")}]", headers: ("Link", "<https://api.github.com/repositories/1/pulls?page=1>; rel=\"prev\""))
            : FakeGitHub.Json($"[{FakeGitHub.Pull(2, "New", from: "octocat/orchard")}]", headers: ("Link",
                "<https://api.github.com/repositories/1/pulls?state=open&page=2>; rel=\"next\", <https://api.github.com/repositories/1/pulls?page=2>; rel=\"last\"")));
        var first = await _host.OpenAsync(Orchard, null, Token, Cancel);
        var second = await _host.OpenAsync(Orchard, first.Next, Token, Cancel);
        Assert.Equal((2, 1, null), (first.Items.Single().Number, second.Items.Single().Number, second.Next));
        Assert.True(Fork.IsSame(first.Items[0].Source));
        Assert.Equal("/repos/acme/orchard/pulls?state=open&sort=created&direction=desc&per_page=20&page=2", _hub.Requests[1].Address.PathAndQuery);
    }

    [Theory]
    [InlineData("https://evil.example/repos/acme/orchard/pulls?page=2")]
    [InlineData("http://api.github.com/repos/acme/orchard/pulls?page=2")]
    [InlineData("https://api.github.com:444/repos/acme/orchard/pulls?page=2")]
    [InlineData("https://api.github.com@evil.example/pulls?page=2")]
    public async Task ALinkToAnotherHostIsNotFollowed(string next)
    {
        Answers(HttpStatusCode.OK, "[]", ("Link", $"<{next}>; rel=\"next\""));
        Assert.Equal(HostProblem.Moved, (await FailsAsync()).Problem);
        Assert.Single(_hub.Requests);
    }

    [Theory]
    [InlineData("https://evil.example/repos/acme/orchard/pulls")]
    [InlineData("//evil.example/x")]
    [InlineData("http://api.github.com/x")]
    [InlineData("https://github.com/login")]
    public async Task ARedirectElsewhereNeverGetsTheToken(string to)
    {
        Answers(HttpStatusCode.MovedPermanently, "", ("Location", to));
        Assert.Equal(HostProblem.Moved, (await FailsAsync()).Problem);
        Assert.Equal("api.github.com", Assert.Single(_hub.Requests).Address.Host);
    }

    [Fact]
    public async Task ARenamedRepositoryIsFoundButNothingIsSentOn()
    {
        _hub.Answer = (asked, _) => Task.FromResult(asked.Address.AbsolutePath.StartsWith("/repositories/", StringComparison.Ordinal)
            ? FakeGitHub.Json("""{"full_name":"acme/grove","default_branch":"trunk","parent":{"full_name":"upstream/grove"}}""")
            : FakeGitHub.Json("", HttpStatusCode.MovedPermanently, ("Location", "https://api.github.com/repositories/7")));
        var project = await _host.ProjectAsync(Orchard, Token, Cancel);
        Assert.Equal(("acme/grove", "trunk", "upstream/grove"), (project.Repository.Path, project.DefaultBranch, project.Parent!.Path));

        var failure = await Assert.ThrowsAsync<HostException>(() => _host.CreateAsync(Draft(), Token, Cancel));
        Assert.Equal((HostProblem.Moved, false), (failure.Problem, failure.MayHaveHappened));
        Assert.Single(_hub.Sent);

        // A circle ends.
        Answers(HttpStatusCode.Found, "", ("Location", "/repos/acme/orchard"));
        Assert.Equal(HostProblem.Moved, (await FailsAsync()).Problem);
    }

    [Fact]
    public async Task ReviewsAndChecksAreSummedUp()
    {
        var pull = new PullRequest(Orchard, 5, "", "") { SourceCommit = FakeGitHub.Commit };
        Assert.Equal(new(ReviewState.Approved, CheckState.Passed), await _host.StateAsync(pull, Token, Cancel));

        // The last word of each reviewer, and the worst check.
        _hub.Answer = (asked, _) => Task.FromResult(asked.Address.AbsolutePath switch
        {
            var path when path.EndsWith("/reviews") => FakeGitHub.Json("""
                [{"state":"CHANGES_REQUESTED","user":{"login":"sam"}},{"state":"APPROVED","user":{"login":"kim"}},
                 {"state":"APPROVED","user":{"login":"sam"}},{"state":"COMMENTED","user":{"login":"kim"}}]
                """),
            var path when path.EndsWith("/check-runs") => FakeGitHub.Json("""{"check_runs":[{"status":"in_progress"},{"status":"completed","conclusion":"success"}]}"""),
            _ => FakeGitHub.Json("""{"state":"failure","total_count":2}""")
        });
        Assert.Equal(new(ReviewState.Approved, CheckState.Failed), await _host.StateAsync(pull, Token, Cancel));

        // A token that may not read checks still shows the reviews.
        _hub.Answer = (asked, _) => Task.FromResult(asked.Address.AbsolutePath.Contains("/commits/")
            ? FakeGitHub.Json("""{"message":"Resource not accessible by personal access token"}""", HttpStatusCode.Forbidden) : FakeGitHub.Json("[]"));
        Assert.Equal(new(ReviewState.Waiting, CheckState.Unknown), await _host.StateAsync(pull with { AwaitsReview = true }, Token, Cancel));
    }

    [Fact]
    public async Task FailuresAreToldApart()
    {
        Answers(HttpStatusCode.Unauthorized, """{"message":"Bad credentials"}""");
        Assert.Equal(HostProblem.SignIn, (await FailsAsync()).Problem);

        var reset = DateTimeOffset.FromUnixTimeSeconds(1_900_000_000);
        Answers(HttpStatusCode.Forbidden, "{}", ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", "1900000000"));
        var used = await FailsAsync();
        Assert.Equal((HostProblem.RateLimited, reset), (used.Problem, used.RetryAt));

        Answers(HttpStatusCode.TooManyRequests, "{}", ("Retry-After", "60"));
        used = await FailsAsync();
        Assert.Equal(HostProblem.RateLimited, used.Problem);
        Assert.InRange(used.RetryAt!.Value - DateTimeOffset.UtcNow, TimeSpan.FromSeconds(50), TimeSpan.FromSeconds(61));

        Answers(HttpStatusCode.Forbidden, "{}", ("X-GitHub-SSO", "required; url=https://evil.example/sso"));
        var sso = await FailsAsync();
        Assert.Equal(HostProblem.SingleSignOn, sso.Problem);
        Assert.DoesNotContain("evil", sso.Message + sso.Said);

        // What it says is cleaned, and never repeats the token.
        Answers(HttpStatusCode.Forbidden, JsonSerializer.Serialize(new { message = $"No\u202E \u001b[1m{Secret} here\n" }));
        var forbidden = await FailsAsync();
        Assert.Equal((HostProblem.Forbidden, "No [1m… here"), (forbidden.Problem, forbidden.Said));

        Answers(HttpStatusCode.NotFound);
        Assert.Equal(HostProblem.NotFound, (await FailsAsync()).Problem);
        Answers(HttpStatusCode.BadGateway, "<html>");
        Assert.Equal(HostProblem.Unavailable, (await FailsAsync()).Problem);
        foreach (var odd in new[] { "<html>", "{}", "[{}]", "[{\"number\":-1}]", "[1]", "" })
        {
            Answers(HttpStatusCode.OK, odd);
            var unreadable = await FailsAsync();
            Assert.Equal(HostProblem.Unreadable, unreadable.Problem);
            Assert.Null(unreadable.InnerException);
        }
        _hub.Answer = (_, _) => throw new HttpRequestException(HttpRequestError.NameResolutionError, $"no such host {Secret}");
        var offline = await FailsAsync();
        Assert.Equal(HostProblem.Offline, offline.Problem);
        Assert.DoesNotContain(Secret, offline.ToString());
    }

    [Fact]
    public async Task HostileTextIsMadePlain()
    {
        Answers(HttpStatusCode.OK, $"[{FakeGitHub.Pull(3, "\\u202Eevil\\u0000\\n[click](javascript:x)" + new string('x', 5000), branch: "a\\u2066b", from: "../../user")}]");
        var pull = (await _host.OpenAsync(Orchard, null, Token, Cancel)).Items.Single();
        Assert.StartsWith("evil [click](javascript:x)", pull.Title);
        Assert.Equal((257, "ab", null), (pull.Title.Length, pull.SourceBranch, pull.Source));
    }

    [Fact]
    public async Task ItIsSentOnceToTheReviewedPlace()
    {
        var sending = 0;
        var made = await PullRequestCreation.CreateOnceAsync(_host, Draft(Fork), Token, () => sending++, Cancel);
        Assert.Equal((CreationOutcome.Created, 77, 1), (made.Outcome, made.Request!.Number, sending));
        // First a look whether there is one.
        Assert.Equal("GET /repos/acme/orchard/pulls?state=open&per_page=100&head=octocat%3Afeature%2Flogin&base=main", _hub.Requests[0].Line);
        var sent = Assert.Single(_hub.Sent);
        Assert.Equal("POST /repos/acme/orchard/pulls", sent.Line);
        using (var body = JsonDocument.Parse(sent.Body))
        {
            Assert.Equal(("octocat:feature/login", "main", "Add \"login\"", "Line one\nline two"),
                (body.RootElement.GetProperty("head").GetString(), body.RootElement.GetProperty("base").GetString(),
                    body.RootElement.GetProperty("title").GetString(), body.RootElement.GetProperty("body").GetString()));
            Assert.True(body.RootElement.GetProperty("draft").GetBoolean());
            Assert.False(body.RootElement.TryGetProperty("head_repo", out _));
        }

        // Two repositories of one owner need the name as well.
        await _host.CreateAsync(Draft(new(HostType.GitHub, "github.com", "acme/orchard-next")), Token, Cancel);
        Assert.Contains("\"head_repo\":\"orchard-next\"", _hub.Sent.Last().Body);
        await _host.CreateAsync(Draft(), Token, Cancel);
        Assert.Contains("\"head\":\"feature/login\"", _hub.Sent.Last().Body);
    }

    [Fact]
    public async Task OneThatIsThereIsNotMadeAgain()
    {
        // The same branch of another repository, another target and a deleted source are others.
        _hub.Open.AddRange([FakeGitHub.Pull(1, "Other", from: "octocat/orchard"), FakeGitHub.Pull(2, "Other", into: "next"),
            FakeGitHub.Pull(3, "Other", branch: "feature")]);
        Assert.Null(await _host.FindAsync(Draft(), Token, Cancel));
        _hub.Open.Add(FakeGitHub.Pull(4, "Mine"));
        var found = await PullRequestCreation.CreateOnceAsync(_host, Draft(), Token, () => Assert.Fail("sent"), Cancel);
        Assert.Equal((CreationOutcome.Existing, 4), (found.Outcome, found.Request!.Number));
        Assert.Empty(_hub.Sent);

        // Someone was quicker, between the look and the request.
        _hub.Open.Clear();
        _hub.Answer = (asked, _) =>
        {
            if (asked.Method == "GET") return Task.FromResult(_hub.Usual(asked));
            _hub.Open.Add(FakeGitHub.Pull(5, "Theirs"));
            return Task.FromResult(FakeGitHub.Json("""{"message":"Validation Failed","errors":[{"message":"A pull request already exists"}]}""", HttpStatusCode.UnprocessableEntity));
        };
        found = await PullRequestCreation.CreateOnceAsync(_host, Draft(), Token, null, Cancel);
        Assert.Equal((CreationOutcome.Existing, 5), (found.Outcome, found.Request!.Number));
        Assert.Single(_hub.Sent);
    }

    [Theory]
    // Whether it arrived, whether it can be asked, and what is said then.
    [InlineData(true, true, CreationOutcome.Created)]
    [InlineData(false, true, CreationOutcome.NotFound)]
    [InlineData(true, false, CreationOutcome.Unknown)]
    public async Task ALostAnswerIsLookedUpAndNeverSentAgain(bool arrives, bool answers, CreationOutcome outcome)
    {
        foreach (var way in new[] { "timeout", "cut", "gateway", "garbage", "cancel" })
        {
            using var hub = new FakeGitHub();
            using var host = new GitHubPullRequests(hub, TimeSpan.FromMilliseconds(way == "timeout" ? 200 : 30_000));
            using var stop = new CancellationTokenSource();
            hub.Answer = async (asked, token) =>
            {
                if (asked.Method == "GET")
                    return hub.Sent.Any() && !answers ? throw new HttpRequestException(HttpRequestError.ConnectionError) : hub.Usual(asked);
                if (arrives) hub.Usual(asked);
                if (way == "cancel") stop.Cancel();
                if (way is "timeout" or "cancel") await Task.Delay(Timeout.Infinite, token);
                return way switch
                {
                    "cut" => throw new HttpRequestException(HttpRequestError.ResponseEnded),
                    "gateway" => FakeGitHub.Json("", HttpStatusCode.GatewayTimeout),
                    _ => FakeGitHub.Json("<html>", HttpStatusCode.Created)
                };
            };
            var result = await PullRequestCreation.CreateOnceAsync(host, Draft(), Token, null, stop.Token);
            Assert.Equal((way, outcome), (way, result.Outcome));
            Assert.Equal(outcome == CreationOutcome.Created ? 77 : null, result.Request?.Number);
            Assert.Single(hub.Sent);
        }
    }

    [Fact]
    public async Task WithoutALookNothingIsSent()
    {
        _hub.Answer = (_, _) => throw new HttpRequestException(HttpRequestError.ConnectionError);
        await Assert.ThrowsAsync<HostException>(() => PullRequestCreation.CreateOnceAsync(_host, Draft(), Token, null, Cancel));
        Assert.Empty(_hub.Sent);
        // A refusal is certain.
        _hub.Answer = (asked, _) => Task.FromResult(asked.Method == "GET" ? FakeGitHub.Json("[]")
            : FakeGitHub.Json("""{"message":"Validation Failed","errors":[{"message":"No commits between main and feature/login"}]}""", HttpStatusCode.UnprocessableEntity));
        var refused = await Assert.ThrowsAsync<HostException>(() => PullRequestCreation.CreateOnceAsync(_host, Draft(), Token, null, Cancel));
        Assert.Equal((HostProblem.Refused, "Validation Failed. No commits between main and feature/login"), (refused.Problem, refused.Said));
    }
}
