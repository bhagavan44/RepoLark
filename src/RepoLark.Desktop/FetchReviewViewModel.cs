using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// A remote to choose. Its name comes from the config, so nothing in it may change how the rest reads.
internal sealed record FetchChoice(GitRemote Remote)
{
    public string Name { get; } = new(Remote.Name.Where(c => !char.IsControl(c)).ToArray());
    public override string ToString() => Name;
}

// One Git directory to fetch into, with every chosen repository that shares it.
internal sealed partial class FetchReviewRow(AppState state, IReadOnlyList<RepositoryItem> entries) : ObservableObject
{
    private RepositoryItem _item = entries[0];
    private RepositoryTarget? _target;
    private bool _read;

    public IReadOnlyList<RepositoryItem> Entries { get; } = entries;
    public string Name { get; } = FetchPlan.NameOf(entries);
    public string? Shared { get; } = entries.Count == 1 ? null : "Worktrees of one repository. One fetch updates them all.";
    public string RemoteLabel => $"Remote of {Name}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChoice))]
    public partial IReadOnlyList<FetchChoice> Remotes { get; private set; } = [];

    public bool HasChoice => Remotes.Count > 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Address), nameof(Fetched), nameof(Problem), nameof(IsReady))]
    public partial FetchChoice? Remote { get; set; }

    // Why the repository cannot be fetched, whichever remote is chosen.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem), nameof(IsReady))]
    public partial string? Refusal { get; set; }

    public string? Problem => Refusal ?? (!_read ? null
        : Remotes.Count == 0 ? "It has no remote to fetch from."
        : Remote == null ? "Choose which remote to fetch."
        : Remote.Remote.Blocked);

    public bool IsReady => _read && Problem == null;
    public string? Address => !_read ? Refusal == null ? "Reading its remotes…" : null
        : Remote is { Remote.FetchUrls: [var address, ..] } ? $"{Remote.Name}: {address.Display}" : Remote?.Name;

    public string? Fetched => Remote == null ? null
        : state.Fetches.Of(_item, Remote.Remote.Name) is not { } time ? "Not fetched yet"
        : $"Fetched {(RelativeTime.Format(time, DateTimeOffset.Now) is { } age ? char.ToLower(age[0]) + age[1..] : time.LocalDateTime.ToString("d"))}";

    public FetchPlan ToPlan() => new(_item, Entries, Remote!.Remote, _target) { IsOnlyRemote = Remotes.Count == 1 };

    // Reads the config only. When one worktree cannot be read, another one of the same repository can stand in for it.
    public async Task ReadAsync(IRemoteReader? reader, string? preferred, CancellationToken token)
    {
        foreach (var entry in Entries)
        {
            try
            {
                using var slot = await state.Operations.ReadAsync(entry, token);
                if (state.RefusalOf(entry) is { } refusal) throw new RepositoryRefusedException(refusal);
                var target = entry.Target;
                var remotes = reader == null ? throw new IOException() : await reader.RemotesAsync(entry.Repository, token);
                (_item, _target, _read) = (entry, target, true);
                Remotes = remotes.Select(remote => new FetchChoice(remote)).ToArray();
                Refusal = null;
                Remote = Remotes.FirstOrDefault(choice => choice.Remote.Name == preferred) ?? Remotes.FirstOrDefault(choice => choice.Remote.IsDefault);
                // Without a remote to choose, only these say how it went.
                OnPropertyChanged(nameof(Problem));
                OnPropertyChanged(nameof(Address));
                return;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception)
            {
                Refusal ??= ex is RepositoryRefusedException ? ex.Message : ex is DirectoryNotFoundException ? "Folder not found."
                    : "Its remotes cannot be read.";
            }
        }
        OnPropertyChanged(nameof(Address));
    }
}

// The panel that shows what a fetch of the chosen repositories would contact, before it does.
internal sealed partial class FetchReviewViewModel(AppState state) : ObservableObject
{
    private static readonly StringComparer Paths =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private CancellationTokenSource? _reading;

    public Func<IRemoteReader?> Reader { get; set; } = () => null;
    public Action<IReadOnlyList<FetchPlan>> Approved { get; set; } = _ => { };

    [ObservableProperty] public partial bool IsOpen { get; private set; }

    public ObservableCollection<FetchReviewRow> Rows { get; } = [];

    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string About { get; private set; } = "";
    [ObservableProperty] public partial string StartText { get; private set; } = "Fetch";
    [ObservableProperty] public partial bool IsReading { get; private set; }

    private static string Count(int count) => $"{count:N0} {(count == 1 ? "repository" : "repositories")}";

    // Again holds what was reviewed before, so that another try starts from the same remotes.
    public async Task OpenAsync(IReadOnlyList<RepositoryItem> items, IReadOnlyList<FetchPlan>? again = null)
    {
        if (items.Count == 0 || IsOpen) return;
        var usable = items.Where(item => state.RefusalOf(item) == null).ToArray();
        // As before every read: notes where one listed by its folder leads now.
        foreach (var item in usable) state.Note(item);
        Rows.Clear();
        foreach (var shared in usable.GroupBy(item => item.Target?.CommonDirectory ?? item.Path, Paths)) Rows.Add(new(state, shared.ToArray()));
        foreach (var item in items.Except(usable)) Rows.Add(new(state, [item]) { Refusal = state.RefusalOf(item) });
        foreach (var row in Rows) row.PropertyChanged += (_, _) => Show();
        Title = $"Fetch {Count(items.Count)}";
        using var reading = _reading = new();
        (IsReading, IsOpen) = (true, true);
        Show();
        try
        {
            await Task.WhenAll(Rows.Where(row => row.Refusal == null).ToArray().Select(row =>
                row.ReadAsync(Reader(), again?.FirstOrDefault(plan => plan.Entries.Intersect(row.Entries).Any())?.Remote.Name, reading.Token)));
        }
        catch (OperationCanceledException)
        {
        }
        if (_reading != reading) return;
        (_reading, IsReading) = (null, false);
        Show();
    }

    private void Show()
    {
        var ready = Rows.Count(row => row.IsReady);
        var left = Rows.Count - ready;
        StartText = ready == 0 ? "Fetch" : $"Fetch {Count(ready)}";
        About = (IsReading ? "Reading the remotes. Nothing is contacted yet."
                : ready == 0 ? "None of these can be fetched as they are."
                : left == 0 ? "Nothing is contacted until you start."
                : $"Nothing is contacted until you start. {left:N0} {(left == 1 ? "is" : "are")} left out, for the reason shown.")
            + " A fetch updates what is known of the remote. Your branches and files stay as they are."
            + (IsReading ? "" : ready == 1 ? " You may be asked to sign in."
                : ready > 1 ? " No sign-in window opens: one that needs you to sign in is left for you to fetch by itself." : "");
        StartCommand.NotifyCanExecuteChanged();
    }

    private bool CanStart => !IsReading && Rows.Any(row => row.IsReady);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        var plans = Rows.Where(row => row.IsReady).Select(row => row.ToPlan()).ToArray();
        IsOpen = false;
        Approved(plans);
    }

    [RelayCommand]
    private void Cancel()
    {
        var reading = _reading;
        (_reading, IsReading, IsOpen) = (null, false, false);
        reading?.Cancel();
    }
}
