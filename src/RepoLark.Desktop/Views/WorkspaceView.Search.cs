using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Searching every commit, and the history of one file.
public partial class WorkspaceView
{
    private int _lists;

    // Null takes the reader, which can search when it is Git's.
    internal IHistorySearcher? Searcher { get; set; }

    internal Button WorkingFileHistory { get; private set; } = null!;
    internal Button CommitFileHistory { get; private set; } = null!;

    private void WireSearch()
    {
        HistoryView.SearchRequested += async form => await OpenSearchAsync(form, null);
        CommitFileHistory = AddFileHistory(HistoryView.Details.CommitDiff, async () =>
        {
            if (HistoryView.Details.CommitFiles.Open is { } file) await OpenSearchAsync(new(), file.Path);
        });
        WorkingFileHistory = AddFileHistory(LocalView.WorkingDiff, async () =>
        {
            // HEAD still has a file renamed in the index under its old name.
            if (LocalView.Open?.File is { } file) await OpenSearchAsync(new(), file.OriginalPath ?? file.Path, working: true);
        });
        LocalView.FileSelected += entry => WorkingFileHistory.IsVisible = _status?.Head != null
            && entry.File is not ({ Untracked: true } or { Conflict: false, Code: ['A', ..] });
        WireLines();
    }

    private static Button AddFileHistory(DiffView diff, Func<Task> open)
    {
        var button = new Button { Content = "File history" };
        button.Classes.Add("small");
        ToolTip.SetTip(button, "Show the commits that changed this file");
        AutomationProperties.SetName(button, "File history");
        button.Click += async (_, _) => await open();
        // Beside the display options, so that what discards the file stays apart.
        diff.Tools.Children.Insert(diff.Tools.Children.IndexOf(diff.WrapLines) + 1, button);
        // Beside the path, the tools wrap before they leave it without room. Below it they have the whole width.
        diff.SizeChanged += (_, _) => diff.Tools.MaxWidth = Grid.GetRow(diff.Tools) > 0 ? double.PositiveInfinity
            : Math.Max(200, diff.Bounds.Width - 240);
        return button;
    }

    // Recover would hide the list. The history below it can still have to be read when that closes.
    private async Task ReadyForListAsync()
    {
        await _reading;
        if (!HistoryView.Recovering) return;
        HistoryView.CloseRecover();
        await _reading;
    }

    // To the button that led away from there.
    private void BackToChanges(Button from)
    {
        Show(View.Changes);
        from.Focus(NavigationMethod.Tab);
    }

    // Lists the commits over the history. Going back returns to what was there, or to the changes for a working file.
    private async Task OpenSearchAsync(HistorySearchForm form, string? file, bool working = false)
    {
        var asked = ++_lists;
        // A commit still being read would open over the new list.
        await ReadyForListAsync();
        if (asked != _lists || _lifetime.IsCancellationRequested || Repository is not { } repository
            || _status?.Head is not { } head || (Searcher ?? Reader as IHistorySearcher) is not { } searcher) return;

        async Task<HistorySearchPage> Read(HistoryQuery query, int start, CancellationToken token)
        {
            using var slot = await EnterReadAsync(token);
            return await searcher.SearchAsync(repository, query, start, token);
        }

        var model = new CommitSearchViewModel(Read, commit => _history!.Unlinked(commit), head, _lifetime.Token)
        {
            Form = form, File = file
        };
        model.Restarted += HistoryView.HideDetails;
        var back = working ? "← Changes" : HistoryView.BackText;
        if (working) Show(View.History);
        HistoryView.Open(new HistorySearchView(model, back), working ? () => BackToChanges(WorkingFileHistory) : null);
        await model.SearchCommand.ExecuteAsync(null);
    }
}
