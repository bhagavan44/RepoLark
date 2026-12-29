using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// Opening the repository, its files and its remote's page in other programs.
public partial class WorkspaceView
{
    internal IDesktopTools Tools { get; set; } = new DesktopTools();

    // Null takes the reader, which can tell a remote's address when it is Git's.
    internal IRemoteAddressReader? Remotes { get; set; }

    internal Func<Uri, Task<bool>>? OpenLink { get; set; }

    // The menu of the header's button, while it has been opened at least once.
    internal MenuFlyout? OpenMenu { get; private set; }

    private void WireOpen()
    {
        var working = LocalView.WorkingDiff;
        var commit = HistoryView.Details.CommitDiff;
        AddOpenTools(working, () => LocalView.Open?.File.Path);
        AddOpenTools(commit, () => HistoryView.Details.CommitFiles.Open?.Path);

        FetchedText.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        FetchedText.Bind(ToolTip.TipProperty, FetchedText.GetObservable(TextBlock.TextProperty));
        var header = (Grid)OpenButton.Parent!;
        header.SizeChanged += (_, _) => FitHeader(header);
        foreach (var part in header.Children.Skip(1)) part.SizeChanged += (_, _) => FitHeader(header);
    }

    // The buttons need more than a small window has at larger text. The time of the last fetch gives way first, then the branch.
    private void FitHeader(Grid header)
    {
        var fetched = FetchedText.IsVisible ? FetchedText.Bounds.Width : 0;
        var others = header.Children.Skip(1).Sum(part => part.Bounds.Width) + header.ColumnSpacing * (header.Children.Count - 1);
        var room = Math.Max(0, Math.Floor(header.Bounds.Width - others + Branch.Bounds.Width + fetched));
        Branch.MaxWidth = Math.Clamp(room, 40, 150);
        FetchedText.MaxWidth = Math.Max(0, room - Branch.Bounds.Width);
    }

