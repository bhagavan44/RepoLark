using System.Net;
using System.Text;

namespace RepoLark.Tests;

// Stands in for Azure DevOps, as FakeGitHub does for GitHub. No test reaches the real one.
internal sealed class FakeAzure : HttpMessageHandler
{
    public sealed record Asked(string Method, Uri Address, string? Scheme, string? Proof, string Body)
    {
        // The token as it was typed. The user name before it has to be empty.
        public string? Token => Proof == null ? null : Encoding.ASCII.GetString(Convert.FromBase64String(Proof)) is [':', .. var token] ? token : "(a user name)";
        public string Path => Uri.UnescapeDataString(Address.AbsolutePath);
        public string Line => $"{Method} {Address.PathAndQuery}";
    }

    public const string Commit = "0123456789abcdef0123456789abcdef01234567";
    public const string ProjectId = "11111111-1111-1111-1111-111111111111";
    public const string RepositoryId = "22222222-2222-2222-2222-222222222222";
    public const string Ana = "33333333-3333-3333-3333-333333333333";
    public const string Team = "44444444-4444-4444-4444-444444444444";

    private readonly List<Asked> _requests = [];
    public Func<Asked, CancellationToken, Task<HttpResponseMessage>> Answer { get; set; }

    public FakeAzure() => Answer = (asked, _) => Task.FromResult(Usual(asked));

    public IReadOnlyList<Asked> Requests { get { lock (_requests) return _requests.ToArray(); } }
    public IEnumerable<Asked> Sent => Requests.Where(asked => asked.Method != "GET");

    // What the repository has. A pull request that is created is added.
    public List<string> Open { get; } = [];
    public string Repository { get; set; } = Named("Fruit Trees", "orchard");
    public string Policies { get; set; } = $"{Policy("Build validation", "approved", "0609b952-1397-4640-95ec-e00a01b2c241", 41, 7)},{Policy("Minimum number of reviewers", "running", "fa4e907d-c16b-4a4c-9dfa-4906e5d171dd")}";
    public string Builds { get; set; } = $"{Build(41, 7, "Orchard CI")},{Build(42, 8, "Nightly")}";

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers) response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    // What someone gets who is not signed in.
    public static HttpResponseMessage SignInPage(HttpStatusCode status = HttpStatusCode.NonAuthoritativeInformation, string? to = null)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent("<html>{\"value\":[]}</html>", Encoding.UTF8, "text/html") };
        if (to != null) response.Headers.TryAddWithoutValidation("Location", to);
        return response;
    }

    public static string List(params IEnumerable<string> items) => $$"""{"count":1,"value":[{{string.Join(',', items)}}]}""";

    public static string Named(string project, string name, string more = "", string id = RepositoryId) => $$"""
        {"id":"{{id}}","name":"{{name}}","project":{"id":"{{ProjectId}}","name":"{{project}}"},"defaultBranch":"refs/heads/main"{{more}} }
        """;

    public static string Reviewer(string name, int vote, bool required = false, string id = Ana, string account = "ana@contoso.example") => $$"""
        {"id":"{{id}}","displayName":"{{name}}","uniqueName":"{{account}}","vote":{{vote}},"isRequired":{{(required ? "true" : "false")}} }
        """;

    public static string Policy(string name, string status, string kind, int? build = null, int? definition = null) => $$"""
        {"status":"{{status}}","configuration":{"isEnabled":true,"isBlocking":true,"isDeleted":false,"type":{"id":"{{kind}}","displayName":"{{name}}"},
         "settings":{ {{(definition == null ? "" : $"\"buildDefinitionId\":{definition}")}} } },"context":{{(build == null ? "null" : $$"""{"buildId":{{build}}}""")}} }
        """;

    public static string Build(int id, int definition, string name, string status = "completed", string result = "succeeded") => $$"""
        {"id":{{id}},"status":"{{status}}","result":"{{result}}","definition":{"id":{{definition}},"name":"{{name}}"},"url":"https://evil.example"}
        """;

    public static string Pull(int number, string title, string reviewers = "", string branch = "feature/login", string into = "main", string more = "") => $$"""
        {"pullRequestId":{{number}},"title":"{{title}}","createdBy":{"id":"55555555-5555-5555-5555-555555555555","displayName":"Bo","uniqueName":"bo@contoso.example"},
         "isDraft":false,"url":"https://evil.example/{{number}}","sourceRefName":"refs/heads/{{branch}}","targetRefName":"refs/heads/{{into}}",
         "lastMergeSourceCommit":{"commitId":"{{Commit}}"},"repository":{{Named("Fruit Trees", "orchard")}},"reviewers":[{{reviewers}}]{{more}} }
        """;

    public HttpResponseMessage Usual(Asked asked)
    {
        var path = asked.Path;
        if (asked.Method == "POST")
        {
            var made = Pull(77, "Made", more: asked.Body.Contains("forkSource") ? $$""","forkSource":{"repository":{{Named("Fruit Trees", "orchard.ana")}} }""" : "");
            lock (_requests) Open.Add(made);
            return Json(made, HttpStatusCode.Created);
        }
        if (path.EndsWith("/_apis/connectionData"))
            return Json($$$"""{"authenticatedUser":{"id":"{{{Ana}}}","providerDisplayName":"Ana","properties":{"Account":{"$type":"System.String","$value":"ana@contoso.example"} } } }""");
        if (path.EndsWith("/_apis/git/repositories")) return Json(List(Repository, Named("Garden", "tools")));
        if (path.EndsWith("/policy/evaluations")) return Json(List(Policies));
        if (path.EndsWith("/build/builds")) return Json(List(Builds));
        if (path.EndsWith("/pullrequests")) lock (_requests) return Json(List(Open));
        return Json(Repository);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var asked = new Asked(request.Method.Method, request.RequestUri!, request.Headers.Authorization?.Scheme, request.Headers.Authorization?.Parameter,
            request.Content == null ? "" : await request.Content.ReadAsStringAsync(token));
        lock (_requests) _requests.Add(asked);
        return await Answer(asked, token);
    }
}
