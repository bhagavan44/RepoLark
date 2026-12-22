namespace RepoLark.Core.Tests;

public class ReleaseTests
{
    [Theory]
    [InlineData("v{major}.{minor}.{patch}", "v2.4.1", 2, 4, 1)]
    [InlineData("{major}.{minor}.{patch}", "10.0.3", 10, 0, 3)]
    [InlineData("app/{major}-{minor}-{patch}+build", "app/1-2-3+build", 1, 2, 3)]
    [InlineData("{patch}.{major}.{minor}", "7.1.2", 1, 2, 7)]
    public void ReadsAndWritesATagInItsFormat(string format, string tag, int major, int minor, int patch)
    {
        var version = new ReleaseVersion(major, minor, patch);
        Assert.Equal(version, TagFormat.Read(format, tag));
        Assert.Equal(tag, TagFormat.Write(format, version));
    }

    [Theory]
    [InlineData("v2.4")]
    [InlineData("2.4.1")]
    [InlineData("v2.4.1-rc1")]
    [InlineData("xv2.4.1")]
    [InlineData("v2x4x1")]
    [InlineData("v2.4.99999999999")]
    [InlineData("v2.4.1\n")]
    public void OtherTagsAreNotReleases(string tag) => Assert.Null(TagFormat.Read(ReleaseSettings.DefaultTagFormat, tag));

    [Theory]
    [InlineData("feat: add a gate", false, VersionBump.Minor)]
    [InlineData("feat(ui): add a gate", false, VersionBump.Minor)]
    [InlineData("fix: mend the gate", false, VersionBump.Patch)]
    [InlineData("Mend the gate", false, VersionBump.Patch)]
    [InlineData("feat!: drop the gate", false, VersionBump.Major)]
    [InlineData("refactor(api)!: rename the gate", false, VersionBump.Major)]
    [InlineData("fix: mend the gate", true, VersionBump.Major)]
    public void ABreakingChangeRaisesMajorAndAFeatureMinor(string subject, bool footer, VersionBump bump) =>
        Assert.Equal(bump, NextVersion.Bump(["chore: tidy", subject], footer));

    [Fact]
    public void TheNextVersionFollowsTheBumpAndCountsTheFirstFromZero()
    {
        var last = new ReleaseVersion(2, 3, 4);
        Assert.Equal(new(3, 0, 0), NextVersion.After(last, VersionBump.Major));
        Assert.Equal(new(2, 4, 0), NextVersion.After(last, VersionBump.Minor));
        Assert.Equal(new(2, 3, 5), NextVersion.After(last, VersionBump.Patch));
        Assert.Equal(new(0, 1, 0), NextVersion.After(null, VersionBump.Minor));
    }

    [Fact]
    public void AVersionIsSuggestedOnlyForConventionalTitlesWithSomethingToRelease()
    {
        var waiting = new Unreleased(new("v1.0.0", new(1, 0, 0), null),
            new(1, DateTimeOffset.UnixEpoch, []), VersionBump.Minor);
        Assert.Equal(new(1, 1, 0), waiting.Suggested(CommitTitles.Conventional));
        Assert.Null(waiting.Suggested(CommitTitles.Any));
        Assert.Null((waiting with { Changes = PendingChanges.None }).Suggested(CommitTitles.Conventional));
    }

    [Fact]
    public void CommitsArePastTheLimitOnlyAfterItsLastWholeDay()
    {
        var made = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var waiting = new PendingChanges(1, made, []);
        Assert.Equal(14, waiting.Days(made.AddDays(14.9)));
        Assert.False(waiting.PastLimit(14, made.AddDays(14.9)));
        Assert.True(waiting.PastLimit(14, made.AddDays(15)));
        // A clock set behind the commit's does not give a negative age.
        Assert.Equal(0, waiting.Days(made.AddDays(-3)));
        Assert.Null(PendingChanges.None.Days(made));
        Assert.False(PendingChanges.None.PastLimit(0, made));
    }
}
