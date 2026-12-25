using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Infrastructure;
using static RepoLark.Desktop.Tests.PullRequestTests;

namespace RepoLark.Desktop.Tests;

// The network is made up here, and so is the vault. Azure DevOps is never asked.
public class AzurePullRequestTests
{
    private const string Secret = "azure_pat_do_not_show_me";
    private const string Contoso = "dev.azure.com/contoso", Fabrikam = "dev.azure.com/fabrikam";
    private const string Login = "ana@contoso.example";
    private static readonly string Head = FakeAzure.Commit;

    private static HostAccount Account(string organization) => new(HostType.AzureDevOps, organization, Login);

    private static GitRemote Named(string name, bool chosen, params string[] addresses)
    {
        var all = addresses.Select(RemoteAddress.Parse).ToArray();
        return new(name, all[..1], all) { IsDefault = chosen };
    }

    private const string Orchard = "https://me:s3cret@dev.azure.com/contoso/Fruit%20Trees/_git/orchard";
    private const string Garden = "git@ssh.dev.azure.com:v3/fabrikam/Garden/tools";

    private sealed class Scene : IDisposable
    {
        public FakeAzure Hub { get; } = new();
        public Vault Vault { get; } = new();
        public SettingsStore Settings { get; }
        public MainWindow Window { get; }
        public WorkspaceView Workspace { get; private set; } = null!;
        public List<string> Opened { get; } = [];
        private readonly AzurePullRequests _adapter;

        public Scene(string[] accounts, ThemePreference theme = ThemePreference.Light, params GitRemote[] remotes)
        {
            if (remotes.Length == 0) remotes = [Named("origin", true, Orchard)];
            var reader = new WindowTests.Reader
            {
                Files = [], Remotes = remotes, Branch = new("feature/login", "origin/feature/login", [], Head) { Upstream = "origin/feature/login" },
                Plan = (_, _) => new("feature/login", Head, remotes, remotes[0], "feature/login", new(Head, Head))
                    { Known = Head, Tracking = "refs/remotes/origin/feature/login", Follows = true, FollowsTarget = true }
            };
            Settings = new() { State = new() { Theme = theme, Accounts = new(accounts.Select(Account)) } };
            foreach (var account in accounts) Vault.Kept[Account(account)] = HostToken.Parse($"{Secret}-{account[^3..]}")!;
            _adapter = new(Hub);
            Window = new(reader, new Store(), Settings) { RemoteSync = new RemoteWorkTests.Sync { Head = Head }, Height = 860 };
            (Window.Accounts.Vault, Window.Accounts.Hosts) = (Vault, [_adapter]);
            Window.Show();
        }

        public async Task<Scene> OpenAsync()
        {
            await Window.OpenAsync(new("Projects/Orchard"));
            Workspace = Window.ActiveView!.Workspace;
            Workspace.Published = new Remote();
            Workspace.OpenLink = Window.OpenLink = link =>
            {
                Opened.Add(link.AbsoluteUri);
                return Task.FromResult(true);
            };
            Window.UpdateLayout();
            return this;
        }

        public PullRequestsViewModel List => Workspace.PullRequests.Model;
        public PullRequestFormView Form => Workspace.PullRequestForm;

        public async Task ListAsync()
        {
            Workspace.Nav.SelectedIndex = 4;
            await Until(() => !List.IsReading);
            Window.UpdateLayout();
        }

        public async Task WriteAsync()
        {
            await ListAsync();
            Press(Workspace.PullRequests.Create);
            await Until(() => Form.Create.IsEffectivelyVisible || Form.Act.IsEffectivelyVisible);
            Window.UpdateLayout();
        }

        public SettingsViewModel Model => (SettingsViewModel)Window.Settings.DataContext!;
        public string[] Offered => Model.Groups.SelectMany(group => group.Rows).OfType<AccountRow>().Select(row => row.Label).ToArray();
        public void Capture(string name) => WindowTests.Capture(Window, $"{Window.ActualThemeVariant.Key}-azure-{name}");

