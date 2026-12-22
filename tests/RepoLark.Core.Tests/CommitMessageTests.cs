using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class CommitMessageTests
{
    [Theory]
    [InlineData(null, "  Tidy up ", "Tidy up")]
    [InlineData("feat", " Tidy up ", "feat: Tidy up")]
    [InlineData("feat", "", "")]
    // A summary that names its own type keeps it.
    [InlineData("feat", "fix: the count", "fix: the count")]
    [InlineData("feat", "chore(deps)!: drop it", "chore(deps)!: drop it")]
    [InlineData("feat", "note: not a type", "feat: note: not a type")]
    public void TitleTakesTheType(string? type, string summary, string title) =>
        Assert.Equal(title, CommitMessage.Title(type, summary));

    [Fact]
    public void CountsWhatIsLeftOfTheTitle()
    {
        Assert.Equal(72, CommitMessage.Left(null, null));
        Assert.Equal(66, CommitMessage.Left("feat", " "));
        Assert.Equal(62, CommitMessage.Left("feat", "Tidy"));
        Assert.Equal(-1, CommitMessage.Left(null, new string('a', 73)));
    }

    [Fact]
    public void PutsTheDescriptionUnderTheTitle()
    {
        Assert.Equal("fix: Count\n\nWhy.\nAnd how.", CommitMessage.Build("fix", " Count ", "\nWhy.\r\nAnd how. \n"));
        Assert.Equal("Count", CommitMessage.Build(null, "Count", "  "));
    }
}
