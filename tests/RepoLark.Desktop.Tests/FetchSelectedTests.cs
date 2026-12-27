using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;
using static RepoLark.Desktop.Tests.AccessibilitySample;

namespace RepoLark.Desktop.Tests;

// Fetching the ticked repositories with real Git and remotes on this computer.
public sealed class FetchSelectedTests : IDisposable
{
    private readonly AccessibilitySample _sample = new(changes: false);
    private readonly TcpListener _private = new(IPAddress.Loopback, 0);

    private string Log => Path.Combine(_sample.Folder, "started");
    private string Gates => Path.Combine(_sample.Folder, "gates");
    private string Script => Path.Combine(_sample.Folder, "git-watched");

    public FetchSelectedTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows cannot start a script in the place of git.exe.");
        Directory.CreateDirectory(Gates);
        // Writes down where each Git starts. A fetch in a repository with a gate says that it began, and waits there.
        ShellScript.Write(Script, $"""
            printf '%s|%s\n' "$PWD" "$*" >> '{Log}'
            case " $* " in *" fetch --progress "*)
              gate='{Gates}/'$(basename "$PWD")
              if [ -p "$gate" ]; then : > "$gate.began"; read -r go < "$gate"; fi;;
            esac
            exec '{GitReader.Discover()}' "$@"
            """);
    }

    public void Dispose()
    {
        _private.Dispose();
        _sample.Dispose();
    }

    private string At(string name) => Path.Combine(_sample.Folder, name);

    private string Clone(string name, string? url = null)
    {
        _sample.Git(_sample.Folder, "clone", "--quiet", _sample.Remote, name);
        // What the test asks of this computer does not go through a proxy.
        _sample.Git(At(name), "config", "http.proxy", "");
        if (url != null) _sample.Git(At(name), "remote", "set-url", "origin", url);
        return At(name);
    }

    private static SavedRepository Trusted(string path) =>
        new(path, false, DateTimeOffset.UtcNow, Target: RepositoryInspector.Locate(path));

    private async Task<MainWindow> ShowAsync(IEnumerable<SavedRepository> repositories, params string[] folders)
    {
        var store = new Store { State = new() { Repositories = [.. repositories], Folders = [.. folders] } };
        var window = new MainWindow(new GitReader(Script), store) { RemoteSync = new GitRemoteSync(Script) };
        window.Show();
        await Until(() => window.Shell.State.Repositories.All(item => item.Status != null));
        await IdleAsync(window);
        return window;
    }

    private static RepositoryItem Item(MainWindow window, string name) => window.Shell.State.Repositories.Single(item => item.Name == name);
    private static WorkRow Row(MainWindow window, string name) => window.Work.Rows.Single(row => row.Item.Name == name);

    private static async Task ReviewAsync(MainWindow window, params string[] names)
    {
        foreach (var item in window.Shell.State.Repositories) item.IsSelected = names.Length == 0 || names.Contains(item.Name);
        window.Home.Fetch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ReadAsync(window);
    }

    private static async Task ReadAsync(MainWindow window)
    {
        await Until(() => window.FetchReview is { IsOpen: true, IsReading: false });
        await IdleAsync(window);
    }

    private static async Task DoneAsync(MainWindow window)
    {
        await Until(() => !window.Work.IsRunning);
        await IdleAsync(window);
    }

    private (string Folder, string Arguments)[] Started => File.ReadAllLines(Log).Select(line => line.Split('|', 2)).Select(p => (MacPaths.Short(p[0]), p[1])).ToArray();
    private string[] Fetched => Started.Where(start => start.Arguments.Contains(" fetch --progress ")).Select(start => Path.GetFileName(start.Folder)!).ToArray();

    // The branch, the index and the files, which a fetch leaves alone.
    private string State(string path)
    {
        var git = RepositoryInspector.Locate(path)!;
        var text = new StringBuilder(File.ReadAllText(Path.Combine(git.GitDirectory, "HEAD")));
        text.AppendLine(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(git.GitDirectory, "index")))));
        text.AppendLine(_sample.Git(path, "for-each-ref", "refs/heads"));
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            if (!file.Contains("/.git")) text.AppendLine($"{file} {File.GetLastWriteTimeUtc(file):O} {File.ReadAllText(file)}");
        return text.ToString();
    }

    // A server that asks everyone to sign in.
    private string AskToSignIn()
    {
        _private.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await _private.AcceptTcpClientAsync();
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream);
                    while (await reader.ReadLineAsync() is { Length: > 0 }) { }
                    await stream.WriteAsync("HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: Basic realm=\"x\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException or InvalidOperationException) { }
        });
        return $"http://127.0.0.1:{((IPEndPoint)_private.LocalEndpoint).Port}/team/private.git";
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task EachRepositoryGetsItsOwnResultAndOnlyTheFailedOnesAreTriedAgain(ThemePreference theme)
    {
        var linked = At("orchard-linked");
        _sample.Git(_sample.Local, "worktree", "add", "--quiet", "--track", "-b", "side", linked, "origin/main");
        string[] usable = [_sample.Local, linked, Clone("offline", "http://avery:s3cret@127.0.0.1:1/team/offline.git"), Clone("private", AskToSignIn())];
        var folder = Directory.CreateDirectory(At("team")).FullName;
        _sample.Git(folder, "clone", "--quiet", _sample.Remote, "guest");
        string[] blocked = [Path.Combine(folder, "guest"), Clone("moved"), Clone("gone")];
        _sample.Arrive(("guide.md", "guide\n"));
        var window = await ShowAsync([.. usable.Select(Trusted), Trusted(blocked[1]), Trusted(blocked[2]), Trusted(blocked[0]) with { FromFolder = true }], folder);
        window.Shell.State.Theme = theme;
        List<OperationEvent> events = [];
        window.Shell.State.Activity.Changed += events.Add;
        try
        {
            // What was trusted is not there any more: a link out of the trusted folder, another repository, and nothing.
            Directory.Delete(blocked[0], recursive: true);
            Directory.CreateSymbolicLink(blocked[0], Clone("outside"));
            Directory.Delete(blocked[1], recursive: true);
            _sample.Git(_sample.Folder, "clone", "--quiet", "--separate-git-dir", At("elsewhere.git"), _sample.Remote, "moved");
            Directory.Delete(blocked[2], recursive: true);
            File.Delete(Log);
            var before = usable.Select(State).ToArray();

            await ReviewAsync(window);
            var review = window.FetchReview;
            Assert.Equal("Fetch 7 repositories", review.Title);
            Assert.Equal("Fetch 3 repositories", review.StartText);
            Assert.Equal(6, review.Rows.Count);
            Assert.Equal(["orchard", "orchard-linked"], review.Rows.Single(row => row.Entries.Count > 1).Entries.Select(item => item.Name));
            FetchReviewRow Reviewed(string name) => review.Rows.Single(row => row.Entries[0].Name == name);
            Assert.Equal("origin: 127.0.0.1:1/team/offline", Reviewed("offline").Address);
            Assert.Equal("Not fetched yet", Reviewed("offline").Fetched);
            Assert.Equal("Not trusted. Open it to review it first.", Reviewed("guest").Problem);
            Assert.Equal("This folder now leads to a different repository. Open it to review it again.", Reviewed("moved").Problem);
            Assert.Equal("Folder not found.", Reviewed("gone").Problem);
            WindowTests.Capture(window, $"{theme}-fetch-review");
            Assert.Empty(Fetched);
            Assert.Empty(events);

            review.StartCommand.Execute(null);
            await DoneAsync(window);
            Assert.Equal("Fetched 1 of 3 repositories: 1 needs you to sign in, 1 could not be reached", window.Work.Title);
            Assert.Equal([("private", "Sign-in needed"), ("offline", "Cannot reach the remote"), ("orchard", "Fetched")],
                window.Work.Rows.Select(row => (row.Item.Name, row.State)));
            Assert.True(Row(window, "private").CanOpen);
            WindowTests.Capture(window, $"{theme}-fetch-results");
            Assert.Equal(0, window.Shell.AllRepositories.SelectedCount);

            // Once for both worktrees, and never where it was not allowed.
            Assert.Equal(["offline", "orchard", "private"], Fetched.Order());
            Assert.DoesNotContain(Started, start => blocked.Append(At("outside")).Any(path => start.Folder == path || start.Arguments.Contains(path)));
            Assert.Equal(before, usable.Select(State));

            // Both worktrees show what arrived. Only what was fetched has a new time.
            var state = window.Shell.State;
            await Until(() => new[] { "orchard", "orchard-linked" }.All(name => Item(window, name).Status?.Behind == 1));
            Assert.All(new[] { "orchard", "orchard-linked" }, name => Assert.NotNull(Item(window, name).FetchedAt));
            Assert.NotNull(state.Fetches.Of(Item(window, "orchard-linked"), "origin"));
            Assert.All(new[] { "offline", "private" }, name =>
                Assert.Equal((null, null), (Item(window, name).FetchedAt, state.Fetches.Latest(Item(window, name)))));
            Assert.Equal("To pull 2", window.Shell.AllRepositories.Filters.Where(f => f.Label == "To pull").Select(f => $"{f.Label} {f.Count}").Single());

            // One entry for each in the activity list, and no secret anywhere.
            Assert.Equal([("offline", OperationCause.Offline), ("orchard", OperationCause.None), ("private", OperationCause.SignIn)],
                events.Where(e => e.IsOver).OrderBy(e => e.Name, StringComparer.Ordinal).Select(e => (e.Name, e.Cause)));
            Assert.DoesNotContain("s3cret", string.Join('\n', window.Work.Rows.Select(row => row.Detail + row.Reason).Append(window.StatusBar.Message.Text)));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), text => AccessibilityAudit.TextOf(text).Contains("s3cret"));

            // Another try is a new selection to review, and leaves out what worked.
            File.Delete(Log);
            _sample.Git(At("offline"), "remote", "set-url", "origin", _sample.Remote);
            Assert.Equal("Try the failed ones again…", window.Work.RetryText);
            window.Work.RetryCommand.Execute(null);
            await ReadAsync(window);
            Assert.Equal(["offline", "private"], window.Shell.AllRepositories.Selected.Select(item => item.Name).Order());
            Assert.Equal(["offline", "private"], review.Rows.Select(row => row.Name).Order());
            Assert.Empty(Fetched);
            review.StartCommand.Execute(null);
            await DoneAsync(window);
            Assert.Equal(["offline", "private"], Fetched.Order());
            Assert.Equal("Fetched 1 of 2 repositories: 1 needs you to sign in", window.Work.Title);
            Assert.NotNull(state.Fetches.Of(Item(window, "offline"), "origin"));
            Assert.Equal(before, usable.Select(State));
        }
        finally { window.Close(); }
    }

    private void Hold(string name) => Run("mkfifo", Path.Combine(Gates, name));
    private bool Began(string name) => File.Exists(Path.Combine(Gates, name + ".began"));
    // The fetch is waiting for this, so it goes on at once.
    private void Release(string name) => Run("/bin/sh", "-c", "echo go > \"$1\"", "sh", Path.Combine(Gates, name));

    private static void Run(string program, params string[] arguments)
    {
        using var process = Process.Start(program, arguments);
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    [AvaloniaFact]
    public async Task FourRunAtOnceAndEachCanBeStoppedByItself()
    {
        string[] names = ["r1", "r2", "r3", "r4", "r5", "r6", "r7"];
        foreach (var name in names)
        {
            Clone(name);
            Hold(name);
        }
        _sample.Arrive(("guide.md", "guide\n"));
        var window = await ShowAsync(names.Select(name => Trusted(At(name))));
        try
        {
            var before = names.Select(name => State(At(name))).ToArray();
            await ReviewAsync(window);
            window.FetchReview.StartCommand.Execute(null);
            string[] Running() => names.Where(name => Row(window, name).Run.Latest.State == OperationState.Running).ToArray();
            await Until(() => names.Take(4).All(Began));
            Assert.Equal(names[..4], Running());
            Assert.All(names[4..], name => Assert.Equal("Waiting", Row(window, name).State));
            Assert.Equal("Stop all", window.Home.StopWork.Content);

            // Going elsewhere stops nothing.
            window.Shell.Open(At("r7"));
            await IdleAsync(window);
            Assert.True(window.Work.IsRunning);
            window.Shell.ActiveTab = window.Shell.Home;
            await IdleAsync(window);

            var stop = window.Home.WorkList.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Stop r1");
            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Began("r5"));
            Assert.Equal("Canceled", Row(window, "r1").State);
            Release("r2");
            await Until(() => Began("r6"));
            Assert.Equal("Fetched", Row(window, "r2").State);
            Assert.Equal(["r3", "r4", "r5", "r6"], Running());

            // One that waits is taken out of the queue.
            window.Work.StopCommand.Execute(null);
            await DoneAsync(window);
            Assert.Equal("Fetched 1 of 7 repositories: 5 canceled, 1 not started", window.Work.Title);
            Assert.Equal("Not started", Row(window, "r7").State);
            Assert.False(Began("r7"));
            Assert.Equal(before, names.Select(name => State(At(name))));
            Assert.All(names, name => Assert.Equal(name == "r2", window.Shell.State.Fetches.Of(Item(window, name), "origin") != null));

            Directory.Delete(Gates, recursive: true);
            File.Delete(Log);
            window.Work.RetryCommand.Execute(null);
            await ReadAsync(window);
            Assert.Equal(names.Except(["r2"]), window.Shell.AllRepositories.Selected.Select(item => item.Name));
            window.FetchReview.StartCommand.Execute(null);
            await DoneAsync(window);
            Assert.Equal("Fetched 6 repositories", window.Work.Title);
            Assert.False(window.Work.CanRetry);
            Assert.Equal(names.Except(["r2"]), Fetched.Order());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task WhatChangedAfterTheReviewIsNotFetched()
    {
        var folder = Directory.CreateDirectory(At("team")).FullName;
        _sample.Git(folder, "clone", "--quiet", _sample.Remote, "guest");
        var guest = Path.Combine(folder, "guest");
        // The review shows both of its addresses in the same way.
        _sample.Git(Clone("scheme"), "remote", "set-url", "origin", "https://127.0.0.1:1/team/scheme");
        var window = await ShowAsync([Trusted(Clone("address")), Trusted(At("scheme")), Trusted(Clone("same")), Trusted(guest) with { FromFolder = true }], folder);
        try
        {
            await ReviewAsync(window);
            // The new one is in a trusted folder too, and a read in the background takes note of it.
            Directory.Delete(guest, recursive: true);
            _sample.Git(folder, "clone", "--quiet", "--separate-git-dir", At("guest.git"), _sample.Remote, "guest");
            window.Shell.State.Note(Item(window, "guest"));
            _sample.Git(At("address"), "remote", "set-url", "origin", At("another.git"));
            _sample.Git(At("scheme"), "remote", "set-url", "origin", "http://127.0.0.1:1/team/scheme");
            File.Delete(Log);
            window.FetchReview.StartCommand.Execute(null);
            await DoneAsync(window);
            Assert.Equal("Fetched 1 of 4 repositories: 3 changed since the review", window.Work.Title);
            Assert.Equal(["same"], Fetched);
            Assert.Contains("address of origin changed", Row(window, "address").Reason);
            Assert.Contains("address of origin changed", Row(window, "scheme").Reason);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ARepositoryThatIsForgottenLeavesTheOthersRunning()
    {
        foreach (var name in new[] { "r1", "r2" })
        {
            Clone(name);
            Hold(name);
        }
        var window = await ShowAsync([Trusted(At("r1")), Trusted(At("r2"))]);
        try
        {
            await ReviewAsync(window);
            window.FetchReview.StartCommand.Execute(null);
            await Until(() => Began("r1") && Began("r2"));
            window.Shell.Forget(Item(window, "r1"));
            await Until(() => Row(window, "r1").State == "Canceled");
            Release("r2");
            await DoneAsync(window);
            Assert.Equal("Fetched", Row(window, "r2").State);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ARemoteIsChosenForEachAndKeptForAnotherTry()
    {
        Clone("many");
        // Neither followed nor called origin, so none is the default.
        _sample.Git(At("many"), "branch", "--unset-upstream");
        _sample.Git(At("many"), "remote", "rename", "origin", "first_one");
        _sample.Git(At("many"), "remote", "add", "second", "https://avery:s3cret@127.0.0.1:1/x.git");
        _sample.Git(At("many"), "remote", "add", "script", "ext::sh -c s3cret");
        Clone("none");
        _sample.Git(At("none"), "remote", "remove", "origin");
        var window = await ShowAsync([Trusted(At("many")), Trusted(At("none")), Trusted(_sample.Local)]);
        try
        {
            await ReviewAsync(window);
            var review = window.FetchReview;
            var many = review.Rows.Single(row => row.Name == "many");
            Assert.Equal("It has no remote to fetch from.", review.Rows.Single(row => row.Name == "none").Problem);
            Assert.Equal(("Choose which remote to fetch.", false), (many.Problem, many.IsReady));
            Assert.Equal("Fetch 1 repository", review.StartText);
            many.Remote = many.Remotes.Single(choice => choice.Name == "script");
            Assert.Equal(("Its address runs a helper program.", "script: ext::…"), (many.Problem, many.Address));
            many.Remote = many.Remotes.Single(choice => choice.Name == "second");
            Assert.Equal(("Fetch 2 repositories", "second: 127.0.0.1:1/x"), (review.StartText, many.Address));

            // Leaving the review contacts nothing and keeps the selection.
            review.CancelCommand.Execute(null);
            Assert.True(window.Home.Fetch.IsFocused);
            Assert.Equal(3, window.Shell.AllRepositories.SelectedCount);
            Assert.Empty(Fetched);

            await ReviewAsync(window, "many", "orchard");
            many = review.Rows.Single(row => row.Name == "many");
            many.Remote = many.Remotes.Single(choice => choice.Name == "second");
            _sample.Git(At("many"), "config", "http.proxy", "");
            review.StartCommand.Execute(null);
            await DoneAsync(window);
            Assert.False(Row(window, "many").IsDone);
            window.Work.RetryCommand.Execute(null);
            await ReadAsync(window);
            Assert.Equal("second", Assert.Single(review.Rows).Remote?.Name);
            review.Rows[0].Remote = review.Rows[0].Remotes.Single(choice => choice.Name == "first_one");
            Assert.Contains("may be asked to sign in", review.About);
            review.StartCommand.Execute(null);
            await DoneAsync(window);
            Assert.Equal("Fetched 1 repository", window.Work.Title);
            var state = window.Shell.State;
            Assert.Null(state.Fetches.Of(Item(window, "many"), "second"));
            Assert.NotNull(state.Fetches.Of(Item(window, "many"), "first_one"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task TheProgressAndTheResultsAreAccessible()
    {
        Clone("offline", "http://127.0.0.1:1/team/offline.git");
        Clone("private", AskToSignIn());
        Hold("orchard");
        var window = await ShowAsync([Trusted(_sample.Local), Trusted(At("offline")), Trusted(At("private"))]);
        var audit = new AccessibilityAudit(window);
        try
        {
            await ReviewAsync(window);
            window.FetchReview.StartCommand.Execute(null);
            await Until(() => Began("orchard") && Row(window, "offline").IsFailed && Row(window, "private").IsFailed);
            await IdleAsync(window);
            Assert.True(window.Home.WorkScroller.IsFocused);
            LookAtPanel("fetching");
            Release("orchard");
            await DoneAsync(window);
            Assert.True(audit.HasPlace);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(window.Home.WorkTitle));
            LookAtPanel("fetch results");
            audit.Walk("fetch results");
        }
        finally { window.Close(); }
        audit.Verify();

        // The panel lies over the corner of the page on purpose, so the page is not there to overlap with.
        void LookAtPanel(string where)
        {
            window.Home.Page.IsVisible = false;
            audit.Look(where);
            window.Home.Page.IsVisible = true;
            window.UpdateLayout();
        }
    }

    [AvaloniaFact]
    public async Task WhatArrivesWhileTheWindowIsMinimizedShowsOnceItIsBack()
    {
        Clone("closed");
        Hold("orchard");
        _sample.Arrive(("guide.md", "guide\n"));
        var window = await ShowAsync([Trusted(_sample.Local), Trusted(At("closed"))]);
        try
        {
            window.Shell.Open(_sample.Local);
            await IdleAsync(window);
            var workspace = window.ActiveView!.Workspace;
            await Until(() => workspace.IsWatching);
            window.Shell.ActiveTab = window.Shell.Home;
            await ReviewAsync(window);
            window.FetchReview.StartCommand.Execute(null);
            await Until(() => Began("orchard"));
            window.WindowState = WindowState.Minimized;
            Release("orchard");
            await DoneAsync(window);
            Assert.Equal("Fetched 2 repositories", window.Work.Title);
            await Task.Delay(700, TestContext.Current.CancellationToken);
            Assert.All(new[] { "orchard", "closed" }, name => Assert.Equal(0, Item(window, name).Status!.Behind));

            File.Delete(Log);
            window.WindowState = WindowState.Normal;
            await Until(() => new[] { "orchard", "closed" }.All(name => Item(window, name).Status?.Behind == 1));
            window.Shell.Open(_sample.Local);
            await Until(() => !workspace.IsBusy && workspace.SyncText.Text!.StartsWith("Pull", StringComparison.Ordinal), workspace.SyncText.Text);
            await Task.Delay(700, TestContext.Current.CancellationToken);
            await IdleAsync(window);
            // In the row, and once in full in the tab. The watcher's word about the same refs reads nothing twice.
            Assert.Single(Started, start => start.Folder == _sample.Local && start.Arguments.Contains("for-each-ref --sort=refname --format=%(HEAD)"));
        }
        finally { window.Close(); }
    }
}
