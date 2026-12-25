using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One line of a file with the commit that last changed it. Only the first line of a run by one commit names it.
internal sealed record LineRow(HistoryRow Source, LineRange Range, int Number, string Text, bool StartsRun, int TabWidth = 4,
    bool ShowSpaces = false)
{
    // Laying out one endless line would freeze the window.
    internal const int MaxWidth = 5000;

    public Commit Commit => Source.Commit;
    public string Age => Range.MayBeOlder ? "Oldest here" : Source.Age;
    public bool Separated => StartsRun && Number > 1;

    // Drawn as the diff draws an unchanged line.
    public string Code => new DiffRow(new(" " + (Text.Length <= MaxWidth ? Text : $"{Text[..MaxWidth]}… ({Text.Length - MaxWidth:N0} more characters)"),
        Number, Number), TabWidth, ShowSpaces).Code;

    public string Tip => string.Join('\n', Commit.Subject, $"{Commit.Author}, {Source.ExactTime}",
        $"{Commit.ShortId}, line {Range.OriginalStart + Number - Range.Start} of {Range.OriginalPath}");

    // Read aloud for the row. Someone who jumps into a run hears whose it is as well.
    public override string ToString() => $"Line {Number}, {Commit.Author}, {Age}, {Commit.ShortId}: {Code}";
}

// The lines of one file at one commit, which never changes, so they are read once. Only the newest read counts.
internal sealed partial class LineAuthorsViewModel(Func<CancellationToken, Task<LineAuthors>> read, Func<Commit, HistoryRow> describe,
    string file, string commitId, CancellationToken lifetime) : ObservableObject
{
    private CancellationTokenSource? _reading;
    // The read stopped only because the user looked away.
    private bool _left;

    public string File => file;

    // The file was opened from the changes, so the lines are the ones in HEAD.
    public bool Working { get; init; }

    [ObservableProperty]
    public partial IReadOnlyList<LineRow> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial bool Reading { get; private set; }

    // The read ended without an answer, because of an error or because the user stopped it.
    [ObservableProperty]
    public partial bool Stopped { get; private set; }

    // Why there are no lines.
    [ObservableProperty]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    public partial bool MayBeOlder { get; private set; }

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Caption))]
    public partial bool Moved { get; private set; }

    public string Caption => Working
        ? $"The file {(Moved ? "in" : "at HEAD,")} commit {commitId[..8]}{(Moved ? ", which was HEAD when you opened this" : "")}. Uncommitted changes are not included."
        : $"The file at commit {commitId[..8]}, with the commit that last changed each line.";

    [ObservableProperty]
    public partial Exception? Failure { get; private set; }

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    [RelayCommand]
    public void Cancel() => _reading?.Cancel();

    public void NoteHead(string? now) => Moved |= now != null && now != commitId;

    // Nobody is waiting for the lines any more. Coming back asks for them again.
    public void Leave()
    {
        if (_reading == null) return;
        _left = true;
        Cancel();
    }

    public void Return()
    {
        if (!_left) return;
        ReadCommand.Execute(null);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ReadAsync()
    {
        _reading?.Cancel();
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _reading = reading;
        _left = false;
        // Git can finish just as it is canceled, so an answer counts only while its read is still the newest.
        bool Current() => _reading == reading && !reading.IsCancellationRequested;
        Reading = true;
        Stopped = false;
        Problem = null;
        Failure = null;
        try
        {
            var lines = await read(reading.Token);
            if (Current()) Show(lines);
            else if (_reading == reading) Stopped = true;
        }
        catch (OperationCanceledException)
        {
            if (_reading == reading) Stopped = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            if (_reading != reading) return;
            Stopped = true;
            if (reading.IsCancellationRequested) return;
            Failure = ex;
            Problem = ex is RepositoryRefusedException ? ex.Message : "Cannot read the line authors.";
        }
        finally
        {
            if (_reading == reading)
            {
                _reading = null;
                Reading = false;
            }
        }
    }

    private void Show(LineAuthors lines)
    {
        Message = lines.Unavailable switch
        {
            LinesUnavailable.Missing => $"Commit {commitId[..8]} has no file with this name.",
            LinesUnavailable.Submodule => "This is a submodule. Open its own repository to see who changed its files.",
            LinesUnavailable.SymbolicLink => "This is a symbolic link, so it has no lines of its own.",
            LinesUnavailable.Binary => "This is a binary file, so it has no lines to show.",
            LinesUnavailable.TooLarge => $"This file is too large to show here. The limit is 2 MiB or {ILineAuthorReader.MaxLines:N0} lines.",
            _ => lines.Lines.Count == 0 ? "This file is empty." : null
        };
        // Every line of a commit shares its row, so selecting another one is not a new commit to open.
        var sources = new Dictionary<string, HistoryRow>(StringComparer.Ordinal);
        var rows = new List<LineRow>(lines.Lines.Count);
        foreach (var range in lines.Ranges)
        {
            if (!sources.TryGetValue(range.Commit.Id, out var source)) sources[range.Commit.Id] = source = describe(range.Commit);
            for (var number = range.Start; number < range.Start + range.Count; number++)
                rows.Add(new(source, range, number, lines.Lines[number - 1], rows.Count == 0 || rows[^1].Source != source));
        }
        MayBeOlder = lines.Ranges.Any(range => range.MayBeOlder);
        Rows = rows;
        if (rows.Count > 0)
            Summary = $"{Count(rows.Count, "line")} from {Count(sources.Count, "commit")}";
    }

    private static string Count(int count, string what) => $"{count:N0} {what}{(count == 1 ? "" : "s")}";
}
