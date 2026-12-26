using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Choosing which remote to fetch, and when each was last fetched.
public partial class WorkspaceView
{
    private IReadOnlyList<GitRemote> _remotes = [];
    // Whether the last read could tell which remotes there are.
    private bool _remotesKnown;

    // The remotes to choose from. Without them, Fetch still works and Git says what is wrong.
    private async Task<IReadOnlyList<GitRemote>> ReadRemotesAsync(Repository repository, CancellationToken token)
    {
        _remotesKnown = false;
        if (Reader is not IRemoteReader reader) return [];
        try
        {
            var remotes = await reader.RemotesAsync(repository, token);
            _remotesKnown = true;
            return remotes;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            return [];
        }
    }

    private void NoteFetched(string remote)
    {
        if (Item == null) return;
        // The time beside the repository is that of the remote it follows.
        if (_remotes.Count < 2 || _remotes.Any(r => r.IsDefault && r.Name == remote)) Item.FetchedAt = DateTimeOffset.Now;
        State?.Fetches.Note(Item, remote);
    }

    // When what the Fetch button asks was last fetched: by RepoLark, or by whatever last wrote FETCH_HEAD.
    private DateTimeOffset? LastFetched()
    {
        FetchFrom.IsVisible = _remotes.Count > 1;
        Fetch.CornerRadius = FetchFrom.IsVisible ? new(8, 0, 0, 8) : new(8);
        if (Repository == null || Item == null || State?.Fetches is not { } fetches) return null;
        var latest = fetches.Latest(Item);
        var known = _remotes.FirstOrDefault(r => r.IsDefault) is { } remote ? fetches.Of(Item, remote.Name)
            : _remotes.Count > 1 ? null : latest;
        var head = new FileInfo(Path.Combine(Repository.RootPath, ".git", "FETCH_HEAD"));
        // A fetch that failed leaves the file empty. The file does not say which of several remotes it was.
        return head.Exists && head.Length > 0 && !(fetches.ForgottenAt(Item) >= head.LastWriteTimeUtc) && IsFromHere(head) && !(latest >= head.LastWriteTimeUtc) && (known == null || _remotes.Count < 2)
            ? head.LastWriteTimeUtc : known;
    }

    // With one remote, a fetch from an address it no longer has says nothing about it.
    private bool IsFromHere(FileInfo head)
    {
        if (_remotes is not [{ FetchUrls: [var address, ..] }]) return true;
        try
        {
            using var reader = head.OpenText();
            return FetchHead.IsFrom(reader.ReadLine(), address);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            return true;
        }
    }

    internal MenuFlyout? RemoteMenu { get; private set; }

    private void ChooseRemote(object? sender, RoutedEventArgs e)
    {
        RemoteMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var remote in _remotes) RemoteMenu.Items.Add(RemoteItem(remote));
        RemoteMenu.ShowAt(FetchFrom);
    }

    private MenuItem RemoteItem(GitRemote remote)
    {
        // The name comes from the config, so nothing in it may change how the rest reads.
        var name = new string(remote.Name.Where(c => !char.IsControl(c)).ToArray());
        var address = remote.FetchUrls.Count > 0 ? remote.FetchUrls[0].Display : "";
        var fetched = Item == null ? null : State?.Fetches.Of(Item, remote.Name);
        var note = remote.Blocked ?? (fetched is not { } time ? "Not fetched yet"
            : $"Fetched {(RelativeTime.Format(time, DateTimeOffset.Now) is { } age ? char.ToLower(age[0]) + age[1..] : time.LocalDateTime.ToString("d"))}");
        TextBlock Line(string text, string brush, FontWeight weight = FontWeight.Normal)
        {
            // A TextBlock keeps an underscore in a name from becoming an access key.
            var line = new TextBlock { Text = text, FontWeight = weight, TextTrimming = TextTrimming.CharacterEllipsis };
            line[!TextBlock.ForegroundProperty] = line.GetResourceObservable(brush).ToBinding();
            return line;
        }

        var lines = new StackPanel { Spacing = 2, MaxWidth = 420 };
        lines.Children.Add(Line(name, remote.Blocked == null ? "Text" : "Muted", FontWeight.SemiBold));
        if (address.Length > 0) lines.Children.Add(Line(address, "Muted"));
        lines.Children.Add(Line(note, "Muted"));
        var item = new MenuItem { Header = lines, IsEnabled = remote.Blocked == null };
        AutomationProperties.SetName(item, string.Join(", ", new[] { name, address, note }.Where(part => part.Length > 0)));
        item.Click += async (_, _) => await FetchRemoteAsync(remote.Name);
        return item;
    }

    private Task<bool> FetchRemoteAsync(string remote) =>
        NetworkAsync(OperationKind.Fetch, "Fetching…", "Cannot fetch.", async (sync, repository, progress, token) =>
        {
            await sync.FetchRemoteAsync(repository, remote, Prune(), interactive: true, progress, token);
            NoteFetched(remote);
            if (Item != null) Item.SignInNeeded = false;
            return $"Fetched {remote}";
        });
}
