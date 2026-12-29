using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop.Tests;

// The network is made up here, and so is the vault. GitHub is never asked.
public class PullRequestTests
{
    private const string Secret = "github_pat_do_not_show_me";
    private static readonly HostAccount Octocat = new(HostType.GitHub, "github.com", "octocat");
    private static readonly string Head = FakeGitHub.Commit;
    private static readonly string Tip = new('b', 40);

    internal sealed class Vault : ITokenVault
    {
        public Dictionary<HostAccount, HostToken> Kept { get; } = [];
        public bool Broken { get; set; }
        public int Reads { get; private set; }
        public string Name => "the test vault";
        private void Check()
        {
            if (Broken) throw new VaultException("The test vault is locked.");
        }
        public Task<HostToken?> ReadAsync(HostAccount account)
        {
            Reads++;
            try { Check(); } catch (VaultException ex) { return Task.FromException<HostToken?>(ex); }
            return Task.FromResult(Kept.GetValueOrDefault(account));
        }
        public Task SaveAsync(HostAccount account, HostToken token)
        {
            try { Check(); } catch (VaultException ex) { return Task.FromException(ex); }
            Kept[account] = token;
            return Task.CompletedTask;
        }
        public Task DeleteAsync(HostAccount account)
        {
            try { Check(); } catch (VaultException ex) { return Task.FromException(ex); }
            Kept.Remove(account);
            return Task.CompletedTask;
        }
    }

    internal sealed class Remote : IPublishedBranchReader
    {
        public string? Tip { get; set; } = Head;
        public int Asked { get; private set; }
        public Task<string?> PublishedTipAsync(Repository trustedRoot, PushRequest request, RemoteAddress address, bool interactive, CancellationToken token)
        {
            Asked++;
            return Task.FromResult(Tip);
        }
    }

    private static GitRemote Named(string name, string path, bool chosen = false)
    {
        var address = RemoteAddress.Parse($"https://me:s3cret@github.com/{path}.git");
        return new(name, [address], [address]) { IsDefault = chosen };
    }

    private sealed class Scene : IDisposable
    {
        public FakeGitHub Hub { get; } = new();
        public Vault Vault { get; } = new();
        public Remote Remote { get; } = new();
        public WindowTests.Reader Reader { get; }
        public SettingsStore Settings { get; }
        public MainWindow Window { get; }
        public WorkspaceView Workspace { get; private set; } = null!;
        public List<Uri> Opened { get; } = [];
        public int Ahead { get; set; }
        public bool Published { get; set; } = true;
        private readonly GitHubPullRequests _adapter;

        public Scene(bool account = true, ThemePreference theme = ThemePreference.Light, double height = 860, SqliteWorkspaceStore? store = null, params GitRemote[] remotes)
        {
            if (remotes.Length == 0) remotes = [Named("origin", "acme/orchard", true)];
            Reader = new()
            {
                Files = [], Remotes = remotes, Branch = new("feature/login", "origin/feature/login", [], Head) { Upstream = "origin/feature/login" },
                Plan = (_, _) => new("feature/login", Head, remotes, remotes[0], "feature/login", new(Head, Head) { Ahead = Ahead })
                    { Known = Published ? Head : null, Tracking = "refs/remotes/origin/feature/login", Follows = true, FollowsTarget = true }
            };
            Settings = new() { State = new() { Theme = theme, Accounts = account ? new([Octocat]) : new() } };
            if (account) Vault.Kept[Octocat] = HostToken.Parse(Secret)!;
            _adapter = new(Hub);
            Window = new(Reader, (IWorkspaceStore?)store ?? new Store(), (ISettingsStore?)store ?? Settings) { RemoteSync = new RemoteWorkTests.Sync { Head = Head }, Height = height };
            (Window.Accounts.Vault, Window.Accounts.Hosts) = (Vault, [_adapter]);
            Window.Show();
        }

