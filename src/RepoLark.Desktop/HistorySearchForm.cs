using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What the user asks the whole history for, as typed.
internal sealed partial class HistorySearchForm : ObservableObject
{
    [ObservableProperty]
    public partial string? Text { get; set; }

    [ObservableProperty]
    public partial string? Author { get; set; }

    [ObservableProperty]
    public partial string? From { get; set; }

    [ObservableProperty]
    public partial string? To { get; set; }

    [ObservableProperty]
    public partial string? Path { get; set; }

    // Why the search cannot start.
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    public HistorySearchForm Copy() => new() { Text = Text, Author = Author, From = From, To = To, Path = Path };

    [RelayCommand]
    private void ClearText() => Text = null;

    [RelayCommand]
    private void ClearFilters() => Author = From = To = Path = Problem = null;

    public bool Check() => Build([]) != null;

    // Null, with the reason in Problem, when something typed cannot be searched for.
    public HistoryQuery? Build(IReadOnlyList<string> tips)
    {
        Problem = null;
        var from = Day(From);
        var to = Day(To);
        if (from == null && Trim(From) != null || to == null && Trim(To) != null) Problem = "Write dates like 2026-01-31.";
        else if (from > to) Problem = "The first date is after the last.";
        var path = PathInRepository();
        if (Trim(Path) != null && path == null) Problem ??= "Write the path from the top of the repository, such as src/app.";
        var query = new HistoryQuery(tips)
        {
            Text = Trim(Text), Author = Trim(Author), Path = path,
            From = from is { } first ? Local(first, TimeOnly.MinValue) : null,
            To = to is { } last ? Local(last, new(23, 59, 59)) : null
        };
        if (query is { Text: null, Author: null, Path: null, From: null, To: null }) Problem ??= "Type a message, an ID or a filter to search for.";
        return Problem == null ? query : null;
    }

    // In words, for above the results.
    public string Describe()
    {
        var parts = new List<string>();
        if (Trim(Text) is { } text) parts.Add($"message or ID has \"{text}\"");
        if (Trim(Author) is { } author) parts.Add($"author has \"{author}\"");
        if (Trim(From) is { } from) parts.Add($"from {from}");
        if (Trim(To) is { } to) parts.Add($"to {to}");
        if (PathInRepository() is { } path) parts.Add($"changed {path}");
        var all = string.Join(" · ", parts);
        return all.Length == 0 ? all : char.ToUpperInvariant(all[0]) + all[1..];
    }

    // Git would take a line break for the start of a second text to look for.
    private static string? Trim(string? value) =>
        value?.ReplaceLineEndings(" ").Replace("\0", "").Trim() is { Length: > 0 } text ? text : null;

    private static DateOnly? Day(string? value) =>
        DateOnly.TryParseExact(Trim(value), "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private static DateTimeOffset Local(DateOnly day, TimeOnly time)
    {
        var moment = day.ToDateTime(time, DateTimeKind.Unspecified);
        // The first and last years have no room for an offset. Git has no commits there.
        return day.Year is > 1 and < 9999 ? new(moment, TimeZoneInfo.Local.GetUtcOffset(moment)) : new(moment, TimeSpan.Zero);
    }

    private string? PathInRepository()
    {
        if (Trim(Path) is not { } path) return null;
        if (OperatingSystem.IsWindows()) path = path.Replace('\\', '/');
        if (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        return path.Length == 0 || System.IO.Path.IsPathRooted(path) || path.Split('/').Contains("..") ? null : path;
    }
}
