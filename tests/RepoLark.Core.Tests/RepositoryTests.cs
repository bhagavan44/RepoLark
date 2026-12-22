using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class RepositoryTests
{
    [Theory]
    [InlineData("work/Repo Lark", "Repo Lark")]
    [InlineData("work/東京/", "東京")]
    public void NamePreservesFolderSpelling(string path, string expected)
    {
        Assert.Equal(expected, new Repository(path).Name);
    }

    [Theory]
    [InlineData("https://user:secret@github.com/acme/web.git", "github.com", "GitHub")]
    [InlineData("git@github.com:acme/web.git", "github.com", "GitHub")]
    [InlineData("ssh://git@ssh.github.com:443/acme/web.git", "ssh.github.com", "GitHub")]
    [InlineData("https://gitlab.example.com/acme/web", "gitlab.example.com", "GitLab")]
    [InlineData("git@ssh.dev.azure.com:v3/acme/web/web", "ssh.dev.azure.com", "Azure DevOps")]
    [InlineData("https://acme.visualstudio.com/web/_git/web", "acme.visualstudio.com", "Azure DevOps")]
    [InlineData("https://Code.Example.org/web.git", "code.example.org", "code.example.org")]
    [InlineData("C:\\repos\\web.git", null, "Local only")]
    [InlineData("C:/repos/web.git", null, "Local only")]
    [InlineData("/srv/git/web:old.git", null, "Local only")]
    [InlineData("../web.git", null, "Local only")]
    [InlineData("file:///srv/git/web.git", null, "Local only")]
    public void RemoteKeepsOnlyTheHost(string url, string? host, string description)
    {
        Assert.Equal(host, RemoteHost.FromUrl(url));
        Assert.Equal(description, RemoteHost.Describe(host));
    }

    [Theory]
    [InlineData("README.md", null, "README.md", "")]
    [InlineData("src/東京/a\\b.cs", null, "a\\b.cs", "src/東京/")]
    [InlineData("build/cache/", null, "cache/", "build/")]
    [InlineData("docs/guide.md", "intro.md", "guide.md", "docs/ (from intro.md)")]
    public void WorkingFileKeepsNameAndLocation(string path, string? original, string name, string context)
    {
        var change = new FileChange(path, original is null ? "??" : "R.", original);
        Assert.Equal(name, change.FileName);
        Assert.Equal(context, change.PathContext);
    }

    [Theory]
    [InlineData("MM", "Modified", "Modified")]
    [InlineData("AM", "Added", "Modified")]
    [InlineData("RD", "Renamed", "Deleted")]
    [InlineData("M.", "Modified", "Modified")]
    [InlineData(".D", "Deleted", "Deleted")]
    public void EachSideOfAnEditedFileKeepsItsOwnAction(string code, string staged, string unstaged)
    {
        var change = new FileChange("a.txt", code);
        if (change.Staged) Assert.Equal(staged, change.StagedAction);
        if (change.Unstaged) Assert.Equal(unstaged, change.UnstagedAction);
    }

    [Fact]
    public void UntrackedAndConflictsHaveNoSideSpecificAction()
    {
        Assert.True(new FileChange("new.txt", "??").Untracked);
        Assert.Equal("New", new FileChange("new.txt", "??").UnstagedAction);
        Assert.Equal("Unmerged", new FileChange("a.txt", "UU").UnstagedAction);
        Assert.False(new FileChange("a.txt", "M.").Untracked);
    }

    [Fact]
    public void TheUsersHostTypeWins()
    {
        HostSetting[] own = [new("git.example.com", HostType.AzureDevOps), new("github.example.com", HostType.Other)];
        Assert.Equal("Azure DevOps", RemoteHost.Describe("git.example.com", own));
        Assert.Equal("GitHub", RemoteHost.Describe("github.example.com", own));
        Assert.Equal("Bitbucket", RemoteHost.Describe("bitbucket.org"));
        Assert.Equal("code.example.org", RemoteHost.Describe("code.example.org", own));
    }

    [Theory]
    [InlineData(" Git.Example.com ", "git.example.com")]
    [InlineData("https://user:token@git.example.com/a/b.git", "git.example.com")]
    [InlineData("git@git.example.com:a/b.git", "git.example.com")]
    [InlineData("not a host", null)]
    [InlineData("", null)]
    public void ReadsAHostAsTyped(string address, string? host) => Assert.Equal(host, RemoteHost.FromAddress(address));

    [Theory]
    [InlineData("https://user:secret@github.com/acme/web.git", "github.com/acme/web")]
    [InlineData("https://token@git.example.com:8443/acme/web/?key=secret#part", "git.example.com:8443/acme/web")]
    [InlineData("git@github.com:acme/web.git", "github.com/acme/web")]
    [InlineData("ssh://git@example.com/~/web.git", "example.com/~/web")]
    [InlineData("hg::https://user:secret@example.com/web", "hg::example.com/web")]
    [InlineData("ext::sh -c run", "ext::sh -c run")]
    [InlineData("../sibling", "../sibling")]
    [InlineData("C:\\repos\\web.git", "C:\\repos\\web.git")]
    [InlineData("https://user:sec ret@[bad/web", "An address that cannot be read")]
    public void ShowsARemoteWithoutItsSecrets(string url, string shown) => Assert.Equal(shown, RemoteHost.Display(url));
}