        public async Task<Scene> OpenAsync()
        {
            await Window.OpenAsync(new("Projects/Orchard"));
            Workspace = Window.ActiveView!.Workspace;
            Workspace.Published = Remote;
            Workspace.OpenLink = link =>
            {
                Opened.Add(link);
                return Task.FromResult(true);
            };
            Window.UpdateLayout();
            return this;
        }

        public PullRequestsViewModel List => Workspace.PullRequests.Model;
        public PullRequestFormView Form => Workspace.PullRequestForm;

        public async Task<Scene> ListAsync()
        {
            Workspace.Nav.SelectedIndex = 4;
            await Until(() => !List.IsReading);
            Window.UpdateLayout();
            return this;
        }

        public async Task<Scene> WriteAsync()
        {
            await ListAsync();
            Press(Workspace.PullRequests.Create);
            await Until(() => Form.Create.IsEffectivelyVisible || Form.Act.IsEffectivelyVisible || Form.Check.IsEffectivelyVisible);
            Window.UpdateLayout();
            return this;
        }

        public void Capture(string name) => WindowTests.Capture(Window, $"{Window.ActualThemeVariant.Key}-{name}");

        public void Dispose()
        {
            Window.Close();
            _adapter.Dispose();
        }
    }

    internal static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    internal static void Press(Button button)
    {
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, $"{button.Name} cannot be pressed");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal static AccountRow Row(MainWindow window, string host = "github.com")
    {
        window.Shell.OpenSettings();
        var model = (SettingsViewModel)window.Settings.DataContext!;
        model.Section = model.Sections.First(section => section.Name == "Hosts");
        window.UpdateLayout();
        return model.Groups.SelectMany(group => group.Rows).OfType<AccountRow>().Single(row => row.Label == host);
    }

    private static string Message(MainWindow window) => ((SettingsViewModel)window.Settings.DataContext!).Message ?? "";

    [AvaloniaFact]
    public async Task WithoutAnAccountNothingIsAskedOfAnyone()
    {
        using var scene = await new Scene(account: false).OpenAsync();
        Assert.False(scene.Workspace.PullRequestsNav.IsVisible);
        foreach (var view in new[] { 1, 2, 3, 0 }) scene.Workspace.Nav.SelectedIndex = view;
        scene.Workspace.Reload();
        await Until(() => !scene.Workspace.IsBusy);
        Assert.Equal("Not connected", Row(scene.Window).State);
        Assert.Empty(scene.Hub.Requests);
        Assert.Equal((0, 0), (scene.Vault.Reads, scene.Remote.Asked));
    }

