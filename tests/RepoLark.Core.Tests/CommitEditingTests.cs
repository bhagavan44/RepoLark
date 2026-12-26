using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class CommitEditingTests
{
    private static string Id(char name) => new(name, 40);

    private static readonly EditRange Range = new("refs/heads/main", null, Id('0'), "abcd".Select(name =>
        new EditableCommit(new(Id(name), [], "Ada", "2026-01-01", $"Commit {name}"), $"Commit {name}\n\nBody {name}", Id('9'), "Ada")).ToArray());

    // "a +b c:Text" is a, b combined into it, and c with a new message.
    private static EditStep[] Steps(string plan) => plan.Split(' ').Select(step =>
    {
        var (action, rest) = step[0] == '+' ? (EditAction.Squash, step[1..]) : (EditAction.Pick, step);
        var parts = rest.Split(':', 2);
        return new EditStep(Id(parts[0][0]), action, parts.Length == 2 ? parts[1] : null);
    }).ToArray();

    [Theory]
    [InlineData("b a c d", null)]
    [InlineData("a +b c d", null)]
    [InlineData("a b c d:New", null)]
    [InlineData("a b c d", EditRules.Unchanged)]
    [InlineData("+a b c d", "The first commit has nothing before it to be combined with.")]
    [InlineData("a b c", "The plan leaves out a commit.")]
    [InlineData("a b c d d", "The plan has a commit twice.")]
    [InlineData("a b c c", "The plan has a commit twice.")]
    [InlineData("a b c e", "The plan has a commit that is not one of these.")]
    [InlineData("a b c d:\t", "Every commit needs a message.")]
    [InlineData("a +b:x c d", "Only the commit that others go into has a message.")]
    [InlineData("a b c d:x\0y", "A message has a character that Git does not take.")]
    public void APlanHasEveryCommitOnceAndSomethingToDo(string plan, string? reason) =>
        Assert.Equal(reason, EditRules.Blocked(Range, Steps(plan)));

    [Fact]
    public void AStepThatIsNotKnownOrMissingIsRefused()
    {
        var steps = Steps("a b c d");
        steps[1] = steps[1] with { Action = (EditAction)7 };
        Assert.Equal("The plan has a step that RepoLark does not know.", EditRules.Blocked(Range, steps));
        Assert.Equal("The plan leaves out a commit.", EditRules.Blocked(Range, []));
        var silent = Range with { Commits = Range.Commits.Select(commit => commit with { Message = "" }).ToArray() };
        Assert.Equal("Every commit needs a message.", EditRules.Blocked(silent, Steps("a +b c d")));
        Assert.Null(EditRules.Blocked(silent, Steps("b a c d")));
    }

    [Fact]
    public void CommitsStayTheSameUpToTheFirstDifference()
    {
        var plan = EditRules.Plan(Range, Steps("a c +b:x d".Replace(":x", "")));
        Assert.Equal([true, false, false], plan.Select(commit => commit.Unchanged));
        Assert.Equal([false, true, false], plan.Select(commit => commit.NewMessage));
        Assert.Equal("Commit c\n\nBody c", plan[1].Message);
        Assert.Equal([Id('c'), Id('b'), Id('d')], EditRules.Changed(plan).Select(commit => commit.Id));
        // The same words, typed with other line endings, are not a change.
        Assert.Equal(EditRules.Unchanged, EditRules.Blocked(Range, [new(Id('a'), EditAction.Pick, "\r\nCommit a\r\n\r\nBody a \r\n"), .. Steps("b c d")]));
    }

    [Fact]
    public void MessagesAreJoinedAndCleaned()
    {
        Assert.Equal("One\n\nTwo\n# kept", EditRules.Join(["One\r\n", "", "\n\nTwo  \n# kept\n\n"]));
        Assert.Equal("  indented\n\nend", EditRules.Clean("\n  indented\n\nend\t\n"));
    }
}
