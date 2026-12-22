using System.Diagnostics;
using System.Text.Json.Nodes;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class WorkflowStoreTests : IDisposable
{
    // The example in the spec, so the file keeps the shape a team was told about.
    private const string Example = """
        {
          "version": 1,
          "workflows": [
            {
              "id": "b0c7",
              "name": "Test environments",
              "stages": [
                { "id": "s1", "branch": "dev", "flagAfterDays": 14 },
                { "id": "s2", "branch": "qa", "flagAfterDays": 7 },
                { "id": "s3", "branch": "main", "flagAfterDays": 14 }
              ],
              "moveBy": "reviewRequest",
              "commitTitles": "conventional",
              "release": { "enabled": true, "tagFormat": "v{major}.{minor}.{patch}" }
            }
          ]
        }
        """;

    private static readonly Workflow Spec = new("b0c7", "Test environments",
        [new("s1", "dev", 14), new("s2", "qa", 7), new("s3", "main", 14)])
    {
        Release = new(true, "v{major}.{minor}.{patch}")
    };

    private static readonly Workflow Other = new("d1", "Développement → production", [new("s1", "release/*", 0)])
    {
        MoveBy = MoveBy.DirectMerge, CommitTitles = CommitTitles.Any
    };

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-");

    private string Workflows => Path.Combine(_root.FullName, "nested", "workflows.json");
    private string Shared => Path.Combine(_root.FullName, "shared.json");

    public void Dispose() => _root.Delete(recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<string> Refusal(string content)
    {
        await File.WriteAllTextAsync(Shared, content, Token);
        return (await Assert.ThrowsAsync<InvalidDataException>(() => JsonWorkflowStore.ImportAsync(Shared))).Message;
    }

    [Fact]
    public async Task TheSpecsExampleIsReadAndWrittenAsItIs()
    {
        await File.WriteAllTextAsync(Shared, Example, Token);
        var read = await JsonWorkflowStore.ImportAsync(Shared);
        Assert.Equal(Spec, Assert.Single(read));
        await JsonWorkflowStore.ExportAsync(Shared, read);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Example), JsonNode.Parse(await File.ReadAllTextAsync(Shared, Token))));
    }

    [Fact]
    public async Task SavedWorkflowsAreReadBack()
    {
        var store = new JsonWorkflowStore(Workflows);
        Assert.Empty(store.Load());
        await store.SaveAsync([Spec, Other]);
        Assert.Equal([Spec, Other], new JsonWorkflowStore(Workflows).Load());
        Assert.Contains("Développement → production", await File.ReadAllTextAsync(Workflows, Token));
        Assert.Equal([Workflows], Directory.GetFiles(Path.GetDirectoryName(Workflows)!));
        await store.SaveAsync([]);
        Assert.Empty(store.Load());
    }

    [Fact]
    public async Task AWorkflowThatCannotBeUsedIsNotSaved()
    {
        var store = new JsonWorkflowStore(Workflows);
        await store.SaveAsync([Spec]);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.SaveAsync([Spec, Other with { Name = Spec.Name }]));
        Assert.Equal("Two workflows are called Test environments.", error.Message);
        Assert.Equal([Spec], store.Load());
    }

    [Fact]
    public async Task ASavedWorkflowThatIsWrongDoesNotStopOthersBeingSaved()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Workflows)!);
        await File.WriteAllTextAsync(Workflows, Example.Replace("\"qa\"", "\"two words\""), Token);
        var store = new JsonWorkflowStore(Workflows);
        var broken = Assert.Single(store.Load());
        await store.SaveAsync([broken, Other]);
        Assert.Equal([broken, Other], store.Load());
    }

    [Theory]
    [InlineData("{ \"version\": 1, \"workflows\": ")]
    [InlineData("[1]")]
    [InlineData("{ \"version\": 2, \"workflows\": [] }")]
    [InlineData("{ \"workflows\": [] }")]
    public async Task AFileThatCannotBeReadIsKeptBeforeItIsReplaced(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Workflows)!);
        await File.WriteAllTextAsync(Workflows, content, Token);
        var store = new JsonWorkflowStore(Workflows);
        Assert.Empty(store.Load());
        await store.SaveAsync([Spec]);
        Assert.Equal(content, await File.ReadAllTextAsync(Workflows + ".damaged", Token));
    }

    [Fact]
    public async Task OneUnreadableWorkflowDoesNotTakeTheOthersWithIt()
    {
        var values = JsonNode.Parse(Example)!;
        var list = values["workflows"]!.AsArray();
        list.Add(7);
        var wrong = list[0]!.DeepClone();
        (wrong["id"], wrong["name"], wrong["stages"]![0]!["branch"]) = ("x", "Half typed", "");
        list.Add(wrong);
        Directory.CreateDirectory(Path.GetDirectoryName(Workflows)!);
        await File.WriteAllTextAsync(Workflows, values.ToJsonString(), Token);

        var read = new JsonWorkflowStore(Workflows).Load();
        // One with a wrong value is kept, to be fixed. What is not a workflow at all is only in the copy.
        Assert.Equal(["Test environments", "Half typed"], read.Select(workflow => workflow.Name));
        Assert.True(File.Exists(Workflows + ".damaged"));
    }

    [Theory]
    [InlineData("\"version\": 1", "\"version\": 2", "The file is version 2. This RepoLark reads version 1.")]
    [InlineData("\"name\": \"Test environments\"", "\"name\": 7", "Workflow 1 needs text for name.")]
    [InlineData("\"flagAfterDays\": 7", "\"flagAfterDays\": \"7\"",
        "Workflow 1 (Test environments), stage 2 needs a whole number for flagAfterDays.")]
    [InlineData("reviewRequest", "squash",
        "Workflow 1 (Test environments) has squash for moveBy. It can be reviewRequest or directMerge.")]
    [InlineData("\"enabled\": true", "\"enabled\": \"yes\"",
        "Workflow 1 (Test environments) needs true or false for release.enabled.")]
    [InlineData("\"branch\": \"qa\"", "\"branch\": \"--upload-pack=x\"",
        "Test environments: Git does not allow a branch named --upload-pack=x.")]
    [InlineData("\"branch\": \"qa\"", "\"branch\": \"dev\"", "Test environments: dev is already a stage.")]
    [InlineData("\"version\": 1", "\"version\": 1, \"version\": 1", "The file is not a JSON object.")]
    public async Task ImportNamesWhatIsWrong(string from, string to, string expected) =>
        Assert.Equal(expected, await Refusal(Example.Replace(from, to)));

    [Fact]
    public async Task ImportRefusesAnEmptyOrHugeFile()
    {
        Assert.Equal("The file holds no workflows.", await Refusal("""{ "version": 1, "workflows": [] }"""));
        Assert.Equal("The file is too large to hold workflows.", await Refusal(new string(' ', 1024 * 1024 + 1)));
    }

    // The names a stage can have are the ones Git accepts, since they are handed to Git later.
    [Theory]
    [InlineData("main")]
    [InlineData("feature/login-2")]
    [InlineData("release/*")]
    [InlineData("*")]
    [InlineData("a.b")]
    [InlineData("two words")]
    [InlineData("-x")]
    [InlineData("a..b")]
    [InlineData("a@{1}")]
    [InlineData("@")]
    [InlineData("/a")]
    [InlineData("a/")]
    [InlineData("a//b")]
    [InlineData(".a")]
    [InlineData("a/.b")]
    [InlineData("a.lock")]
    [InlineData("a.")]
    [InlineData("a~1")]
    [InlineData("a^")]
    [InlineData("a:b")]
    [InlineData("a?")]
    [InlineData("a[1]")]
    [InlineData("a\\b")]
    [InlineData("HEAD")]
    public void BranchNamesFollowGitsRules(string name)
    {
        // Git takes "-x" and "HEAD" after refs/heads/, but no branch can be made with those names.
        string[] options = name.Contains('*') ? ["check-ref-format", "--refspec-pattern", $"refs/heads/{name}"]
            : ["check-ref-format", "--branch", name];
        var start = new ProcessStartInfo(GitReader.Discover()!)
        {
            WorkingDirectory = _root.FullName, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var option in options) start.ArgumentList.Add(option);
        using var git = Process.Start(start)!;
        git.WaitForExit();
        // "@" alone means HEAD to Git, so it is checked against our rule only.
        if (name != "@") Assert.Equal(git.ExitCode == 0, WorkflowRules.IsBranchName(name));
        else Assert.False(WorkflowRules.IsBranchName(name));
    }
}
