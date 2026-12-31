using System.Diagnostics;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.IntegrationTests;

// Every test uses its own global config file. The user's is never read or written.
public sealed class GitConfigTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-");
    private readonly GitConfig _config;

    private string Global => Path.Combine(_root.FullName, "home", ".gitconfig");

    public GitConfigTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Global)!);
        _config = new(GitReader.Discover()!, Global);
    }

    public void Dispose()
    {
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.Attributes = FileAttributes.Normal;
        _root.Delete(recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // What Git itself would use in a repository, given this global config.
    private string Effective(string repository, string key)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(name);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_TEST_FSYNC"] = "0";
        start.Environment["GIT_CONFIG_GLOBAL"] = Global;
        foreach (var argument in new[] { "-C", repository, "config", key }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output.TrimEnd('\n');
    }

    private string Repository(params string[] parts)
    {
        var path = Path.Combine([_root.FullName, .. parts]);
        Directory.CreateDirectory(path);
        var start = new ProcessStartInfo("git") { WorkingDirectory = path, UseShellExecute = false };
        foreach (var argument in new[] { "init", "--quiet", "--template=" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        return path;
    }

    [Fact]
    public async Task NoConfigFileReadsAsNothingSet()
    {
        var settings = await _config.ReadAsync(Token);
        Assert.Equal(GitIdentity.None, settings.Identity);
        Assert.False(settings.SignCommits);
        Assert.Empty(settings.Folders);
        Assert.False(File.Exists(Global));
    }

    [Fact]
    public async Task ChangesOnlyItsOwnKeys()
    {
        var other = "# mine\n[core]\n\tautocrlf = input\n[alias]\n\tst = status\n";
        File.WriteAllText(Global, other + "[user]\n\tname = Old\n\tname = Older\n\tsigningkey = ABC\n");
        await _config.SetIdentityAsync(new("-Ada Lovelace", "ada@example.invalid"), Token);
        await _config.SetSigningAsync(true, Token);

        var settings = await _config.ReadAsync(Token);
        Assert.Equal(new("-Ada Lovelace", "ada@example.invalid"), settings.Identity);
        Assert.True(settings.SignCommits);
        var written = File.ReadAllText(Global);
        Assert.StartsWith(other, written);
        Assert.Contains("signingkey = ABC", written);

        await _config.SetIdentityAsync(new("", ""), Token);
        await _config.SetIdentityAsync(new("", ""), Token); // Removing what is not there is fine.
        await _config.SetSigningAsync(false, Token);
        settings = await _config.ReadAsync(Token);
        Assert.Equal(GitIdentity.None, settings.Identity);
        Assert.False(settings.SignCommits);
        Assert.Contains("signingkey = ABC", File.ReadAllText(Global));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFolderIdentityAppliesInsideTheFolderOnly(bool identityFirst)
    {
        var inside = Repository("work [1]", "app");
        var outside = Repository("play", "app");
        var folder = Path.Combine(_root.FullName, "work [1]");
        var everywhere = new GitIdentity("Home", "home@example.invalid");
        var atWork = new GitIdentity("Work", "work@example.invalid");

        if (identityFirst) await _config.SetIdentityAsync(everywhere, Token);
        await _config.SetFolderIdentityAsync(folder, atWork, Token);
        // Written after the rule, the global name must still not override it.
        if (!identityFirst) await _config.SetIdentityAsync(everywhere, Token);

        Assert.Equal("work@example.invalid", Effective(inside, "user.email"));
        Assert.Equal("home@example.invalid", Effective(outside, "user.email"));
        var listed = Assert.Single((await _config.ReadAsync(Token)).Folders);
        Assert.Equal((folder.Replace('\\', '/'), atWork), (listed.Folder, listed.Identity));
        Assert.Equal(everywhere, (await _config.ReadAsync(Token)).Identity);
    }

    [Fact]
    public async Task ARepositorysOwnConfigWins()
    {
        var repository = Repository("work", "app");
        await _config.SetFolderIdentityAsync(Path.Combine(_root.FullName, "work"), new("Work", "work@example.invalid"), Token);
        File.AppendAllText(Path.Combine(repository, ".git", "config"), "[user]\n\temail = here@example.invalid\n");
        Assert.Equal("here@example.invalid", Effective(repository, "user.email"));
    }

    [Fact]
    public async Task ChangingRemovingAndRestoringAFolderIdentity()
    {
        var repository = Repository("work", "app");
        var folder = Path.Combine(_root.FullName, "work");
        await _config.SetFolderIdentityAsync(folder, new("Work", "work@example.invalid"), Token);
        await _config.SetFolderIdentityAsync(folder, new("Work", "new@example.invalid"), Token);
        var listed = Assert.Single((await _config.ReadAsync(Token)).Folders);
        Assert.Equal("new@example.invalid", listed.Identity.Email);

        await _config.RemoveFolderIdentityAsync(listed, Token);
        Assert.Empty((await _config.ReadAsync(Token)).Folders);
        Assert.Equal("", Effective(repository, "user.email"));
        await _config.RestoreFolderIdentityAsync(listed, Token);
        Assert.Equal("new@example.invalid", Effective(repository, "user.email"));
    }

    [Fact]
    public async Task OtherIncludesAreLeftAlone()
    {
        var home = Path.GetDirectoryName(Global)!;
        File.WriteAllText(Path.Combine(home, "tools"), "[core]\n\tautocrlf = input\n");
        File.WriteAllText(Path.Combine(home, "mine"), "[user]\n\temail = mine@example.invalid\n");
        var condition = "gitdir:/somewhere/";
        File.WriteAllText(Global, $"[includeIf \"{condition}\"]\n\tpath = tools\n\tpath = mine\n");

        // Only the include that sets an identity is listed, and removing it keeps the other one.
        var listed = Assert.Single((await _config.ReadAsync(Token)).Folders);
        Assert.Equal(("/somewhere", "mine"), (listed.Folder, listed.IncludePath));
        await _config.RemoveFolderIdentityAsync(listed, Token);
        var written = File.ReadAllText(Global);
        Assert.Contains("path = tools", written);
        Assert.DoesNotContain("path = mine", written);
        Assert.True(File.Exists(Path.Combine(home, "mine")));
    }

    [Fact]
    public async Task RefusesAnEmptyFolderIdentity()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => _config.SetFolderIdentityAsync(_root.FullName, GitIdentity.None, Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => _config.SetFolderIdentityAsync("relative", new("A", "b"), Token));
        Assert.False(File.Exists(Global));
    }
}
