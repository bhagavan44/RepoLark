using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class WorkflowTests
{
    private static Workflow Flow(params string[] branches) =>
        new("w", "Test environments", branches.Select((branch, i) => new Stage($"s{i + 1}", branch, 14)).ToArray());

    private static BranchActivity Branch(string name, int day) => new(name, new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public void AWorkflowWithDifferentStagesInOrderCanBeUsed()
    {
        Assert.Empty(WorkflowRules.Check(Flow("dev", "release/*", "main")));
        Assert.Empty(WorkflowRules.Check(Flow("main") with { Release = new(true, "v{major}.{minor}.{patch}") }));
    }

    [Fact]
    public void ProblemsNameTheStageTheyAreIn()
    {
        var problems = WorkflowRules.Check(Flow("dev", "", "dev", "a/*/*", "two words") with { Name = " " });
        Assert.Equal(
        [
            new("Give the workflow a name."),
            new("Enter a branch name.", "s2"),
            new("dev is already a stage.", "s3"),
            new("Use only one * in a branch name.", "s4"),
            new WorkflowProblem("Git does not allow a branch named two words.", "s5")
        ], problems);

        Assert.Equal("A workflow needs at least one stage.", Assert.Single(WorkflowRules.Check(Flow())).Message);
        var twice = Flow("dev") with { Stages = [new("s", "dev", 1), new("s", "main", 1)] };
        Assert.Equal("Each stage needs an id of its own.", Assert.Single(WorkflowRules.Check(twice)).Message);
        var days = Flow("dev") with { Stages = [new("s", "dev", -1)] };
        Assert.Equal("Enter a number of days from 0 to 3650.", Assert.Single(WorkflowRules.Check(days)).Message);
    }

    [Theory]
    [InlineData("v{major}.{minor}.{patch}", true)]
    [InlineData("release-{major}-{minor}-{patch}", true)]
    [InlineData("{major}.{minor}.{patch}-final", true)]
    [InlineData("v{major}.{minor}", false)]
    [InlineData("v{major}.{major}.{patch}", false)]
    [InlineData("v{major}{minor}.{patch}", false)]
    [InlineData("v{major}0{minor}.{patch}", false)]
    [InlineData("v {major}.{minor}.{patch}", false)]
    [InlineData("{name}-{major}.{minor}.{patch}", false)]
    [InlineData("v*{major}.{minor}.{patch}", false)]
    [InlineData("", false)]
    public void ATagFormatHasThreeNumbersThatCanBeToldApart(string format, bool allowed) =>
        Assert.Equal(allowed, WorkflowRules.Check(Flow("main") with { Release = new(true, format) }).Count == 0);

    [Fact]
    public void ATagFormatDoesNotMatterWithoutReleaseTagging() =>
        Assert.Empty(WorkflowRules.Check(Flow("main") with { Release = new(false, "") }));

    [Fact]
    public void WorkflowNamesAndIdsAreNotShared()
    {
        var one = Flow("main");
        Assert.Null(WorkflowRules.CheckAll([one, one with { Id = "other", Name = "Trunk" }]));
        Assert.Equal("Two workflows are called test environments.",
            WorkflowRules.CheckAll([one, one with { Id = "other", Name = "test environments" }]));
        Assert.Equal("Trunk: another workflow has the same id.", WorkflowRules.CheckAll([one, one with { Name = "Trunk" }]));
        Assert.Equal("Test environments: Enter a branch name.", WorkflowRules.CheckAll([Flow("")]));
    }

    [Theory]
    [InlineData("release/*", "release/1.2", true)]
    [InlineData("release/*", "release/2026/06", true)]
    [InlineData("release/*", "release", false)]
    [InlineData("*-stable", "2.x-stable", true)]
    [InlineData("v*x", "vx", true)]
    [InlineData("v1*1x", "v1x", false)]
    [InlineData("main", "main", true)]
    [InlineData("main", "Main", false)]
    public void APatternStandsForAFamilyOfBranches(string pattern, string branch, bool matches) =>
        Assert.Equal(matches, BranchPattern.Matches(pattern, branch));

    [Fact]
    public void APatternTakesTheBranchWithTheNewestCommit()
    {
        var stages = BranchPattern.Resolve(Flow("develop", "release/*", "release/main"),
            [Branch("develop", 9), Branch("release/1.0", 2), Branch("release/1.1", 5), Branch("release/main", 8)]);
        // release/main is a stage of its own, so the pattern does not take it.
        Assert.Equal(["develop", "release/1.1", "release/main"], stages.Select(stage => stage.Branch));
    }

    [Fact]
    public void AMissingStageIsSteppedOver()
    {
        var stages = BranchPattern.Resolve(Flow("dev", "qa", "uat/*", "main"), [Branch("dev", 1), Branch("main", 1)]);
        Assert.Equal(["dev", null, null, "main"], stages.Select(stage => stage.Branch));
        Assert.Equal("main", BranchPattern.Next(stages, 0)!.Branch);
        Assert.Equal("main", BranchPattern.Next(stages, 2)!.Branch);
        Assert.Null(BranchPattern.Next(stages, 3));
    }

    [Fact]
    public void AnImportedNameCanReplaceOrSitBesideTheUsersOwn()
    {
        Workflow[] mine = [Flow("dev", "main"), Flow("main") with { Id = "t", Name = "Trunk" }];
        Workflow[] file =
        [
            Flow("dev", "qa", "main") with { Id = "theirs", Name = "test environments" },
            Flow("trunk") with { Id = "t", Name = "Trunk" },
            Flow("develop") with { Id = "w", Name = "Gitflow" }
        ];
        Assert.Equal(["test environments", "Trunk"], WorkflowImport.Clashes(mine, file));

        var result = WorkflowImport.Combine(mine, file, ["test environments"]);
        Assert.Equal(["test environments", "Trunk", "Trunk (2)", "Gitflow"], result.Select(workflow => workflow.Name));
        // The replaced one keeps its id, so repositories still follow it.
        Assert.Equal(("w", 3), (result[0].Id, result[0].Stages.Count));
        Assert.Equal(mine[1], result[1]);
        // Ids that are taken are not reused.
        Assert.Equal(4, result.Select(workflow => workflow.Id).Distinct().Count());
        Assert.Null(WorkflowRules.CheckAll(result));
    }

    [Fact]
    public void StageBranchesAreProtectedOnlyWhenChangesMoveByReviewRequest()
    {
        var flow = Flow("develop", "release/*", "main");
        Assert.True(flow.Protects("main"));
        Assert.True(flow.Protects("release/2.4"));
        Assert.False(flow.Protects("feature/login"));
        var direct = flow with { MoveBy = MoveBy.DirectMerge };
        Assert.False(direct.Protects("main"));
        // Cleanup still leaves them alone.
        Assert.True(direct.HasStage("main"));
    }

    [Fact]
    public void AWorkflowThatWasAlreadyWrongDoesNotStopChangesToTheOthers()
    {
        var broken = Flow("") with { Id = "b", Name = "Broken" };
        var good = Flow("main");
        Assert.Null(WorkflowRules.CheckAll([broken, good], [broken]));
        // Changing it has to make it right, and a new one cannot take its name.
        Assert.NotNull(WorkflowRules.CheckAll([broken with { Name = "Still broken" }, good], [broken]));
        Assert.Equal("Two workflows are called Broken.",
            WorkflowRules.CheckAll([good with { Name = "Broken" }, broken], [broken]));
    }

    [Fact]
    public void KeepingBothShortensALongNameToFit()
    {
        var long1 = Flow("main") with { Name = new string('a', WorkflowRules.NameLength) };
        var result = WorkflowImport.Combine([long1], [long1], []);
        Assert.Equal(WorkflowRules.NameLength, result[1].Name.Length);
        Assert.EndsWith(" (2)", result[1].Name);
    }
}
