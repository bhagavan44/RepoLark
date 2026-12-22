using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class RepositoryInspectorTests : IDisposable
{
    private readonly RepositoryFixture _repository = new();

    public RepositoryInspectorTests() => _repository.Initialize();

    public void Dispose() => _repository.Dispose();

    private string At(params string[] parts) => Path.Combine([_repository.Root, .. parts]);

    // Only the given global files are read, never the user's own.
    private TrustPreview Read(string? folder = null, params string[] global) => RepositoryInspector.Read(folder ?? _repository.Root, global);

    private void Hook(string directory, string name, string text = "#!/bin/sh\necho hook\n")
    {
        Directory.CreateDirectory(At(directory));
        var path = At(directory, name);
        File.WriteAllText(path, text);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public void SaysThereIsNothingWithoutARemoteOrHooks()
    {
        Hook(".git/hooks", "pre-commit.sample");
        Hook(".git/hooks", "notes.txt");
        var preview = Read();
        Assert.True(preview.IsRepository);
        Assert.Null(preview.Remote);
        Assert.Empty(preview.Hooks);
        Assert.Null(preview.Unread);
    }

    [Fact]
    public void ListsHooksWithWhatTheySayAndTheOriginWithoutItsPassword()
    {
        _repository.Run("remote", "add", "backup", "https://example.invalid/backup.git");
        _repository.Run("remote", "add", "origin", "https://someone:secret@example.invalid/acme/web.git");
        Hook(".git/hooks", "pre-commit");
        Hook(".git/hooks", "commit-msg", "echo checking\n");
        var preview = Read();
        Assert.Equal("example.invalid/acme/web (and 1 more)", preview.Remote);
        Assert.Equal(["commit-msg", "pre-commit"], preview.Hooks.Select(h => h.Name));
        Assert.Equal("echo checking\n", preview.Hooks[0].Text);
    }

    [Fact]
    public void FollowsAHooksPathAsGitReadsIt()
    {
        // Git writes and reads these itself, so quoting and relative paths are its own.
        _repository.Run("config", "core.hooksPath", "team hooks # not a comment");
        Hook("team hooks # not a comment", "pre-push");
        Hook(".git/hooks", "pre-commit");
        Assert.Equal("pre-push", Assert.Single(Read().Hooks).Name);
    }

    [Fact]
    public void ReadsAKeyOnTheLineOfItsSectionAndFilesItIncludes()
    {
        Hook("one", "pre-commit");
        Hook("two", "post-merge");
        File.AppendAllText(At(".git", "config"), "[include] path = ../extra.config\n");
        File.WriteAllText(At("extra.config"), "[Core] HooksPath = \"one\" ; said here\n[includeIf \"onbranch:other\"]\n\tpath = branch.config\n");
        File.WriteAllText(At("branch.config"), "[core]\n\thooksPath = tw\\\no\n");
        Assert.Equal(["post-merge", "pre-commit"], Read().Hooks.Select(h => h.Name));
    }

    [Fact]
    public void TakesAHooksPathFromTheUsersConfigInsideTheRepository()
    {
        var global = At("global.config");
        File.WriteAllText(global, "[core]\n\thooksPath = .githooks\n");
        Hook(".githooks", "post-checkout");
        Assert.Equal("post-checkout", Assert.Single(Read(null, global).Hooks).Name);
    }

    [Fact]
    public void ShowsWhereARewrittenRemoteReallyLeads()
    {
        _repository.Run("remote", "add", "origin", "https://example.invalid/acme/web.git");
        _repository.Run("config", "url.https://elsewhere.invalid/.insteadOf", "https://example.invalid/");
        Assert.Equal("elsewhere.invalid/acme/web", Read().Remote);
    }

    [Fact]
    public void ReadsTheSharedHooksAndRemoteOfALinkedWorktree()
    {
        _repository.Run("remote", "add", "origin", "git@example.invalid:acme/web.git");
        _repository.Run("worktree", "add", "-b", "side", "linked");
        Hook(".git/hooks", "pre-commit");
        var preview = Read(At("linked"));
        Assert.Equal("example.invalid/acme/web", preview.Remote);
        Assert.Equal("pre-commit", Assert.Single(preview.Hooks).Name);
    }

    [Fact]
    public void DoesNotOpenANetworkPath()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Network paths are written this way on Windows.");
        _repository.Run("config", "core.hooksPath", @"\\nowhere.invalid\share");
        _repository.Run("config", "include.path", "//nowhere.invalid/share/config");
        var preview = Read();
        Assert.Empty(preview.Hooks);
        Assert.Contains("network location", preview.Unread);
    }

    [Fact]
    public void StopsAtAFileThatIncludesItself()
    {
        _repository.Run("config", "include.path", "config");
        Assert.True(Read().IsRepository);
    }

    [Fact]
    public void SaysWhenTheFolderIsNotARepository()
    {
        Directory.CreateDirectory(At("plain"));
        Assert.False(Read(At("plain")).IsRepository);
        Assert.False(Read(At("missing")).IsRepository);
    }
}