        public void Dispose()
        {
            Window.Close();
            _adapter.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task EachOrganizationIsConnectedAndDisconnectedByItself(ThemePreference theme)
    {
        using var scene = await new Scene([], theme).OpenAsync();
        Assert.False(scene.Workspace.PullRequestsNav.IsVisible);
        // The organization of the open repository is offered, and others can be named.
        var contoso = Row(scene.Window, Contoso);
        Assert.Equal(["github.com", Contoso], scene.Offered);
        var add = scene.Model.Groups.SelectMany(group => group.Rows).OfType<AddOrganizationRow>().Single();
        add.Address = "evil.example/x";
        add.AddCommand.Execute(null);
        Assert.StartsWith("Enter the name of an organization", scene.Model.Message);
        add.Address = "https://Fabrikam.visualstudio.com/Garden";
        add.AddCommand.Execute(null);
        Assert.Equal(["github.com", Contoso, Fabrikam], scene.Offered);
        Assert.Equal("", add.Address);
        var fabrikam = Row(scene.Window, Fabrikam);
        Assert.True(fabrikam.IsOpen);
        Assert.Contains("Code: Read & write", fabrikam.Permissions);
        fabrikam.OpenTokensCommand.Execute(null);
        Assert.Equal(["https://dev.azure.com/fabrikam/_usersSettings/tokens"], scene.Opened);
        scene.Capture("account-form");
        Assert.Empty(scene.Hub.Requests);

        // A page to sign in on is an answer to no one.
        scene.Hub.Answer = (_, _) => Task.FromResult(FakeAzure.SignInPage());
        fabrikam.Token = "expired";
        await fabrikam.ConnectCommand.ExecuteAsync(null);
        Assert.StartsWith("Azure DevOps did not accept this token.", fabrikam.Problem);
        Assert.Empty(scene.Vault.Kept);

        scene.Hub.Answer = (asked, _) => Task.FromResult(scene.Hub.Usual(asked));
        foreach (var (row, token) in new[] { (fabrikam, "token-f"), (contoso, "token-c") })
        {
            row.OpenCommand.Execute(null);
            row.Token = token;
            await row.ConnectCommand.ExecuteAsync(null);
            Assert.Equal($"Connected as {Login}. The token is in the test vault.", row.State);
            Assert.Equal("The token reaches 2 repositories: Fruit Trees/orchard, Garden/tools.", row.Reach);
            Assert.Equal(token, scene.Hub.Requests[^1].Token);
        }
        Assert.Equal(2, scene.Settings.State.Accounts.Count);
        Assert.True(scene.Workspace.PullRequestsNav.IsVisible);
        scene.Window.UpdateLayout();
        scene.Capture("accounts");

        await contoso.DisconnectCommand.ExecuteAsync(null);
        Assert.Contains("Revoke it on Azure DevOps", scene.Model.Message);
        Assert.Equal([Account(Fabrikam)], scene.Vault.Kept.Keys);
        Assert.Equal([Account(Fabrikam)], scene.Settings.State.Accounts);
        Assert.Equal((false, null, ""), (contoso.IsConnected, contoso.Reach, contoso.Token));
        Assert.True(fabrikam.IsConnected);
    }

    [AvaloniaFact]
    public async Task AServerOfOnesOwnIsNotOffered()
    {
        using var scene = await new Scene([]).OpenAsync();
        Row(scene.Window, Contoso);
        scene.Window.Shell.State.Settings = scene.Window.Shell.State.Settings with { Hosts = new([new("tfs.example.com", HostType.AzureDevOps)]) };
        Assert.Equal(["github.com", Contoso], scene.Offered);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task TheListShowsReviewersPoliciesAndPipelines(ThemePreference theme)
    {
        using var scene = await new Scene([Contoso], theme).OpenAsync();
        scene.Hub.Open.AddRange([
            FakeAzure.Pull(12, "Keep the filter when switching views", string.Join(',', FakeAzure.Reviewer("Ana", 10, true),
                FakeAzure.Reviewer("Cleo", -5, id: FakeAzure.Team), FakeAzure.Reviewer("Fruit Team", 0, id: FakeAzure.Team))),
            FakeAzure.Pull(9, "Plant more trees")]);
        scene.Hub.Policies += "," + FakeAzure.Policy("Work item linking", "rejected", "40e92b44-2fe1-4dd6-b3d8-74a9c21d0c6e");
        await scene.ListAsync();
        Assert.Equal("contoso/Fruit Trees/orchard", scene.List.Chosen!.Path);
        var row = scene.List.Rows[0];
        Assert.Equal("Reviewers: Ana (required) approved, Cleo waits for the author, Fruit Team has not voted", row.Reviewers);
        Assert.Null(scene.List.Rows[1].Reviewers);
        Assert.Equal(("Changes requested", "Checks passed"), (row.Review, row.ChecksText));
        Assert.Equal(["Build validation: passed", "Minimum number of reviewers: waiting", "Work item linking: failed", "Nightly (optional): passed"],
            row.Policies.Select(policy => policy.Text));
        scene.Capture("pull-requests");
        // The answers name https://evil.example, which is not where a link leads.
        foreach (var link in scene.Workspace.PullRequests.List.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).Take(3)) Press(link);
        Assert.Equal(["https://dev.azure.com/contoso/Fruit%20Trees/_git/orchard/pullrequest/12", "https://dev.azure.com/contoso/Fruit%20Trees/_build/results?buildId=41",
            "https://dev.azure.com/contoso/Fruit%20Trees/_build/results?buildId=42"], scene.Opened);

        // Without leave to read pipelines and policies.
        scene.Hub.Answer = (asked, _) => Task.FromResult(asked.Path.Contains("/_apis/git/") ? scene.Hub.Usual(asked) : FakeAzure.Json("", HttpStatusCode.Unauthorized));
        Press(scene.Workspace.PullRequests.Read);
        await Until(() => scene.List.IsRead && !scene.List.IsReading);
        Assert.Equal((2, "Checks not known", null), (scene.List.Rows.Count, scene.List.Rows[0].ChecksText, scene.List.Problem));
        Assert.Empty(scene.List.Rows[0].Policies);
    }

    [AvaloniaTheory]
    [InlineData(HttpStatusCode.NonAuthoritativeInformation, null)]
    [InlineData(HttpStatusCode.Found, "https://spsprodcus1.vssps.visualstudio.com/_signin")]
    public async Task AnExpiredTokenAsksToSignInAgainAndIsNotSentTwice(HttpStatusCode status, string? to)
    {
        using var scene = await new Scene([Contoso]).OpenAsync();
        scene.Hub.Answer = (_, _) => Task.FromResult(FakeAzure.SignInPage(status, to));
        await scene.ListAsync();
        Assert.StartsWith("Azure DevOps did not accept the token.", scene.List.Problem);
        Assert.True(scene.List.NeedsSettings);
        Press(scene.Workspace.PullRequests.Again);
        await Until(() => !scene.List.IsReading);
        Assert.Single(scene.Hub.Requests);
        // The rest goes on.
        scene.Workspace.Reload();
        await Until(() => !scene.Workspace.IsBusy);
        Assert.Null(scene.Workspace.Problem.Text);
        Assert.True(Row(scene.Window, Contoso).NeedsSignIn);
    }

    [AvaloniaFact]
    public async Task ARemoteWithSeveralRepositoriesLeavesTheChoiceToTheUser()
    {
        using var scene = await new Scene([Contoso, Fabrikam], remotes: Named("origin", true, Orchard, Garden)).OpenAsync();
        await scene.ListAsync();
        Assert.Null(scene.List.Chosen);
        Assert.StartsWith("The remotes lead to several repositories.", scene.List.Hint);
        Press(scene.Workspace.PullRequests.Create);
        await Until(() => scene.Form.Body.Text?.Contains("origin pushes to contoso/Fruit Trees/orchard and fabrikam/Garden/tools.") == true);
        Assert.Empty(scene.Hub.Requests);
        Press(scene.Form.Cancel);
        scene.Workspace.PullRequests.RepositoryBox.SelectedIndex = 1;
        await Until(() => scene.List.IsRead && !scene.List.IsReading);
        // Only that organization was asked, with its own token.
        Assert.All(scene.Hub.Requests, asked => Assert.Equal(("/fabrikam/", $"{Secret}-kam"), ("/" + asked.Address.Segments[1], asked.Token)));
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ReviewersAreChosenAndItIsSentOnce(ThemePreference theme)
    {
        using var scene = await new Scene([Contoso], theme).OpenAsync();
        scene.Hub.Open.Add(FakeAzure.Pull(3, "Old", string.Join(',', FakeAzure.Reviewer("Ana", 10),
            FakeAzure.Reviewer("Sam", 10, id: FakeAzure.Team, account: "sam@contoso.example"),
            FakeAzure.Reviewer("Sam", 0, id: FakeAzure.ProjectId, account: "sam@other.example")), branch: "old"));
        await scene.WriteAsync();
        var form = scene.Form;
        var boxes = form.ReviewerList.GetVisualDescendants().OfType<CheckBox>().ToArray();
        // Not oneself, and two of one name are told apart.
        Assert.Equal(["Bo", "Sam (sam@contoso.example)", "Sam (sam@other.example)"], boxes.Select(box => ((ReviewerChoice)box.DataContext!).Name).Order(StringComparer.Ordinal));
        boxes.Single(box => ((ReviewerChoice)box.DataContext!).Person.Id == FakeAzure.Team).IsChecked = true;
        form.TitleBox.Text = "Add the login";
        form.DescriptionBox.Text = new string('x', 4001);
        Assert.False(form.Create.IsEnabled);
        Assert.Contains("of up to", form.DescriptionProblem.Text);
        form.DescriptionBox.Text = "Kept";
        scene.Window.UpdateLayout();
        scene.Capture("pull-request-form");
        Assert.Empty(scene.Hub.Sent);

        // Who was chosen is still chosen when the form opens again.
        Press(form.Cancel);
        await scene.WriteAsync();
        Assert.Equal(("Kept", FakeAzure.Team), (form.DescriptionBox.Text, Assert.Single(form.Typed.Reviewers).Id));
        Press(form.Create);
        await Until(() => !form.IsVisible);
        var sent = Assert.Single(scene.Hub.Sent);
        Assert.Contains($"\"reviewers\":[{{\"id\":\"{FakeAzure.Team}\"}}]", sent.Body);
        Assert.Equal("Created pull request #77 in contoso/Fruit Trees/orchard.", scene.Workspace.BarText.Text);
    }

    [AvaloniaFact]
    public async Task WithoutReviewersToOfferItCanBeSentAllTheSame()
    {
        using var scene = await new Scene([Contoso]).OpenAsync();
        scene.Hub.Answer = (asked, _) => Task.FromResult(asked.Address.Query.Contains("status=all") ? FakeAzure.Json("{}", HttpStatusCode.BadGateway) : scene.Hub.Usual(asked));
        await scene.WriteAsync();
        Assert.StartsWith("RepoLark found nobody", scene.Form.ReviewerNote.Text);
        Press(scene.Form.Create);
        await Until(() => !scene.Form.IsVisible);
        Assert.Single(scene.Hub.Sent);
    }

    [AvaloniaFact]
    public async Task DisconnectingForgetsEverythingOfTheAccount()
    {
        // The other organization stays, so the view does too.
        using var scene = await new Scene([Contoso, Fabrikam], remotes: [Named("origin", true, Orchard), Named("garden", false, Garden)]).OpenAsync();
        scene.Hub.Open.Add(FakeAzure.Pull(3, "Old", FakeAzure.Reviewer("Sam", 10, id: FakeAzure.Team, account: "sam@contoso.example"), branch: "old"));
        await scene.WriteAsync();
        scene.Form.DescriptionBox.Text = "Kept";
        foreach (var box in scene.Form.ReviewerList.GetVisualDescendants().OfType<CheckBox>()) box.IsChecked = true;
        // One of which nobody knows whether it is there.
        var lost = false;
        scene.Hub.Answer = (asked, _) =>
        {
            if (asked.Method == "POST") lost = true;
            return lost ? throw new HttpRequestException(HttpRequestError.ResponseEnded) : Task.FromResult(scene.Hub.Usual(asked));
        };
        Press(scene.Form.Create);
        await Until(() => scene.Form.Check.IsEffectivelyVisible);
        scene.Hub.Answer = (asked, _) => Task.FromResult(scene.Hub.Usual(asked));

        var row = Row(scene.Window, Contoso);
        await row.DisconnectCommand.ExecuteAsync(null);
        Assert.Equal([Account(Fabrikam)], scene.Vault.Kept.Keys);
        Assert.Equal([Account(Fabrikam)], scene.Settings.State.Accounts);
        Assert.Equal((false, null), (row.IsConnected, row.Reach));
        Assert.False(scene.Form.IsVisible);
        Assert.Empty(scene.List.Rows);
        Assert.Equal((false, null), (scene.List.IsRead, scene.List.Next));
        Assert.Equal(["fabrikam/Garden/tools"], scene.List.Repositories.Select(repository => repository.Path));
        var asked = scene.Hub.Requests.Count;
        Assert.Equal(HostProblem.SignIn, (await Assert.ThrowsAsync<HostException>(() => scene.Window.Accounts.TokenAsync(Contoso))).Problem);
        Assert.Equal(asked, scene.Hub.Requests.Count);

        // Connected again, there is only what the user wrote.
        row = Row(scene.Window, Contoso);
        row.OpenCommand.Execute(null);
        row.Token = "new";
        await row.ConnectCommand.ExecuteAsync(null);
        await scene.Window.OpenAsync(new("Projects/Orchard"));
        await scene.ListAsync();
        await scene.WriteAsync();
        Assert.Equal(("Kept", false), (scene.Form.DescriptionBox.Text, scene.Form.Check.IsVisible));
        Assert.Empty(scene.Form.Typed.Reviewers);
        Assert.Equal("new", scene.Hub.Requests[^1].Token);
    }
}
