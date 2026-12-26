using System.Net;
using System.Text;

namespace RepoLark.Tests;

// Stands in for the network. It keeps every request and answers from a function, so no test reaches a real host.
internal sealed class FakeGitHub : HttpMessageHandler
{
    public sealed record Asked(string Method, Uri Address, string? Token, string? Version, string Body)
    {
        public string Line => $"{Method} {Address.PathAndQuery}";
    }

    public const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private readonly List<Asked> _requests = [];
    public Func<Asked, CancellationToken, Task<HttpResponseMessage>> Answer { get; set; }

    public FakeGitHub() => Answer = (asked, _) => Task.FromResult(Usual(asked));

    public IReadOnlyList<Asked> Requests { get { lock (_requests) return _requests.ToArray(); } }
    public IEnumerable<Asked> Sent => Requests.Where(asked => asked.Method != "GET");

    // What the repository has. A pull request that is created is added.
    public List<string> Open { get; } = [];
    public string Repository { get; set; } = """{"full_name":"acme/orchard","default_branch":"main"}""";

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers) response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    public static string Pull(int number, string title, string branch = "feature/login", string from = "acme/orchard", string into = "main",
        string more = "") => $$"""
        {"number":{{number}},"title":"{{title}}","user":{"login":"octocat"},"draft":false,"html_url":"https://evil.example/{{number}}",
         "head":{"ref":"{{branch}}","sha":"{{Commit}}","repo":{"full_name":"{{from}}"} },"base":{"ref":"{{into}}"},"requested_reviewers":[]{{more}} }
        """;

    public HttpResponseMessage Usual(Asked asked)
    {
        var path = asked.Address.AbsolutePath.Replace("/api/v3", "");
        if (asked.Method == "POST")
        {
            var made = Pull(77, "Made");
            lock (_requests) Open.Add(made);
            return Json(made, HttpStatusCode.Created);
        }
        if (path == "/user") return Json("""{"login":"octocat"}""", headers: ("github-authentication-token-expiration", "2027-03-01 12:00:00 UTC"));
        if (path == "/user/repos") return Json("""[{"full_name":"acme/orchard"},{"full_name":"octocat/orchard"}]""");
        if (path.EndsWith("/reviews")) return Json("""[{"state":"APPROVED","user":{"login":"sam"}}]""");
        if (path.EndsWith("/check-runs")) return Json("""{"total_count":1,"check_runs":[{"status":"completed","conclusion":"success"}]}""");
        if (path.EndsWith("/status")) return Json("""{"state":"pending","total_count":0}""");
        if (path.EndsWith("/pulls")) lock (_requests) return Json($"[{string.Join(',', Open)}]");
        return Json(Repository);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var asked = new Asked(request.Method.Method, request.RequestUri!, request.Headers.Authorization?.Parameter,
            request.Headers.TryGetValues("X-GitHub-Api-Version", out var version) ? version.Single() : null,
            request.Content == null ? "" : await request.Content.ReadAsStringAsync(token));
        lock (_requests) _requests.Add(asked);
        return await Answer(asked, token);
    }
}
