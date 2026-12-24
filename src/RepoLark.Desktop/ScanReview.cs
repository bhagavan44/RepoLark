using CommunityToolkit.Mvvm.ComponentModel;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

internal sealed partial class ScanChoice(ScanCandidate candidate) : ObservableObject
{
    public ScanCandidate Candidate { get; } = candidate;
    public string Path => RepositoryItem.Shorten(Candidate.Path);
    [ObservableProperty] public partial bool Selected { get; set; }
}

// Scanning never adds a trusted folder. Each checked tree goes through the same trust prompt as Open.
internal sealed partial class ScanReview(AppState state) : ObservableObject
{
    private CancellationTokenSource? _pending;
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial string Status { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ScanChoice> Choices { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> Notices { get; private set; } = [];

    public async Task FindAsync(string[] roots, CancellationToken lifetime)
    {
        Cancel();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _pending = scan;
        Busy = true;
        Status = "Looking for working trees…";
        Choices = [];
        Notices = [];
        try
        {
            var report = await Task.Run(() => RepositoryScanner.Discover(roots, RepositoryScanner.Depth, [], scan.Token), scan.Token);
            if (_pending != scan || scan.IsCancellationRequested) return;
            var known = state.Repositories.Select(i => i.Target?.WorkTree ?? i.Path).ToHashSet(
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            Choices = report.Candidates.Where(c => known.Add(c.Target.WorkTree)
                && !state.Repositories.Any(i => AppState.SamePath(i.Path, c.Path)))
                .OrderBy(c => c.Path).Select(c => new ScanChoice(c)).ToArray();
            Notices = report.Notices;
            Status = Choices.Count == 0 ? "No new working trees found."
                : $"Choose from {Choices.Count:N0} new working trees. Review trust for each selection.";
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (_pending == scan) Status = "Cannot scan the selected folders. Check folder access.";
        }
        finally
        {
            if (_pending == scan) { Busy = false; _pending = null; }
        }
    }

    public ScanCandidate[] Selection()
    {
        var selected = Choices.Where(c => c.Selected).Select(c => c.Candidate).ToArray();
        if (selected.Length == 0) Status = "Select a working tree to review.";
        return selected;
    }

    public void Cancel()
    {
        _pending?.Cancel();
        _pending = null;
        Busy = false;
    }

    // Called after the user has read the trust prompt for this exact target.
    public RepositoryItem? Approve(ScanCandidate candidate)
    {
        if (!Choices.Any(c => c.Selected && c.Candidate == candidate)) return null;
        var item = state.Get(candidate.Path);
        if (state.Repositories.Contains(item) || RepositoryInspector.Locate(candidate.Path) != candidate.Target) return null;
        item.Target = candidate.Target;
        return item;
    }
}
