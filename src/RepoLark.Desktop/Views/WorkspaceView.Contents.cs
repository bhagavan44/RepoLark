using RepoLark.Core;

namespace RepoLark.Desktop;

// What a text diff leaves out: the two versions of an image, a Git LFS file or another binary file. They are read after
// the diff, on their own, so that the next file can be opened meanwhile.
public partial class WorkspaceView
{
    // Null takes the reader, which can answer when it is Git's.
    internal IFileContentReader? ContentReader { get; set; }

    private IFileContentReader? ContentSource => ContentReader ?? Reader as IFileContentReader;

    private void WireContents() => _lifetime.Token.Register(() =>
    {
        // A closed tab can stay in memory for a while. Its images should not.
        foreach (var diff in new[] { LocalView.WorkingDiff, HistoryView.Details.CommitDiff, Stashes.Details.CommitDiff }) diff.Clear();
    });

    private void ShowWorkingContents(Repository repository, FileChange file, params string?[] patches)
    {
        var index = file.Staged ? "Staged" : "Last commit";
        ShowContents(LocalView.WorkingDiff, patches, new(file, part => part switch
        {
            ComparedPart.Conflict => ("Your version", "Other version"),
            ComparedPart.Staged => ("Last commit", "Staged"),
            _ => (index, "On disk")
        }), (reader, token) => reader.WorkingContentsAsync(repository, file, token));
    }

    private void ShowCommitContents(Repository repository, Commit commit, FileChange file, string? baseId, string patch)
    {
        var from = baseId ?? commit.Parents.FirstOrDefault();
        var names = (from == null ? "Before" : $"{(baseId == null ? "Parent" : "From")} {from[..Math.Min(8, from.Length)]}",
            $"{(baseId == null ? "Commit" : "To")} {commit.ShortId}");
        ShowContents(HistoryView.Details.CommitDiff, [patch], new(file, _ => names) { Commit = commit.Id },
            (reader, token) => reader.CommitContentsAsync(repository, commit, file, token, baseId));
    }

    private void ShowStashContents(Repository repository, StashEntry stash, FileChange file, params string?[] patches) =>
        ShowContents(Stashes.Details.CommitDiff, patches, new(file, part => part == ComparedPart.Staged
                ? ("Commit the stash was made on", "Staged in the stash")
                : (file.Staged ? "Staged in the stash" : "Commit the stash was made on", "Stash")) { FromStash = true },
            (reader, token) => reader.StashContentsAsync(repository, stash, file, token));

    private async void ShowContents(DiffView diff, string?[] patches, ContentNames names,
        Func<IFileContentReader, CancellationToken, Task<FileContents>> read)
    {
        if (ContentSource is not { } reader) return;
        if (!patches.Any(FileContents.HiddenBy))
        {
            if (names.File.Path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) && patches.Any(patch => !string.IsNullOrEmpty(patch)))
                diff.Remark = "RepoLark does not draw SVG images, because they can refer to other files. This is the change to its text.";
            return;
        }
        // A rename or a new mode says all there is to say, unless it is of an image.
        var binary = patches.Any(patch => patch != null
            && (patch.Contains("\nBinary files ", StringComparison.Ordinal) || patch.Contains(LfsPointer.FirstLine, StringComparison.Ordinal)));
        await diff.ShowContentAsync(names, quietly: !binary, async token =>
        {
            using var slot = await EnterReadAsync(token);
            return await read(reader, token);
        }, _lifetime.Token);
    }

    // Git cannot compare a file with its filter missing, which is when its Git LFS state matters most. False for
    // any other file, or when that cannot be read either.
    private async Task<bool> UsesLfsAsync(Repository repository, FileChange file)
    {
        if (ContentSource is not { } reader) return false;
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            return (await reader.WorkingContentsAsync(repository, file, _lifetime.Token)).UsesLfs;
        }
        catch (Exception ex) when (IsFailure(ex) || ex is OperationCanceledException)
        {
            return false;
        }
    }
}
