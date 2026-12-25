using System.Net;
using System.Text;
using System.Text.Json;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

// The answers are made up here. Nothing is ever asked of Azure DevOps.
public sealed class AzurePullRequestTests : IDisposable
{
    private const string Secret = "azure_pat_do_not_show_me";
    private const string Contoso = "dev.azure.com/contoso";
    private static readonly HostToken Token = HostToken.Parse(Secret)!;
    private static readonly HostedRepository Orchard = HostedRepository.Azure("contoso", "Fruit Trees", "orchard")!;
    private static readonly HostedRepository Fork = HostedRepository.Azure("contoso", "Fruit Trees", "orchard.ana")!;

    private readonly FakeAzure _hub = new();
    private readonly AzurePullRequests _host;

    public AzurePullRequestTests() => _host = new(_hub, TimeSpan.FromSeconds(30));
    public void Dispose() => _host.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static PullRequestDraft Draft(HostedRepository? from = null) =>
        new(from ?? Orchard, "feature/login", FakeAzure.Commit, Orchard, "main", "Add \"login\"", "Line one\nline two", true)
            { Reviewers = [new(FakeAzure.Ana, "Ana", null)] };

    private void Answers(Func<HttpResponseMessage> answer) => _hub.Answer = (_, _) => Task.FromResult(answer());
    private void Answers(HttpStatusCode status, string body = "{}", params (string, string)[] headers) => Answers(() => FakeAzure.Json(body, status, headers));

    private async Task<HostException> FailsAsync() =>
        await Assert.ThrowsAsync<HostException>(() => _host.OpenAsync(Orchard, null, Token, Cancel));

    [Fact]
    public async Task EachOrganizationIsAskedWithItsOwnToken()
    {
        var access = await _host.SignInAsync(Contoso, Token, Cancel);
        Assert.Equal(new(HostType.AzureDevOps, Contoso, "ana@contoso.example"), access.Account);
        Assert.Equal((null, false), (access.Expires, access.More));
        Assert.Equal(["Fruit Trees/orchard", "Garden/tools"], access.Repositories!);
        await _host.OpenAsync(HostedRepository.Azure("Fabrikam", "Fruit Trees", "orchard")!, null, HostToken.Parse("other")!, Cancel);
        Assert.Equal([("/contoso/", Secret), ("/contoso/", Secret), ("/fabrikam/", "other")],
            _hub.Requests.Select(asked => (asked.Address.Segments[0] + asked.Address.Segments[1], asked.Token)));
        Assert.All(_hub.Requests, asked =>
        {
            Assert.Equal(("dev.azure.com", "https", "Basic"), (asked.Address.Host, asked.Address.Scheme, asked.Scheme));
            Assert.Matches("[?&]api-version=7\\.1(-preview\\.1)?$", asked.Address.Query);
            Assert.DoesNotContain(Secret, asked.Address.AbsoluteUri);
        });
        // Not an organization, so nothing is asked.
        await Assert.ThrowsAsync<HostException>(() => _host.SignInAsync("evil.example", Token, Cancel));
        Assert.Equal(3, _hub.Requests.Count);
    }

