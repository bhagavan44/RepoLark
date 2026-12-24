using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitWriter
{
    // The message goes in on standard input, so none of it is read as an option.
    public async Task<CommitUndo?> CommitAsync(Repository trustedRoot, string message, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        await RequireNothingStoppedAsync(trustedRoot, token, commit: true);
        var branch = await LineAsync(trustedRoot, token, "symbolic-ref", "--quiet", "HEAD");
        var before = await LineAsync(trustedRoot, token, "rev-parse", "--quiet", "--verify", "HEAD");
        await RunAsync(trustedRoot, Encoding.UTF8.GetBytes(message), token, "commit", "--quiet", "--file=-");
        // The commit is made. Nothing from here on may report it as failed.
        try
        {
            var made = (await LineAsync(trustedRoot, CancellationToken.None, "rev-list", "--parents", "--max-count=1", "HEAD"))
                ?.Split(' ');
            // A merge, or a commit that a hook added to, is not undone by moving the branch back one.
            return made != null && made.Skip(1).SequenceEqual(before == null ? [] : [before])
                && branch == await LineAsync(trustedRoot, CancellationToken.None, "symbolic-ref", "--quiet", "HEAD")
                ? new(branch, before, made[0]) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    // Moves the branch back and leaves the index and the files alone, so what was committed is staged again.
    public async Task UndoCommitAsync(Repository trustedRoot, CommitUndo undo, CancellationToken token)
    {
        await RequireNothingStoppedAsync(trustedRoot, token);
        await StillUndoableAsync(trustedRoot, undo, token);
        // Git moves the ref only if it still points at the commit.
        await RunAsync(trustedRoot, [], token, undo switch
        {
            { Parent: null, Branch: { } branch } => ["update-ref", "-d", branch, undo.Commit],
            { Branch: { } branch } => ["update-ref", "-m", "undo commit", branch, undo.Parent!, undo.Commit],
            _ => ["update-ref", "--no-deref", "-m", "undo commit", "HEAD", undo.Parent!, undo.Commit]
        });
    }

    private async Task StillUndoableAsync(Repository repository, CommitUndo undo, CancellationToken token)
    {
        if (await LineAsync(repository, token, "symbolic-ref", "--quiet", "HEAD") != undo.Branch
            || await LineAsync(repository, token, "rev-parse", "--quiet", "--verify", "HEAD") != undo.Commit)
            throw new UndoRefusedException("The branch has moved since this commit, so it was left as it is.");
        if (await LineAsync(repository, token, "for-each-ref", "--count=1", "--contains", undo.Commit, "refs/remotes") != null)
            throw new UndoRefusedException("The commit has already been pushed, so it was left as it is.");
    }

    // What a command that only reads prints, or null when it prints nothing or says there is nothing.
    private async Task<string?> LineAsync(Repository repository, CancellationToken token, params string[] arguments)
    {
        try
        {
            using var result = new MemoryStream();
            await RunAsync(repository, [], token, result, arguments);
            var line = Encoding.UTF8.GetString(result.ToArray()).Trim();
            return line.Length == 0 ? null : line;
        }
        catch (GitException)
        {
            return null;
        }
    }
}
