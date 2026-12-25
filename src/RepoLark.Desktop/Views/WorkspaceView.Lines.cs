using Avalonia.Automation;
using Avalonia.Controls;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Who last changed each line of a file.
public partial class WorkspaceView
{
    // Null takes the reader, which can answer when it is Git's.
    internal ILineAuthorReader? LineReader { get; set; }

    internal Button WorkingLineAuthors { get; private set; } = null!;
    internal Button CommitLineAuthors { get; private set; } = null!;

    private void WireLines()
    {
        const string tip = "Show the commit that last changed each line";
        var details = HistoryView.Details;
        CommitLineAuthors = AddLineAuthors(details.CommitDiff, CommitFileHistory, tip, async () =>
        {
            if (details.CommitFiles.Open is { } file && details.DataContext is Commit commit) await OpenLinesAsync(commit.Id, file.Path);
        });
        details.FileSelected += file =>
        {
            var deleted = file.Code[0] == 'D';
            CommitLineAuthors.IsEnabled = !deleted;
            ToolTip.SetTip(CommitLineAuthors, deleted
                ? "This commit deleted the file, so it has no lines here. Open an earlier commit from its file history." : tip);
        };
        WorkingLineAuthors = AddLineAuthors(LocalView.WorkingDiff, WorkingFileHistory,
            "Show the commit that last changed each line, without your uncommitted changes", async () =>
        {
            // HEAD still has a file renamed in the index under its old name.
            if (LocalView.Open?.File is { } file && _status?.Head is { } head)
                await OpenLinesAsync(head, file.OriginalPath ?? file.Path, working: true);
        });
        // Both ask HEAD about the file.
        LocalView.FileSelected += _ => WorkingLineAuthors.IsVisible = WorkingFileHistory.IsVisible;
    }

    private static Button AddLineAuthors(DiffView diff, Button after, string tip, Func<Task> open)
    {
        var button = new Button { Content = "Line authors" };
        button.Classes.Add("small");
        ToolTip.SetTip(button, tip);
        ToolTip.SetShowOnDisabled(button, true);
        AutomationProperties.SetName(button, "Line authors");
        button.Click += async (_, _) => await open();
        diff.Tools.Children.Insert(diff.Tools.Children.IndexOf(after) + 1, button);
        return button;
    }

    // Shows the lines over the history, and goes back the way a file's history does.
    private async Task OpenLinesAsync(string commitId, string path, bool working = false)
    {
        var asked = ++_lists;
        // A commit still being read would open over the lines.
        await ReadyForListAsync();
        if (asked != _lists || _lifetime.IsCancellationRequested || Repository is not { } repository
            || (LineReader ?? Reader as ILineAuthorReader) is not { } reader) return;

        async Task<LineAuthors> Read(CancellationToken token)
        {
            using var slot = await EnterReadAsync(token);
            return await reader.LineAuthorsAsync(repository, commitId, path, token);
        }

        var model = new LineAuthorsViewModel(Read, commit => _history!.Unlinked(commit), path, commitId, _lifetime.Token) { Working = working };
        var back = working ? "← Changes" : HistoryView.BackText;
        if (working) Show(View.History);
        HistoryView.Open(new LineAuthorsView(model, back), working ? () => BackToChanges(WorkingLineAuthors) : null);
        await model.ReadCommand.ExecuteAsync(null);
    }
}
