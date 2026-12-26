using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class PushPlanTests
{
    private static GitRemote Remote(params string[] push) => new("origin", [], push.Select(RemoteAddress.Parse).ToArray());

    private static PushPlan Plan(int ahead, int behind, bool related = true, string? known = "b", params string[] push) =>
        new("topic", "a", [], Remote(push.Length == 0 ? ["/srv/app.git"] : push), "topic", new("a", "b")
        {
            Ahead = ahead, Behind = behind, Base = related ? new("c", [], "", "", "") : null
        }) { Known = known };

    [Theory]
    [InlineData(2, 0, true, null)]
    [InlineData(0, 0, true, "origin/topic already has every commit of topic.")]
    [InlineData(0, 1, true, "origin/topic has commits that topic does not have, and there is nothing to push.")]
    [InlineData(1, 1, true, "origin/topic has commits that topic does not have. A push would have to replace them, so there is none.")]
    [InlineData(1, 1, false, "origin/topic has commits that topic does not have. A push would have to replace them, so there is none.")]
    public void OnlyADestinationThatCanMoveForwardIsPushedTo(int ahead, int behind, bool related, string? blocked) =>
        Assert.Equal(blocked, Plan(ahead, behind, related).Blocked);

    [Fact]
    public void ANewBranchCanBePushedWithoutCommitsOfItsOwn() => Assert.Null(Plan(0, 0, known: null).Blocked);

    [Fact]
    public void SeveralAddressesCanBePushedToAgain() => Assert.Null(Plan(0, 0, push: ["/srv/a.git", "/srv/b.git"]).Blocked);

    [Fact]
    public void OneAddressThatIsNotAllowedStopsAllOfThemWithTheReasonFetchGives()
    {
        const string reason = "Its address runs a helper program.";
        Assert.Equal(reason, Remote("/srv/a.git", "ext::sh -c s3cret").PushBlocked);
        Assert.Equal(reason, new GitRemote("origin", [RemoteAddress.Parse("ext::sh")], []).Blocked!.ToString());
        Assert.Equal($"RepoLark does not push to this remote. {reason}", Plan(1, 0, push: "ext::sh -c s3cret").Blocked);
        Assert.Equal("It has no address to push to.", Remote().PushBlocked);
        Assert.Equal("It is set up to use a helper program.", (Remote("/srv/a.git") with { UsesHelper = true }).PushBlocked);
        Assert.Equal("Its name starts with a hyphen.", (Remote("/srv/a.git") with { Name = "-x" }).PushBlocked);
    }

    [Fact]
    public void ARequestCarriesWhatWasReviewedAndFollowsOnlyWhatIsNotFollowedYet()
    {
        var plan = Plan(1, 0);
        var request = plan.Request(follow: true);
        Assert.Equal(("topic", "a", "origin", "topic", "b", true),
            (request.Branch, request.Commit, request.Remote, request.Target, request.Known, request.Follow));
        Assert.Same(plan.Remote.PushUrls, request.Addresses);
        Assert.False((plan with { Follows = true, FollowsTarget = true }).Request(follow: true).Follow);
    }
}