    // A button above the diff, and two beside the notice of a file whose content cannot be shown.
    private void AddOpenTools(DiffView diff, Func<string?> path)
    {
        async void Edit()
        {
            if (path() is { } file) await OpenFileAsync(file, Problem);
        }

        async void Reveal()
        {
            if (path() is { } file) await RevealAsync(file);
        }

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(MenuEntry("Open in editor", Edit));
        menu.Items.Add(MenuEntry("Show in file manager", Reveal));
        var button = new Button { Content = "Open", Flyout = menu, Name = "OpenFileButton" };
        button.Classes.Add("small");
        AutomationProperties.SetName(button, "Open file");
        diff.Tools.Children.Add(button);

        var editor = new Button { Content = "Open in editor" };
        editor.Click += (_, _) => Edit();
        var folder = new Button { Content = "Show in file manager" };
        folder.Click += (_, _) => Reveal();
        editor.Classes.Add("small");
        folder.Classes.Add("small");
        var beside = new StackPanel
        {
            Name = "OpenInstead", Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            // Below the notice, which is in the middle.
            Margin = new Thickness(0, 96, 0, 0),
            Children = { editor, folder }
        };
        Grid.SetRow(beside, 1);
        ((Grid)diff.Content!).Children.Add(beside);

        // A narrow pane would cut them off, and Open above it has both too.
        void Update() => beside.IsVisible = diff.Bounds.Width is 0 or >= 360 && (diff.Notice.IsVisible && diff.Shown == null
            || diff.DiffLines.IsVisible && diff.DiffLines.ItemsSource?.OfType<DiffRow>()
                .Any(row => !row.IsCode && row.Line.Text.StartsWith("Binary files ", StringComparison.Ordinal)) == true);

        diff.Notice.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) Update();
        };
        diff.DiffLines.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemsSourceProperty || e.Property == IsVisibleProperty) Update();
        };
        diff.SizeChanged += (_, _) => Update();
    }

    private static MenuItem MenuEntry(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    private async void ShowOpenMenu(object? sender, RoutedEventArgs e)
    {
        if (Repository is not { } repository) return;
        var page = new MenuItem { IsEnabled = false };
        ShowPage(page, null, "Reading the remote…");
        var menu = OpenMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(MenuEntry("Show in file manager", async () => await RevealAsync(null)));
        menu.Items.Add(MenuEntry("Open in terminal", async () => await OpenWithAsync(async () =>
        {
            await Tools.OpenTerminalAsync(repository);
            return null;
        }, "Cannot open a terminal.", Problem)));
        menu.Items.Add(MenuEntry("Open in VS Code", async () => await OpenWithAsync(async () =>
        {
            await Tools.OpenVsCodeAsync(repository);
            return null;
        }, "Cannot open VS Code.", Problem)));
        menu.Items.Add(page);
        menu.ShowAt(OpenButton);
        var (link, why) = await FindPageAsync(repository);
        ShowPage(page, link, why);
    }

    // The entry for the remote's page. Without a link it is off and says why.
    private void ShowPage(MenuItem item, Uri? link, string? why)
    {
        var lines = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = "Open remote page" } } };
        if (why != null)
        {
            var reason = new TextBlock { Text = why, FontSize = 11, MaxWidth = 260, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            reason.Classes.Add("reason");
            lines.Children.Add(reason);
        }
        item.Header = lines;
        AutomationProperties.SetName(item, why == null ? "Open remote page" : $"Open remote page. {why}");
        item.IsEnabled = link != null;
        if (link == null) return;
        item.Click += async (_, _) => await OpenPageAsync(link);
    }

    // The https page of the remote, or why there is none.
    private async Task<(Uri? Link, string? Why)> FindPageAsync(Repository repository)
    {
        if ((Remotes ?? Reader as IRemoteAddressReader) is not { } remotes || !Trusted)
            return (null, "Cannot read the remote.");
        string? address;
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            address = await remotes.RemoteAddressAsync(repository, _lifetime.Token);
        }
        catch (Exception ex) when (IsFailure(ex) || ex is OperationCanceledException)
        {
            return (null, "Cannot read the remote.");
        }
        if (address == null) return (null, "There is no origin or only remote.");
        if (WebRemote.FromUrl(address) is not { } remote) return (null, "The remote's address has no web page.");
        var link = HostLinks.TypeOf(remote, State?.Settings.Hosts) is { } type ? HostLinks.Home(remote, type) : null;
        return link != null ? (link, null)
            : (null, $"No web page is known for {remote.Host}. Set its type in Settings > Hosts.");
    }

    private async Task OpenPageAsync(Uri link)
    {
        ForgetNotOpened(Problem);
        var open = OpenLink ?? (uri => TopLevel.GetTopLevel(this)!.Launcher.LaunchUriAsync(uri));
        if (!await open(link)) SayNotOpened(Problem, "Cannot open the browser.");
    }

    // The last failure to open something. The notes also hold what other work had to say, which opening does not clear.
    private string? _notOpened;

    private void SayNotOpened(ErrorNote note, string text) => note.Text = _notOpened = text;

    private void ForgetNotOpened(ErrorNote note)
    {
        if (_notOpened != null && note.Text == _notOpened) note.Text = null;
    }

    // Checked again on each use, as trust can be taken back while the tab is open.
    private bool Trusted => State == null || Item == null || State.IsTrusted(Item);

    private Task OpenFileAsync(string path, ErrorNote note) => OpenWithAsync(async () =>
    {
        await Tools.EditAsync(Repository!, path);
        return null;
    }, $"Cannot open {path}.", note);

    private Task RevealAsync(string? path) =>
        OpenWithAsync(() => Tools.RevealAsync(Repository!, path), "Cannot show it in the file manager.", Problem);

    private async Task OpenWithAsync(Func<Task<string?>> open, string failed, ErrorNote note)
    {
        if (Repository == null) return;
        ForgetNotOpened(note);
        if (!Trusted)
        {
            SayNotOpened(note, $"{failed} This repository is no longer trusted.");
            return;
        }
        try
        {
            if (await open() is { } instead) Tell(instead);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            SayNotOpened(note, $"{failed} {ex.Message}");
        }
    }
}