    [AvaloniaFact]
    public async Task WithAnAccountNothingIsAskedUntilTheViewIsOpened()
    {
        using var scene = await new Scene().OpenAsync();
        scene.Workspace.Reload();
        await Until(() => !scene.Workspace.IsBusy);
        Assert.True(scene.Workspace.PullRequestsNav.IsVisible);
        Assert.Empty(scene.Hub.Requests);
        Assert.Equal(0, scene.Vault.Reads);
        await scene.ListAsync();
        var asked = scene.Hub.Requests.Count;
        Assert.True(asked > 0);
        // Reading the repository again is no reason to ask the host again.
        scene.Workspace.Changed(null);
        await Until(() => !scene.Workspace.IsBusy);
        scene.Workspace.Nav.SelectedIndex = 0;
        scene.Workspace.Nav.SelectedIndex = 4;
        Assert.Equal(asked, scene.Hub.Requests.Count);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task AnAccountIsConnectedAndDisconnected(ThemePreference theme)
    {
        using var scene = await new Scene(account: false, theme).OpenAsync();
        var row = Row(scene.Window);
        row.OpenCommand.Execute(null);
        row.Token = "not a token";
        await row.ConnectCommand.ExecuteAsync(null);
        Assert.StartsWith("That is not a token.", row.Problem);
        Assert.Empty(scene.Hub.Requests);
        scene.Window.UpdateLayout();
        scene.Capture("account-form");
        var box = scene.Window.Settings.GetVisualDescendants().OfType<TextBox>().Single(b => b.PlaceholderText == "Access token");
        Assert.Equal('•', box.PasswordChar);

        scene.Hub.Answer = (_, _) => Task.FromResult(FakeGitHub.Json("{}", HttpStatusCode.Unauthorized));
        row.Token = Secret;
        await row.ConnectCommand.ExecuteAsync(null);
        Assert.StartsWith("GitHub did not accept this token.", row.Problem);
        Assert.Empty(scene.Vault.Kept);

        scene.Hub.Answer = (asked, _) => Task.FromResult(scene.Hub.Usual(asked));
        await row.ConnectCommand.ExecuteAsync(null);
        Assert.Equal("Connected as octocat. The token is in the test vault.", row.State);
        Assert.StartsWith("The token reaches 2 repositories: acme/orchard, octocat/orchard. It expires on ", row.Reach);
        Assert.Equal((false, ""), (row.IsOpen, row.Token));
        Assert.Equal(Secret, scene.Vault.Kept[Octocat].Reveal());
        Assert.Equal([Octocat], scene.Settings.State.Accounts);
        Assert.True(scene.Workspace.PullRequestsNav.IsVisible);
        scene.Window.UpdateLayout();
        scene.Capture("account-connected");

        // The vault does not let go of it, so the account does not pretend to be gone.
        scene.Vault.Broken = true;
        await row.DisconnectCommand.ExecuteAsync(null);
        Assert.Contains("octocat stays connected", row.Problem);
        Assert.Single(scene.Settings.State.Accounts);
        scene.Vault.Broken = false;
        await row.DisconnectCommand.ExecuteAsync(null);
        Assert.Contains("Revoke it on GitHub", Message(scene.Window));
        Assert.Empty(scene.Vault.Kept);
        Assert.Empty(scene.Settings.State.Accounts);
        Assert.False(scene.Workspace.PullRequestsNav.IsVisible);
    }

    [AvaloniaFact]
    public async Task WithoutAVaultATokenCanStayUntilTheAppCloses()
    {
        using var scene = await new Scene(account: false).OpenAsync();
        scene.Vault.Broken = true;
        var row = Row(scene.Window);
        row.OpenCommand.Execute(null);
        row.Token = Secret;
        await row.ConnectCommand.ExecuteAsync(null);
        Assert.Equal("GitHub accepted the token of octocat, but it was not saved. The test vault is locked.", row.Problem);
        Assert.False(row.IsConnected);
        row.KeepUntilClosedCommand.Execute(null);
        Assert.Equal("Connected as octocat, until RepoLark closes", row.State);
        Assert.Empty(scene.Settings.State.Accounts);
        await scene.ListAsync();
        Assert.True(scene.List.IsRead);
        await row.DisconnectCommand.ExecuteAsync(null);
        Assert.False(row.IsConnected);
    }

    [AvaloniaFact]
    public async Task AServerOfOnesOwnIsOfferedOnceItsTypeIsSet()
    {
        using var scene = await new Scene(account: false).OpenAsync();
        var model = (SettingsViewModel)scene.Window.Settings.DataContext!;
        Row(scene.Window);
        scene.Window.Shell.State.Settings = scene.Window.Shell.State.Settings with
        {
            Hosts = new([new("git.example.com", HostType.GitHub), new("lab.example.com", HostType.GitLab), new("what.example.com", null)])
        };
        Assert.Equal(["github.com", "git.example.com"], model.Groups.SelectMany(group => group.Rows).OfType<AccountRow>().Select(row => row.Label));
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task TheListShowsReviewsChecksAndLinks(ThemePreference theme)
    {
        using var scene = await new Scene(theme: theme).OpenAsync();
        scene.Hub.Open.AddRange([
            FakeGitHub.Pull(12, "Keep the filter when switching views"),
            FakeGitHub.Pull(9, "A title that is far too long to fit on one line of this list, whatever the width of the window happens to be, and then some more words", from: "octocat/orchard")
                .Replace("\"draft\":false", "\"draft\":true"),
            FakeGitHub.Pull(7, "\\u202Emoc.live [x](javascript:alert)").Replace("\"requested_reviewers\":[]", "\"requested_reviewers\":[{}]")]);
        scene.Hub.Answer = (asked, _) => Task.FromResult(asked.Address.AbsolutePath.EndsWith("/pulls")
            ? asked.Address.Query.EndsWith("&page=2") ? FakeGitHub.Json($"[{FakeGitHub.Pull(7, "Moved here")},{FakeGitHub.Pull(3, "Old")}]")
                : FakeGitHub.Json($"[{string.Join(',', scene.Hub.Open)}]", headers: ("Link", "<https://api.github.com/x?page=2>; rel=\"next\""))
            : scene.Hub.Usual(asked));
        await scene.ListAsync();
        Assert.Equal([12, 9, 7], scene.List.Rows.Select(row => row.Request.Number));
        Assert.Equal(("Approved", "Checks passed"), (scene.List.Rows[0].Review, scene.List.Rows[0].ChecksText));
        Assert.Equal("octocat · octocat/orchard:feature/login → main", scene.List.Rows[1].Origin);
        Assert.Equal(("Waiting for review", "moc.live [x](javascript:alert)"), (scene.List.Rows[2].Review, scene.List.Rows[2].Title));
        scene.Capture("pull-requests");

        // The answers say https://evil.example, which is not where a link leads.
        foreach (var link in scene.Workspace.PullRequests.List.GetVisualDescendants().OfType<Button>().Take(2)) Press(link);
        Assert.Equal(["https://github.com/acme/orchard/pull/12", "https://github.com/acme/orchard/pull/12/checks"], scene.Opened.Select(link => link.AbsoluteUri));

        Press(scene.Workspace.PullRequests.More);
        await Until(() => !scene.List.IsReading);
        Assert.Equal([12, 9, 7, 3], scene.List.Rows.Select(row => row.Request.Number));
        Assert.False(scene.Workspace.PullRequests.More.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ARevokedTokenAsksToSignInAgain(ThemePreference theme)
    {
        using var scene = await new Scene(theme: theme).OpenAsync();
        scene.Hub.Answer = (_, _) => Task.FromResult(FakeGitHub.Json("{}", HttpStatusCode.Unauthorized));
        await scene.ListAsync();
        Assert.StartsWith("GitHub did not accept the token.", scene.List.Problem);
        scene.Capture("pull-requests-revoked");
        // It is not sent again.
        var asked = scene.Hub.Requests.Count;
        Press(scene.Workspace.PullRequests.Again);
        await Until(() => !scene.List.IsReading);
        Assert.Equal(asked, scene.Hub.Requests.Count);
        // The rest goes on.
        scene.Workspace.Nav.SelectedIndex = 0;
        scene.Workspace.Reload();
        await Until(() => !scene.Workspace.IsBusy);
        Assert.Null(scene.Workspace.Problem.Text);

        scene.Workspace.Nav.SelectedIndex = 4;
        Press(scene.Workspace.PullRequests.OpenSettings);
        var row = Row(scene.Window);
        Assert.True(row.NeedsSignIn);
        scene.Hub.Answer = (request, _) => Task.FromResult(scene.Hub.Usual(request));
        row.OpenCommand.Execute(null);
        row.Token = "github_pat_new";
        await row.ConnectCommand.ExecuteAsync(null);
        Assert.Null(scene.List.Problem);
        await scene.Window.OpenAsync(new("Projects/Orchard"));
        Press(scene.Workspace.PullRequests.Read);
        await Until(() => scene.List.IsRead && !scene.List.IsReading);
        Assert.Equal("github_pat_new", scene.Hub.Requests[^1].Token);
    }

    [AvaloniaFact]
    public async Task ProblemsSayWhatToDoAndReadingCanBeStopped()
    {
        using var scene = await new Scene().OpenAsync();
        var reset = DateTimeOffset.Now.AddMinutes(1);
        scene.Hub.Answer = (_, _) => Task.FromResult(FakeGitHub.Json("{}", HttpStatusCode.Forbidden,
            ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", reset.ToUnixTimeSeconds().ToString())));
        await scene.ListAsync();
        Assert.Contains("It takes them again at ", scene.List.Problem);
        scene.Hub.Answer = (_, _) => throw new HttpRequestException(HttpRequestError.ConnectionError);
        Press(scene.Workspace.PullRequests.Again);
        await Until(() => !scene.List.IsReading);
        Assert.Contains("Everything else in RepoLark works without it.", scene.List.Problem);

        scene.Hub.Answer = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return null!;
        };
        Press(scene.Workspace.PullRequests.Again);
        await Until(() => scene.Workspace.PullRequests.Stop.IsVisible);
        // Local work does not wait.
        scene.Workspace.Reload();
        await Until(() => !scene.Workspace.IsBusy);
        Assert.True(scene.List.IsReading);
        Press(scene.Workspace.PullRequests.Stop);
        await Until(() => !scene.List.IsReading);
        Assert.False(scene.List.HasProblem);

        // One check that cannot be read does not take the list away.
        scene.Hub.Open.Add(FakeGitHub.Pull(1, "One"));
        scene.Hub.Answer = (asked, _) => Task.FromResult(asked.Address.AbsolutePath.EndsWith("/reviews")
            ? FakeGitHub.Json("", HttpStatusCode.BadGateway) : scene.Hub.Usual(asked));
        Press(scene.Workspace.PullRequests.Read);
        await Until(() => scene.List.IsRead && !scene.List.IsReading);
        Assert.Single(scene.List.Rows);
        Assert.StartsWith("Not every review and check was read.", scene.List.Note);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light, 860)]
    [InlineData(ThemePreference.Dark, 860)]
    [InlineData(ThemePreference.Light, 600)]
    public async Task AForkOffersWhereItCameFromAndSendsWhatWasReviewed(ThemePreference theme, double height)
    {
        using var scene = await new Scene(theme: theme, height: height,
            remotes: [Named("origin", "octocat/orchard", true), Named("upstream", "acme/orchard")]).OpenAsync();
        scene.Hub.Answer = (asked, _) => Task.FromResult(asked.Address.AbsolutePath switch
        {
            "/repos/octocat/orchard" => FakeGitHub.Json("""{"full_name":"octocat/orchard","default_branch":"mine","parent":{"full_name":"acme/orchard"}}"""),
            _ => scene.Hub.Usual(asked)
        });
        await scene.WriteAsync();
        Assert.Equal("acme/orchard", scene.List.Chosen!.Path);
        var form = scene.Form;
        Assert.Equal(["acme/orchard", "octocat/orchard"], form.TargetBox.Items.Cast<HostedProject>().Select(target => target.Repository.Path));
        Assert.Equal(("acme/orchard", "main", "Login"), (form.Target!.Repository.Path, form.TargetBranch, form.TitleBox.Text));
        Assert.Empty(scene.Hub.Sent);
        scene.Capture($"pull-request-form-{height}");
        Assert.True(form.Create.TranslatePoint(new(0, form.Create.Bounds.Height), scene.Window)!.Value.Y < height);

        // Into itself makes no sense, and an odd name neither.
        form.TargetBox.SelectedIndex = 1;
        Assert.Equal("mine", form.BranchBox.Text);
        form.BranchBox.Text = "feature/login";
        Assert.Equal("A branch cannot be merged into itself.", form.TargetProblem.Text);
        form.BranchBox.Text = "a..b";
        Assert.False(form.Create.IsEnabled);
        form.TargetBox.SelectedIndex = 0;
        form.BranchBox.Text = "main";
        form.TitleBox.Text = " Add the login ";
        form.DescriptionBox.Text = "Why\nand how";
        form.DraftBox.IsChecked = true;
        Assert.Equal("Create draft", form.Create.Content);
        Press(form.Create);
        await Until(() => !form.IsVisible);
        var sent = Assert.Single(scene.Hub.Sent);
        Assert.Equal("/repos/acme/orchard/pulls", sent.Address.AbsolutePath);
        Assert.Contains("\"head\":\"octocat:feature/login\"", sent.Body);
        Assert.Contains("\"title\":\"Add the login\"", sent.Body);
        Assert.Equal("Created pull request #77 in acme/orchard.", scene.Workspace.BarText.Text);
        Assert.Equal(2, scene.Remote.Asked);
        Press(scene.Workspace.BarAction);
        await Until(() => scene.Opened.Count == 1);
        Assert.Equal("https://github.com/acme/orchard/pull/77", scene.Opened[0].AbsoluteUri);
        // The list has it too.
        await Until(() => scene.List.Rows.Any(row => row.Request.Number == 77));
    }

    [AvaloniaFact]
    public async Task ABranchThatIsNotOnTheRemoteLeadsToPush()
    {
        using var scene = await new Scene().OpenAsync();
        scene.Ahead = 2;
        await scene.WriteAsync();
        Assert.Equal(("2 commits of feature/login are not pushed yet.", "Push…"), (scene.Form.Body.Text, scene.Form.Act.Content));
        scene.Published = false;
        await scene.WriteAsync();
        await Until(() => scene.Form.Act.Content is "Publish…");
        scene.Capture("pull-request-publish-first");
        Press(scene.Form.Act);
        await Until(() => scene.Workspace.PushReview.IsVisible);
        Assert.False(scene.Form.IsVisible);
        Assert.Equal(0, scene.Remote.Asked);

        // What was fetched last says it is there, and the remote says otherwise.
        (scene.Published, scene.Ahead, scene.Remote.Tip) = (true, 0, Tip);
        await scene.WriteAsync();
        await Until(() => scene.Form.Act.Content is "Fetch");
        Assert.Equal("origin/feature/login has moved since the last fetch. Fetch to see what is there.", scene.Form.Body.Text);
        Assert.Empty(scene.Hub.Sent);
    }

    [AvaloniaFact]
    public async Task NothingIsSentWhenTheBranchMovedOnEitherSide()
    {
        using var scene = await new Scene().OpenAsync();
        await scene.WriteAsync();
        scene.Form.DescriptionBox.Text = "Kept";
        scene.Remote.Tip = Tip;
        Press(scene.Form.Create);
        await Until(() => scene.Form.Act.IsEffectivelyVisible);
        Assert.Contains("has moved", scene.Form.Problem.Text);
        Assert.False(scene.Form.Create.IsVisible);
        scene.Remote.Tip = Head;
        Press(scene.Form.Act);
        await Until(() => scene.Form.Create.IsEffectivelyVisible && scene.Form.Create.IsEnabled);
        Assert.Equal("Kept", scene.Form.DescriptionBox.Text);
        // A commit in another program, that this window has not seen yet.
        scene.Reader.Branch = new("feature/login", "origin/feature/login", [], Tip) { Upstream = "origin/feature/login" };
        Press(scene.Form.Create);
        await Until(() => scene.Form.Act.IsEffectivelyVisible);
        Assert.StartsWith("The branch has other commits", scene.Form.Problem.Text);
        Assert.Empty(scene.Hub.Sent);
    }

    [AvaloniaFact]
    public async Task AnExistingOneIsShownInstead()
    {
        using var scene = await new Scene().OpenAsync();
        scene.Hub.Open.Add(FakeGitHub.Pull(5, "Same branches"));
        await scene.WriteAsync();
        Press(scene.Form.Create);
        await Until(() => scene.Form.Act.IsEffectivelyVisible);
        Assert.StartsWith("There is already a pull request for these two branches: #5 Same branches.", scene.Form.Problem.Text);
        Assert.Empty(scene.Hub.Sent);
        Press(scene.Form.Act);
        await Until(() => scene.Opened.Count == 1);
        Assert.Equal("https://github.com/acme/orchard/pull/5", scene.Opened[0].AbsoluteUri);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ALostAnswerIsCheckedBeforeAnythingIsSentAgain(ThemePreference theme)
    {
        using var scene = await new Scene(theme: theme).OpenAsync();
        await scene.WriteAsync();
        var offline = false;
        scene.Hub.Answer = (asked, _) =>
        {
            if (asked.Method == "POST") offline = true;
            if (offline) throw new HttpRequestException(HttpRequestError.ResponseEnded);
            return Task.FromResult(scene.Hub.Usual(asked));
        };
        scene.Form.DescriptionBox.Text = "Kept";
        Press(scene.Form.Create);
        await Until(() => scene.Form.Check.IsEffectivelyVisible);
        Assert.StartsWith("The answer of GitHub was lost, so the pull request may be there.", scene.Form.Problem.Text);
        Assert.False(scene.Form.Create.IsVisible);
        scene.Window.UpdateLayout();
        scene.Capture("pull-request-lost");
        Assert.Single(scene.Hub.Sent);
        Assert.Contains(((ActivityViewModel)scene.Window.StatusBar.Activity.DataContext!).Finished, run => run is { Title: "Create pull request", IsUncertain: true });

        // It is remembered when the form is closed.
        Press(scene.Form.Cancel);
        offline = false;
        await scene.WriteAsync();
        Assert.True(scene.Form.Check.IsEffectivelyVisible);

        // It did not arrive.
        Press(scene.Form.Check);
        await Until(() => scene.Form.Create.IsEffectivelyVisible);
        Assert.Contains("it lists no such pull request", scene.Form.Problem.Text);
        Assert.Equal("Kept", scene.Form.DescriptionBox.Text);
        Assert.Single(scene.Hub.Sent);
        scene.Hub.Answer = (asked, _) => Task.FromResult(scene.Hub.Usual(asked));
        Press(scene.Form.Create);
        await Until(() => !scene.Form.IsVisible);
        Assert.Equal(2, scene.Hub.Sent.Count());
    }

    [AvaloniaFact]
    public async Task CancelAfterItWasSentLooksWhetherItArrived()
    {
        using var scene = await new Scene().OpenAsync();
        await scene.WriteAsync();
        scene.Hub.Answer = async (asked, token) =>
        {
            var answer = scene.Hub.Usual(asked);
            if (asked.Method == "POST") await Task.Delay(Timeout.Infinite, token);
            return answer;
        };
        Press(scene.Form.Create);
        await Until(() => scene.Hub.Sent.Any());
        Assert.True(scene.Form.Sending);
        // The rest of the window goes on meanwhile.
        scene.Workspace.Reload();
        await Until(() => !scene.Workspace.IsBusy);
        scene.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await Until(() => !scene.Form.IsVisible);
        Assert.StartsWith("Created pull request #77", scene.Workspace.BarText.Text);
        Assert.Single(scene.Hub.Sent);
    }

    [AvaloniaFact]
    public async Task ARefusalKeepsWhatWasWritten()
    {
        using var scene = await new Scene().OpenAsync();
        await scene.WriteAsync();
        scene.Hub.Answer = (asked, _) => Task.FromResult(asked.Method == "GET" ? scene.Hub.Usual(asked)
            : FakeGitHub.Json("""{"message":"Validation Failed","errors":[{"message":"No commits between main and feature/login"}]}""", HttpStatusCode.UnprocessableEntity));
        scene.Form.TitleBox.Text = "Mine";
        Press(scene.Form.Create);
        await Until(() => scene.Form.Problem.IsVisible);
        Assert.Contains("No commits between main and feature/login", scene.Form.Problem.Text);
        Assert.Equal(("Mine", true), (scene.Form.TitleBox.Text, scene.Form.Create.IsEnabled));
    }

    [AvaloniaFact]
    public async Task AskingAgainBeforeTheComparisonIsDoneStillSuggestsATitle()
    {
        using var scene = new Scene();
        scene.Reader.RefCommits = new() { ["refs/remotes/origin/main"] = Tip };
        var compared = new List<TaskCompletionSource<BranchComparison>>();
        scene.Reader.Compare = (_, _, _) =>
        {
            compared.Add(new());
            return compared[^1].Task;
        };
        await scene.OpenAsync();
        await scene.ListAsync();
        Press(scene.Workspace.PullRequests.Create);
        await Until(() => compared.Count == 1);
        Press(scene.Workspace.PullRequests.Create);
        compared[0].SetResult(new(Tip, Head) { Behind = 2 });
        await Until(() => compared.Count == 2);
        compared[1].SetResult(new(Tip, Head) { Behind = 2 });
        await Until(() => scene.Form.Compare.IsVisible);
        Assert.Equal(("Login", true), (scene.Form.TitleBox.Text, scene.Form.Create.IsEnabled));
    }

    // Everything a whole session writes, looked through for the token and for what was typed.
    [AvaloniaFact]
    public async Task NoSecretIsWrittenAnywhere()
    {
        var folder = Directory.CreateTempSubdirectory("repolark-secrets-");
        try
        {
            var path = Path.Combine(folder.FullName, "workspace.db");
            var logs = new List<OperationEvent>();
            var store = await SqliteWorkspaceStore.OpenAsync(path, TestContext.Current.CancellationToken);
            using (var scene = new Scene(account: false, store: store))
            {
                scene.Window.Shell.State.Activity.Changed += logs.Add;
                await scene.OpenAsync();
                var row = Row(scene.Window);
                row.OpenCommand.Execute(null);
                row.Token = Secret;
                await row.ConnectCommand.ExecuteAsync(null);
                await scene.Window.OpenAsync(new("Projects/Orchard"));
                await scene.WriteAsync();
                scene.Form.TitleBox.Text = "hidden-title";
                scene.Hub.Answer = (asked, _) => Task.FromResult(asked.Method == "GET" ? scene.Hub.Usual(asked)
                    : FakeGitHub.Json($$"""{"message":"Bad {{Secret}}"}""", HttpStatusCode.UnprocessableEntity));
                Press(scene.Form.Create);
                await Until(() => scene.Form.Problem.IsVisible);
                Assert.DoesNotContain(Secret, scene.Form.Problem.Text);
                await store.FlushAsync();
            }
            Assert.Equal([Octocat], ((ISettingsStore)store).Load().Accounts);
            SqliteConnection.ClearAllPools();
            var files = folder.GetFiles("*", SearchOption.AllDirectories);
            Assert.NotEmpty(files);
            var written = string.Concat(files.Select(file => System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file.FullName))));
            Assert.Contains("octocat", written);
            Assert.DoesNotContain(Secret, written);
            Assert.DoesNotContain("hidden-title", written);
            Assert.Contains(logs, log => log is { Kind: OperationKind.CreatePullRequest, State: OperationState.Failed, Cause: OperationCause.Refused });
            Assert.DoesNotContain(Secret, string.Concat(logs));
            Assert.DoesNotContain("hidden-title", string.Concat(logs));
        }
        finally { folder.Delete(recursive: true); }
    }
}
