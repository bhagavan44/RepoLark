using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class RecoveryTests
{
    private static readonly string Id = new('a', 64);

    [Theory]
    [InlineData(RecoveryKind.Amend, "amend")]
    [InlineData(RecoveryKind.Reset, "reset")]
    [InlineData(RecoveryKind.Rebase, "rebase")]
    [InlineData(RecoveryKind.Worktree, "worktree")]
    [InlineData(RecoveryKind.Submodule, "submodule")]
    public void ANameSaysWhenAndWhatFor(RecoveryKind kind, string word)
    {
        var now = new DateTimeOffset(2026, 12, 25, 12, 15, 0, 123, TimeSpan.FromHours(2));
        var name = RecoveryRefs.Name(kind, Id, now);
        Assert.Equal($"refs/repolark/recovery/20261225T101500123Z-aaaaaaaa-{word}", name);
        Assert.Equal(new(name, Id, kind, now.ToUniversalTime()), RecoveryRefs.Read(name, Id));
    }

    [Fact]
    public void OnlyRepoLarksOwnRefsAreRead()
    {
        Assert.Equal(RecoveryKind.Replace, RecoveryRefs.Read("refs/repolark/replaced/" + Id, Id)!.Kind);
        // One that a later version or the user made is still listed.
        Assert.Equal((RecoveryKind.Other, (DateTimeOffset?)null),
            RecoveryRefs.Read("refs/repolark/recovery/mine", Id) is { } own ? (own.Kind, own.When) : default);
        Assert.Equal(RecoveryKind.Other, RecoveryRefs.Read("refs/repolark/recovery/20261225T101500123Z-aaaaaaaa-split", Id)!.Kind);
        Assert.Null(RecoveryRefs.Read("refs/heads/main", Id));
        Assert.Null(RecoveryRefs.Read("refs/repolark/recoveryelse/x", Id));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecoveryRefs.Name(RecoveryKind.Other, Id, DateTimeOffset.UtcNow));
    }
}
