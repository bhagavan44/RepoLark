using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

public class RemoteWorkTests
{
    private static string Folder(string name) => Path.Combine(Path.GetTempPath(), "RepoLark-tests", name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static (MainWindow Window, Sync Sync, Store Store) Show(ThemePreference theme = ThemePreference.Light)
    {
        var store = new Store
        {
            State = new()
            {
                Repositories = [.. new[] { "api-gateway", "docs-site", "mobile-app" }.Select(n => new SavedRepository(Folder(n), false, default))]
            }
        };
        var summary = new RepositorySummary(new("main", "", [], "00000000") { Upstream = "origin/main", Ahead = 0, Behind = 3 },
            "github.com", DateTimeOffset.UtcNow);
        var reader = new WindowTests.Reader
        {
            Files = [],
            Remotes = [new("origin", [RemoteAddress.Parse("https://github.com/acme/orchard.git")], []) { IsDefault = true }],
            Known = new() { ["api-gateway"] = summary, ["docs-site"] = summary, ["mobile-app"] = summary }
        };
        var window = new MainWindow(reader, store, new SettingsStore { State = new() { Theme = theme } });
        var sync = new Sync();
        window.RemoteSync = sync;
        window.Show();
        window.UpdateLayout();
        return (window, sync, store);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task PullsTheTickedRepositoriesAndSaysWhyItSkippedOne(ThemePreference theme)
    {
        var (window, sync, _) = Show(theme);
        try
        {
            var home = window.Home;
            var list = window.Shell.AllRepositories;
            Assert.False(home.SelectionBar.IsVisible);
            list.SelectShownCommand.Execute(null);
            window.UpdateLayout();
            Assert.True(home.SelectionBar.IsVisible);
            Assert.Equal((true, "3 selected"), (home.SelectAll.IsChecked, list.SelectionText));
            WindowTests.Capture(window, $"{theme}-home-selected");

            sync.Diverged = "mobile-app";
            sync.Wait = new();
            Click(home.Pull);
            window.UpdateLayout();
            Assert.True(window.Work.IsRunning);
            Assert.False(home.SelectionBar.IsVisible);
            Assert.False(home.FetchAll.IsEnabled || home.Pull.IsEnabled || home.Fetch.IsEnabled);
            await WindowTests.WaitFor(() => window.Work.Rows[0].State == "Pulling, 7 of 12");
            Assert.Equal("Pulling 3 repositories", window.Work.Title);
            WindowTests.Capture(window, $"{theme}-home-pulling");

            sync.Wait.SetResult();
            await WindowTests.WaitFor(() => !window.Work.IsRunning);
            Assert.Equal(["3 commits pulled", "3 commits pulled", "Skipped, has diverged"], window.Work.Rows.Select(r => r.State));
            Assert.Equal("Pulled 2 repositories, skipped 1", window.Work.Title);
            Assert.True(home.FetchAll.IsEnabled);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-home-pulled");
            window.Work.CloseCommand.Execute(null);
            Assert.False(window.Work.IsOpen);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task StopLeavesTheRestAlone()
    {
        var (window, sync, _) = Show();
        try
        {
            window.Shell.AllRepositories.SelectShownCommand.Execute(null);
            sync.Wait = new();
            Click(window.Home.Pull);
            window.Work.StopCommand.Execute(null);
            await WindowTests.WaitFor(() => !window.Work.IsRunning);
            Assert.All(window.Work.Rows, row => Assert.Equal("Not pulled", row.State));
            Assert.Empty(sync.Pulled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ForgettingARepositoryStopsTheWorkThatIncludesIt()
    {
        var (window, sync, _) = Show();
        try
        {
            sync.Wait = new();
            Click(window.Home.FetchAll);
            window.Shell.Forget(window.Shell.State.Get(Folder("docs-site")));
            await WindowTests.WaitFor(() => !window.Work.IsRunning);
            Assert.All(window.Work.Rows, row => Assert.Equal("Not fetched", row.State));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FetchAllOpensNoSignInWindowAndMarksWhoNeedsOne()
    {
        var (window, sync, _) = Show();
        try
        {
            sync.SignIn = "docs-site";
            Click(window.Home.FetchAll);
            await WindowTests.WaitFor(() => !window.Work.IsRunning);
            Assert.Equal("Fetched 2 of 3 repositories", window.Work.Title);
            Assert.All(sync.Fetches, fetch => Assert.False(fetch.Interactive));
            Assert.All(sync.Fetches, fetch => Assert.True(fetch.Prune));
            var docs = window.Shell.State.Get(Folder("docs-site"));
            Assert.True(docs.SignInNeeded);
            Assert.Equal("Sign-in needed", docs.RemoteState);
            Assert.EndsWith("except docs-site", window.StatusBar.Message.Text);

            // Fetching just that one may ask.
            window.Work.CloseCommand.Execute(null);
            (sync.SignIn, docs.IsSelected) = (null, true);
            sync.Fetches.Clear();
            Click(window.Home.Fetch);
            await WindowTests.WaitFor(() => window.FetchReview.StartCommand.CanExecute(null));
            Assert.Empty(sync.RemotesFetched);
            window.FetchReview.StartCommand.Execute(null);
            await WindowTests.WaitFor(() => !window.Work.IsRunning);
            Assert.Equal("docs-site origin", Assert.Single(sync.RemotesFetched));
            Assert.True(sync.LastInteractive);
            Assert.False(docs.SignInNeeded);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherTryFetchesOnlyWhatWasMissed(bool stopped)
    {
        var (window, sync, _) = Show();
        try
        {
            Assert.False(window.Work.CanRetry);
            if (stopped) sync.Wait = new();
            else sync.SignIn = "docs-site";
            Click(window.Home.FetchAll);
            if (stopped) window.Work.StopCommand.Execute(null);
            await WindowTests.WaitFor(() => !window.Work.IsRunning);
            Assert.True(window.Work.CanRetry);
            Assert.Equal(stopped ? "Fetch 3 repositories again" : "Fetch docs-site again", window.Work.RetryText);
            window.UpdateLayout();
            Assert.True(window.Home.RetryWork.IsEffectivelyVisible);
            WindowTests.Capture(window, $"home-fetch-retry-{stopped}");

            (sync.Wait, sync.SignIn) = (null, null);
            sync.Fetches.Clear();
            await window.Work.RetryCommand.ExecuteAsync(null);
            Assert.False(window.Work.CanRetry);
            Assert.Equal(stopped ? 3 : 1, sync.Fetches.Count);
            // Only one repository by itself may show a sign-in window.
            Assert.All(sync.Fetches, fetch => Assert.Equal(!stopped, fetch.Interactive));
            Assert.All(window.Work.Rows, row => Assert.True(row.IsDone));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedWorktreesAreFetchedOnceForEachRemote(bool differ)
    {
        var (window, sync, _) = Show();
        try
        {
            foreach (var name in new[] { "api-gateway", "docs-site" })
                window.Shell.State.Get(Folder(name)).Target = new(Folder(name), Folder(name + ".git"), Folder("shared.git"));
            if (differ) sync.Remotes["docs-site"] = "fork";
            Click(window.Home.FetchAll);
            await WindowTests.WaitFor(() => !window.Work.IsRunning);
            Assert.Equal(differ ? 3 : 2, sync.Fetches.Count);
            Assert.Equal("Fetched 3 repositories", window.Work.Title);
            var shared = window.Work.Rows.Where(row => row.Name != "mobile-app").Select(row => row.State).ToArray();
            Assert.Equal(differ ? ["Fetched", "Fetched"] : ["Fetched", "Fetched with api-gateway"], shared);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void OpensTheTickedRepositoriesInTabs()
    {
        var (window, _, _) = Show();
        try
        {
            window.Shell.State.Get(Folder("docs-site")).IsSelected = true;
            window.Shell.State.Get(Folder("mobile-app")).IsSelected = true;
            Click(window.Home.OpenSelected);
            Assert.Equal(["docs-site", "mobile-app"], window.Shell.Tabs.OfType<RepositoryTab>().Select(t => t.Item.Name));
            Assert.Equal("docs-site", ((RepositoryTab)window.Shell.ActiveTab).Item.Name);
            Assert.Equal(0, window.Shell.AllRepositories.SelectedCount);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ClonesIntoANewFolderAndAsksBeforeTrustingIt(ThemePreference theme)
    {
        var (window, sync, store) = Show(theme);
        try
        {
            var home = window.Home;
            var clone = window.Cloning;
            Click(home.Clone);
            window.UpdateLayout();
            Assert.True(home.ClonePanel.IsVisible);
            Assert.False(home.Add.IsEffectivelyEnabled);
            Assert.False(clone.CloneCommand.CanExecute(null));
            clone.Url = "git@example.com:team/orchard.git";
            clone.Parent = Folder("copies");
            Assert.Equal("orchard", clone.Name);
            foreach (var bad in new[] { "..", "a/b", "" })
            {
                clone.Name = bad;
                Assert.False(clone.CloneCommand.CanExecute(null), bad);
            }
            clone.Url = "https://example.com/team/meadow/";
            Assert.Equal("meadow", clone.Name); // An emptied name follows the address again.
            WindowTests.Capture(window, $"{theme}-home-clone");

            sync.CloneFails = true;
            await clone.CloneCommand.ExecuteAsync(null);
            Assert.True(clone.IsOpen);
            Assert.Equal("The remote cannot be reached.", home.CloneError.Text);
            Assert.Equal("fatal: unable to access", home.CloneError.Detail);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-home-clone-failed");

            sync.CloneFails = false;
            await clone.CloneCommand.ExecuteAsync(null);
            Assert.False(clone.IsOpen);
            Assert.Equal(Path.Combine(Folder("copies"), "meadow"), sync.ClonedTo);
            var tab = Assert.IsType<RepositoryTab>(window.Shell.ActiveTab);
            Assert.False(window.Shell.State.IsTrusted(tab.Item));
            Assert.Equal(3, store.State.Repositories.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UnsafeCloneAddressNeverReachesSyncOrTheSuggestedFolder()
    {
        var (window, sync, _) = Show();
        try
        {
            var clone = window.Cloning;
            Click(window.Home.Clone);
            clone.Parent = Folder("copies");
            clone.Url = "https://host.invalid/repo?token=example";
            Assert.Empty(clone.Name);
            Assert.Equal(CloneAddress.Guidance, clone.Error);
            Assert.Null(clone.ErrorDetail);
            clone.Name = "repo";
            Assert.False(clone.CloneCommand.CanExecute(null));
            await clone.CloneCommand.ExecuteAsync(null);
            Assert.Null(sync.ClonedTo);
            clone.Url = "git@host.invalid:team/repo.git";
            Assert.Null(clone.Error);
            Assert.True(clone.CloneCommand.CanExecute(null));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ChecksSignInAndRemembersThePruningChoice()
    {
        var (window, sync, _) = Show();
        try
        {
            window.Shell.OpenSettings();
            var settings = (SettingsViewModel)window.Settings.DataContext!;
            settings.Section = settings.Sections.Single(s => s.Name == "Hosts");
            var github = settings.Groups.SelectMany(g => g.Rows).OfType<ActionRow>().Single(r => r.Label == "github.com");
            await github.Run.ExecuteAsync(null);
            Assert.Equal(("api-gateway", "Signed in to github.com"), (sync.Checked, settings.Message));

            settings.Section = settings.Sections.Single(s => s.Name == "Git");
            var prune = settings.Groups.SelectMany(g => g.Rows).OfType<SwitchRow>().Single(r => r.Label.StartsWith("Forget", StringComparison.Ordinal));
            Assert.True(prune.On);
            prune.On = false;
            Assert.False(window.Shell.State.Settings.PruneOnFetch);
        }
        finally
        {
            window.Close();
        }
    }

    internal sealed class Sync : IRemoteSync
    {
        public string? Diverged, SignIn, Checked, ClonedTo;
        public string Head = "a";
        public bool CloneFails;
        public string Line = "Receiving objects:  58% (7/12)";
        public TaskCompletionSource? Wait;
        public List<(string Name, bool Prune, bool Interactive)> Fetches { get; } = [];
        public List<string> Pulled { get; } = [];
        public Action? OnFetch;

        public async Task<FetchResult> FetchAsync(Repository r, bool prune, bool interactive, IProgress<string>? progress,
            CancellationToken token)
        {
            progress?.Report(Line);
            if (Wait != null) await Wait.Task.WaitAsync(token);
            if (r.Name == SignIn) throw new SyncException(SyncFailure.SignIn, "fatal: Authentication failed");
            Fetches.Add((r.Name, prune, interactive));
            OnFetch?.Invoke();
            return new(Remotes.GetValueOrDefault(r.Name, "origin"), false);
        }

        // The remote each repository follows, where it is not origin.
        public Dictionary<string, string> Remotes { get; } = [];
        public List<string> RemotesFetched { get; } = [];
        public bool LastInteractive { get; private set; }
        public List<StageMerge> Merges { get; } = [];
        public Func<StageMerge, Task<bool>> Merge { get; set; } = _ => Task.FromResult(true);

        public async Task FetchRemoteAsync(Repository r, string remote, bool prune, bool interactive, IProgress<string>? progress,
            CancellationToken token)
        {
            RemotesFetched.Add($"{r.Name} {remote}");
            LastInteractive = interactive;
            if (Wait != null) await Wait.Task.WaitAsync(token);
            if (r.Name == SignIn) throw new SyncException(SyncFailure.SignIn, "fatal: Authentication failed");
            OnFetch?.Invoke();
        }

        public Task<bool> MergeStageAsync(Repository r, StageMerge merge, bool interactive, IProgress<string>? progress,
            CancellationToken token)
        {
            Merges.Add(merge);
            return Merge(merge);
        }

        public Task<PullState> ReadPullStateAsync(Repository r, CancellationToken token) =>
            Task.FromResult(new PullState("refs/heads/main", Head, Remotes.GetValueOrDefault(r.Name, "origin"))
                { HasUpstream = true, UpstreamHead = "b", Behind = 3, Ahead = r.Name == Diverged ? 1 : 0 });

        public Task<int?> FastForwardAsync(Repository r, PullState state, bool allow, CancellationToken token)
        {
            Pulled.Add(r.Name);
            return Task.FromResult<int?>(state.Behind);
        }

        // Whether each merge or rebase asked for was a rebase, and what it leads to.
        public List<bool> Integrations { get; } = [];
        public Func<bool?> Integrate { get; set; } = () => true;
        public int Pushes { get; private set; }

        public Task<bool?> IntegrateAsync(Repository r, PullState state, bool rebase, CancellationToken token)
        {
            Integrations.Add(rebase);
            return Task.FromResult(Integrate());
        }

        // What the next pushes fail with, and each replacement asked for.
        public Queue<Exception> Refusals { get; } = [];
        public List<PullState> Replaced { get; } = [];

        public List<PushRequest> Requests { get; } = [];
        // How a push goes, where a test needs more than an exception.
        public Func<PushRequest, CancellationToken, Task<PushResult>>? OnPush { get; set; }

        // A push that makes the branch follow its destination counts as publishing.
        public Task<PushResult> PushAsync(Repository r, PushRequest request, bool i, IProgress<string>? p, CancellationToken t)
        {
            Requests.Add(request);
            if (request.Follow) Published++;
            else Pushes++;
            if (OnPush != null) return OnPush(request, t);
            if (request.Follow && PushError != null) return Task.FromException<PushResult>(PushError);
            return !request.Follow && Refusals.TryDequeue(out var refusal) ? Task.FromException<PushResult>(refusal)
                : Task.FromResult(new PushResult(request.Follow));
        }

        // What the remote says about a push that was cut off.
        public List<PushRequest> Checks { get; } = [];
        public Func<IReadOnlyList<PushedPlace>> OnCheck { get; set; } = () => throw new SyncException(SyncFailure.Offline, "fatal: unable to access");

        public Task<IReadOnlyList<PushedPlace>> CheckPushAsync(Repository r, PushRequest request, bool i, IProgress<string>? p,
            CancellationToken t)
        {
            Checks.Add(request);
            return Task.FromResult(OnCheck());
        }

        public List<PushRequest> Followed { get; } = [];

        public Task<PushResult> FollowAsync(Repository r, PushRequest request, CancellationToken t)
        {
            Followed.Add(request);
            return Task.FromResult(new PushResult(true));
        }

        public Func<bool> Replace { get; set; } = () => true;

        public Task<bool> ReplaceAsync(Repository r, PullState state, bool i, IProgress<string>? p, CancellationToken t)
        {
            Replaced.Add(state);
            return Task.FromResult(Replace());
        }

        public Exception? PushError { get; set; }
        public int Published { get; private set; }

        public Task CheckSignInAsync(Repository r, CancellationToken token)
        {
            Checked = r.Name;
            return Task.CompletedTask;
        }

        public Task CloneAsync(string url, string folder, bool interactive, IProgress<string>? progress, CancellationToken token)
        {
            if (CloneFails) throw new SyncException(SyncFailure.Offline, "fatal: unable to access");
            ClonedTo = folder;
            return Task.CompletedTask;
        }
    }
}