    [Fact]
    public async Task SigningInWithoutLeaveToReadCodeSaysSo()
    {
        _hub.Answer = (asked, _) => Task.FromResult(asked.Path.EndsWith("/repositories") ? FakeAzure.Json("", HttpStatusCode.Unauthorized) : _hub.Usual(asked));
        Assert.Null((await _host.SignInAsync(Contoso, Token, Cancel)).Repositories);
        // An answer to nobody in particular.
        Answers(HttpStatusCode.OK, """{"authenticatedUser":{"id":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","providerDisplayName":"Anonymous"}}""");
        Assert.Equal(HostProblem.SignIn, (await Assert.ThrowsAsync<HostException>(() => _host.SignInAsync(Contoso, Token, Cancel))).Problem);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, null, HostProblem.SignIn)]
    [InlineData(HttpStatusCode.NonAuthoritativeInformation, null, HostProblem.SignIn)]
    [InlineData(HttpStatusCode.Found, "https://spsprodcus1.vssps.visualstudio.com/_signin?realm=dev.azure.com", HostProblem.SignIn)]
    [InlineData(HttpStatusCode.Found, "/contoso/_signin", HostProblem.SignIn)]
    [InlineData(HttpStatusCode.Found, "https://login.microsoftonline.com/common", HostProblem.SignIn)]
    [InlineData(HttpStatusCode.Found, "https://evil.example/x", HostProblem.Moved)]
    [InlineData(HttpStatusCode.TemporaryRedirect, "//evil.example/x", HostProblem.Moved)]
    [InlineData(HttpStatusCode.MovedPermanently, "http://dev.azure.com/contoso/_signin", HostProblem.Moved)]
    [InlineData(HttpStatusCode.MovedPermanently, "https://dev.azure.com/fabrikam", HostProblem.Moved)]
    [InlineData(HttpStatusCode.MovedPermanently, null, HostProblem.Moved)]
    public async Task ASignInPageIsNotReadAndNoRedirectIsFollowed(HttpStatusCode status, string? to, HostProblem problem)
    {
        Answers(() => FakeAzure.SignInPage(status, to));
        Assert.Equal(problem, (await FailsAsync()).Problem);
        Assert.Equal("dev.azure.com", Assert.Single(_hub.Requests).Address.Host);
        // The same when it is sent. It did not get past the door, so nothing happened.
        var failure = await Assert.ThrowsAsync<HostException>(() => _host.CreateAsync(Draft(), Token, Cancel));
        Assert.Equal((problem, false), (failure.Problem, failure.MayHaveHappened));
        Assert.Single(_hub.Sent);
    }

    [Fact]
    public async Task ThePagesFollowEachOther()
    {
        var all = Enumerable.Range(1, 45).Reverse().Select(number => FakeAzure.Pull(number, "One")).ToArray();
        _hub.Answer = (asked, _) =>
        {
            var query = asked.Address.Query.TrimStart('?').Split('&').Select(part => part.Split('=')).ToDictionary(part => part[0], part => part[1]);
            return Task.FromResult(FakeAzure.Json(FakeAzure.List(all.Skip(int.Parse(query["$skip"])).Take(int.Parse(query["$top"])))));
        };
        var (numbers, next, pages) = (new List<int>(), (string?)null, 0);
        do
        {
            var page = await _host.OpenAsync(Orchard, next, Token, Cancel);
            numbers.AddRange(page.Items.Select(item => item.Number));
            (next, pages) = (page.Next, pages + 1);
        } while (next != null);
        Assert.Equal(3, pages);
        Assert.Equal(Enumerable.Range(1, 45).Reverse(), numbers);
        Assert.StartsWith("GET /contoso/Fruit%20Trees/_apis/git/repositories/orchard/pullrequests?searchCriteria.status=active&", _hub.Requests[0].Line);
    }

    [Fact]
    public async Task ReviewersPoliciesAndPipelinesAreSummedUp()
    {
        async Task<PullRequest> Read(params string[] reviewers)
        {
            _hub.Open.Clear();
            _hub.Open.Add(FakeAzure.Pull(5, "One", string.Join(',', reviewers)));
            return (await _host.OpenAsync(Orchard, null, Token, Cancel)).Items.Single();
        }

        var pull = await Read(FakeAzure.Reviewer("Ana", 10, required: true), FakeAzure.Reviewer("Fruit Team", 0, id: FakeAzure.Team));
        Assert.Equal([new("Ana", true, ReviewerVote.Approved), new("Fruit Team", false, ReviewerVote.Waiting)], pull.Reviewers!);
        var state = await _host.StateAsync(pull, Token, Cancel);
        // Two are asked for, and one approved.
        Assert.Equal((ReviewState.Waiting, CheckState.Passed), (state.Review, state.Checks));
        Assert.Equal([new("Build validation", CheckState.Passed, true, 41), new("Minimum number of reviewers", CheckState.Running, true, null),
            new("Nightly", CheckState.Passed, false, 42)], state.Policies!);
        Assert.Contains(_hub.Requests, asked => asked.Address.Query.Contains($"artifactId=vstfs%3A%2F%2F%2FCodeReview%2FCodeReviewId%2F{FakeAzure.ProjectId}%2F5&"));
        Assert.Contains(_hub.Requests, asked => asked.Address.Query.Contains($"repositoryId={FakeAzure.RepositoryId}&") && asked.Address.Query.Contains("refs/pull/5/merge"));

        _hub.Policies = "";
        Assert.Equal(ReviewState.Approved, (await _host.StateAsync(pull, Token, Cancel)).Review);
        foreach (var (vote, review) in new[] { (-5, ReviewState.ChangesRequested), (-10, ReviewState.ChangesRequested), (0, ReviewState.Waiting), (5, ReviewState.Approved) })
            Assert.Equal(review, (await _host.StateAsync(await Read(FakeAzure.Reviewer("Ana", vote)), Token, Cancel)).Review);
        Assert.Equal(ReviewState.None, (await _host.StateAsync(await Read(), Token, Cancel)).Review);

        _hub.Policies = FakeAzure.Policy("Status", "rejected", "cbdc66da-9728-4af8-aada-9a5a32e4a226");
        _hub.Builds = FakeAzure.Build(9, 1, "CI", "inProgress", "none");
        Assert.Equal(CheckState.Failed, (await _host.StateAsync(pull, Token, Cancel)).Checks);
        _hub.Policies = "";
        Assert.Equal(CheckState.Running, (await _host.StateAsync(pull, Token, Cancel)).Checks);
        _hub.Builds = "";
        Assert.Equal(CheckState.None, (await _host.StateAsync(pull, Token, Cancel)).Checks);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NonAuthoritativeInformation)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task WithoutLeaveForPipelinesOrPoliciesTheRestIsShown(HttpStatusCode status)
    {
        _hub.Open.Add(FakeAzure.Pull(5, "One", FakeAzure.Reviewer("Ana", 10)));
        var pull = (await _host.OpenAsync(Orchard, null, Token, Cancel)).Items.Single();
        string[] hidden = ["/build/builds"];
        _hub.Answer = (asked, _) => Task.FromResult(hidden.Any(asked.Path.EndsWith) ? FakeAzure.Json("{}", status) : _hub.Usual(asked));
        var state = await _host.StateAsync(pull, Token, Cancel);
        Assert.Equal((CheckState.Unknown, 41), (state.Checks, state.Policies![0].Build));
        // A failure is known all the same.
        _hub.Policies = FakeAzure.Policy("Build", "rejected", "0609b952-1397-4640-95ec-e00a01b2c241");
        Assert.Equal(CheckState.Failed, (await _host.StateAsync(pull, Token, Cancel)).Checks);
        hidden = ["/build/builds", "/policy/evaluations"];
        state = await _host.StateAsync(pull, Token, Cancel);
        Assert.Equal((ReviewState.Approved, CheckState.Unknown, null), (state.Review, state.Checks, state.Policies));
    }

    [Fact]
    public async Task PipelinesComeInPagesThatEnd()
    {
        _hub.Open.Add(FakeAzure.Pull(5, "One"));
        var pull = (await _host.OpenAsync(Orchard, null, Token, Cancel)).Items.Single();
        _hub.Policies = "";
        _hub.Answer = (asked, _) => Task.FromResult(!asked.Path.EndsWith("/builds") ? _hub.Usual(asked)
            : asked.Address.Query.Contains("continuationToken=a%26b") ? FakeAzure.Json(FakeAzure.List(FakeAzure.Build(2, 2, "Second", result: "failed")))
            : FakeAzure.Json(FakeAzure.List(FakeAzure.Build(1, 1, "First")), headers: ("x-ms-continuationtoken", "a&b")));
        var state = await _host.StateAsync(pull, Token, Cancel);
        Assert.Equal((CheckState.Failed, 2), (state.Checks, state.Policies!.Count));

        var page = 0;
        _hub.Answer = (asked, _) => Task.FromResult(!asked.Path.EndsWith("/builds") ? _hub.Usual(asked)
            : FakeAzure.Json(FakeAzure.List(FakeAzure.Build(1, 1, "First")), headers: ("x-ms-continuationtoken", $"{++page}")));
        Assert.Equal(CheckState.Unknown, (await _host.StateAsync(pull, Token, Cancel)).Checks);
        Assert.Equal(5, page);
    }

    [Fact]
    public async Task FailuresAreToldApart()
    {
        // A project the account may not see looks like one that is not there.
        Answers(HttpStatusCode.NotFound, """{"message":"TF200016: The following project does not exist: Fruit Trees."}""");
        var failure = await FailsAsync();
        Assert.Equal(HostProblem.NotFound, failure.Problem);
        Assert.StartsWith("TF200016", failure.Said);

        var proof = Convert.ToBase64String(Encoding.ASCII.GetBytes(":" + Secret));
        Answers(HttpStatusCode.Forbidden, JsonSerializer.Serialize(new { message = $"No\u202E {Secret} {proof} here\n" }));
        failure = await FailsAsync();
        Assert.Equal((HostProblem.Forbidden, "No … … here"), (failure.Problem, failure.Said));

        Answers(HttpStatusCode.TooManyRequests, "{}", ("Retry-After", "60"));
        failure = await FailsAsync();
        Assert.Equal(HostProblem.RateLimited, failure.Problem);
        Assert.InRange(failure.RetryAt!.Value - DateTimeOffset.UtcNow, TimeSpan.FromSeconds(50), TimeSpan.FromSeconds(61));
        Answers(HttpStatusCode.ServiceUnavailable, "<html>");
        Assert.Equal(HostProblem.Unavailable, (await FailsAsync()).Problem);
        foreach (var odd in new[] { "<html>", "{}", "[]", """{"value":1}""", """{"value":[{}]}""", """{"value":[{"pullRequestId":0}]}""", "" })
        {
            Answers(HttpStatusCode.OK, odd);
            Assert.Equal((odd, HostProblem.Unreadable), (odd, (await FailsAsync()).Problem));
        }
        Answers(() => FakeAzure.SignInPage(HttpStatusCode.OK));
        Assert.Equal(HostProblem.Unreadable, (await FailsAsync()).Problem);
        _hub.Answer = (_, _) => throw new HttpRequestException(HttpRequestError.NameResolutionError, $"no such host {Secret}");
        failure = await FailsAsync();
        Assert.Equal(HostProblem.Offline, failure.Problem);
        Assert.DoesNotContain(Secret, failure.ToString());
    }

    [Fact]
    public async Task HostileTextIsMadePlain()
    {
        _hub.Open.Add(FakeAzure.Pull(3, "\\u202Eevil\\u0000\\n[click](javascript:x)" + new string('x', 5000), FakeAzure.Reviewer("\\u202EAna\\n(required) approved", 0),
            branch: "a\\u2066b", more: $$""","forkSource":{"repository":{{FakeAzure.Named("../..", "x")}} }"""));
        var pull = (await _host.OpenAsync(Orchard, null, Token, Cancel)).Items.Single();
        Assert.StartsWith("evil [click](javascript:x)", pull.Title);
        Assert.Equal((257, "ab", null, "Ana (required) approved"), (pull.Title.Length, pull.SourceBranch, pull.Source, pull.Reviewers![0].Name));
        _hub.Policies = FakeAzure.Policy("\\u202Emoc\\n", "approved", "x", -4);
        _hub.Builds = "";
        Assert.Equal("moc", (await _host.StateAsync(pull, Token, Cancel)).Policies!.Single().Name);
        // Identifiers go into addresses, so they have to be some.
        _hub.Open[0] = _hub.Open[0].Replace(FakeAzure.ProjectId, "../../x?");
        Assert.Null((await _host.OpenAsync(Orchard, null, Token, Cancel)).Items.Single().Key);
    }

    [Fact]
    public async Task WhoToAskComesFromEarlierPullRequests()
    {
        _hub.Open.AddRange([
            FakeAzure.Pull(1, "One", string.Join(',', FakeAzure.Reviewer("Ana", 10), FakeAzure.Reviewer("Fruit Team", 0, id: FakeAzure.Team, account: "vstfs:///Classification/x"))),
            FakeAzure.Pull(2, "Two", string.Join(',', FakeAzure.Reviewer("Ana", 0), FakeAzure.Reviewer("Odd", 0, id: "../x"),
                FakeAzure.Reviewer("Robot", 0, id: Guid.NewGuid().ToString()).Replace("\"vote\"", "\"descriptor\":\"svc.x\",\"vote\"")))]);
        var people = await ((IPullRequestHost)_host).ReviewersAsync(Orchard, Token, Cancel);
        Assert.Equal(["Ana", "Bo", "Fruit Team"], people!.Select(person => person.Name));
        Assert.Equal((FakeAzure.Ana, "ana@contoso.example", null), (people![0].Id, people[0].Account, people[2].Account));
        Assert.All(_hub.Requests, asked => Assert.Contains("/_apis/git/", asked.Path));
    }

    [Fact]
    public async Task ItIsSentOnceToTheReviewedPlace()
    {
        var made = await PullRequestCreation.CreateOnceAsync(_host, Draft(), Token, null, Cancel);
        Assert.Equal((CreationOutcome.Created, 77), (made.Outcome, made.Request!.Number));
        Assert.Contains("searchCriteria.sourceRefName=refs%2Fheads%2Ffeature%2Flogin&searchCriteria.targetRefName=refs%2Fheads%2Fmain", _hub.Requests[0].Line);
        var sent = Assert.Single(_hub.Sent);
        Assert.Equal("POST /contoso/Fruit%20Trees/_apis/git/repositories/orchard/pullrequests?api-version=7.1", sent.Line);
        using (var body = JsonDocument.Parse(sent.Body))
        {
            string? Text(string name) => body.RootElement.GetProperty(name).GetString();
            Assert.Equal(("refs/heads/feature/login", "refs/heads/main", "Add \"login\"", "Line one\nline two"),
                (Text("sourceRefName"), Text("targetRefName"), Text("title"), Text("description")));
            Assert.True(body.RootElement.GetProperty("isDraft").GetBoolean());
            Assert.Equal(FakeAzure.Ana, body.RootElement.GetProperty("reviewers")[0].GetProperty("id").GetString());
            Assert.False(body.RootElement.TryGetProperty("forkSource", out _));
        }

        // From a fork, which is another source although the branch has the same name.
        _hub.Answer = (asked, _) => Task.FromResult(asked.Path.EndsWith("/orchard.ana")
            ? FakeAzure.Json(FakeAzure.Named("Fruit Trees", "orchard.ana", $$""","isFork":true,"parentRepository":{{_hub.Repository}}""", FakeAzure.Team)) : _hub.Usual(asked));
        Assert.True(Orchard.IsSame((await _host.ProjectAsync(Fork, Token, Cancel)).Parent));
        made = await PullRequestCreation.CreateOnceAsync(_host, Draft(Fork), Token, null, Cancel);
        Assert.Equal(CreationOutcome.Created, made.Outcome);
        Assert.True(Fork.IsSame(made.Request!.Source));
        Assert.Equal("/contoso/Fruit Trees/_apis/git/repositories/orchard/pullrequests", _hub.Sent.Last().Path);
        Assert.Contains($"\"forkSource\":{{\"name\":\"refs/heads/feature/login\",\"repository\":{{\"id\":\"{FakeAzure.Team}\"}}}}", _hub.Sent.Last().Body);

        // Nothing goes from one organization to another.
        await Assert.ThrowsAsync<HostException>(() => _host.CreateAsync(Draft(HostedRepository.Azure("fabrikam", "Fruit Trees", "orchard")), Token, Cancel));
        Assert.Equal(2, _hub.Sent.Count());
    }

    [Fact]
    public async Task OneThatIsThereIsNotMadeAgain()
    {
        _hub.Open.AddRange([FakeAzure.Pull(1, "Other", into: "next"), FakeAzure.Pull(2, "Other", branch: "feature"),
            FakeAzure.Pull(3, "Other", more: $$""","forkSource":{"repository":{{FakeAzure.Named("Fruit Trees", "orchard.ana")}} }""")]);
        Assert.Null(await _host.FindAsync(Draft(), Token, Cancel));
        // Someone was quicker, between the look and the request.
        _hub.Answer = (asked, _) =>
        {
            if (asked.Method == "GET") return Task.FromResult(_hub.Usual(asked));
            _hub.Open.Add(FakeAzure.Pull(5, "Theirs"));
            return Task.FromResult(FakeAzure.Json("""{"message":"TF401179: An active pull request for the source and target branch already exists."}""", HttpStatusCode.Conflict));
        };
        var found = await PullRequestCreation.CreateOnceAsync(_host, Draft(), Token, null, Cancel);
        Assert.Equal((CreationOutcome.Existing, 5), (found.Outcome, found.Request!.Number));
        found = await PullRequestCreation.CreateOnceAsync(_host, Draft(), Token, () => Assert.Fail("sent"), Cancel);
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
        foreach (var way in new[] { "timeout", "cut", "gateway", "garbage", "page", "cancel" })
        {
            using var hub = new FakeAzure();
            using var host = new AzurePullRequests(hub, TimeSpan.FromMilliseconds(way == "timeout" ? 200 : 30_000));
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
                    "gateway" => FakeAzure.Json("", HttpStatusCode.GatewayTimeout),
                    "page" => FakeAzure.SignInPage(HttpStatusCode.OK),
                    _ => FakeAzure.Json("<html>", HttpStatusCode.Created)
                };
            };
            var result = await PullRequestCreation.CreateOnceAsync(host, Draft(), Token, null, stop.Token);
            Assert.Equal((way, outcome), (way, result.Outcome));
            Assert.Single(hub.Sent);
        }
    }

    [Fact]
    public async Task AnAccountOfAnOrganizationIsSavedWithoutItsToken()
    {
        var folder = Directory.CreateTempSubdirectory("repolark-accounts-");
        try
        {
            var file = Path.Combine(folder.FullName, "settings.json");
            var settings = new AppSettings
            {
                Accounts = new([new(HostType.AzureDevOps, Contoso, "ana@contoso.example"), new(HostType.AzureDevOps, "dev.azure.com/fabrikam", "ana@contoso.example")])
            };
            await new JsonSettingsStore(file).SaveAsync(settings);
            Assert.Equal(settings.Accounts, new JsonSettingsStore(file).Load().Accounts);
            File.WriteAllText(file, """
                {"Accounts":[{"Type":"AzureDevOps","Host":"dev.azure.com","Login":"x"},{"Type":"GitHub","Host":"dev.azure.com/contoso","Login":"x"},
                 {"Type":"AzureDevOps","Host":"evil.example/contoso","Login":"x"}]}
                """);
            Assert.Empty(new JsonSettingsStore(file).Load().Accounts);
        }
        finally { folder.Delete(recursive: true); }
    }
}
