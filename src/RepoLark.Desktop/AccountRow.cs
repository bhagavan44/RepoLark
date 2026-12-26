using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// An account on a host, or the form to connect one. It lives as long as the settings screen, so a list that is drawn
// again does not drop what was typed.
internal sealed partial class AccountRow : SettingRow
{
    private readonly HostAccounts _accounts;
    private readonly HostType _type;
    private readonly Action<string> _say;
    private readonly Func<Uri, Task> _open;
    // Accepted by the host, but the vault did not take it.
    private (HostAccess Access, HostToken Token)? _unsaved;
    private HostAccess? _access;
    private CancellationTokenSource? _asking;

    public AccountRow(HostAccounts accounts, string host, HostType type, Action<string> say, Func<Uri, Task> open) : base(host)
    {
        (_accounts, _type, _say, _open) = (accounts, type, say, open);
    }

    private HostAccount? Account => _accounts.For(Label);
    private string Name => RemoteHost.Name(_type);

    public bool IsConnected => Account != null;
    public bool NeedsSignIn => IsConnected && _accounts.NeedsSignIn(Label);
    public string State => Account is not { } account ? "Not connected"
        : NeedsSignIn ? $"{Name} no longer accepts the token of {account.Login}. Replace it to go on."
        : $"Connected as {account.Login}" + (_accounts.IsUntilClosed(Label) ? ", until RepoLark closes" : $". The token is in {_accounts.Vault.Name}.");
    // What the last check found. It is not asked for again by itself.
    public string? Reach => _access is not { } access ? null
        : (access.Repositories switch
        {
            null => $"{Name} did not say which repositories the token reaches.",
            [] => "The token reaches no repository.",
            var names => $"The token reaches {(access.More ? "more than " : "")}{(names.Count == 1 ? "1 repository" : $"{names.Count:N0} repositories")}: "
                + string.Join(", ", names.Take(3)) + (names.Count > 3 || access.More ? " and others." : ".")
        }) + (access.Expires is { } end ? $" It expires on {end.LocalDateTime.ToString("d", CultureInfo.CurrentCulture)}." : "");
    public string OpenText => IsConnected ? "Replace token…" : "Connect…";
    public string OpenName => IsConnected ? $"Replace the token for {Label}" : $"Connect {Label}";
    public string DisconnectName => $"Disconnect {Label}";
    public string TokenName => $"Access token for {Label}";
    public string Permissions => _type == HostType.AzureDevOps
        ? "Paste a personal access token for this organization. Under Custom defined it needs Code: Read & write. With Build: Read, "
            + "RepoLark also shows pipelines. A token for all of your organizations can be pasted for each of them."
        : "Paste a fine-grained personal access token for the repositories you want to see here. It needs Pull requests: "
            + "Read and write, and Metadata: Read. With Checks and Commit statuses: Read, RepoLark also shows whether checks passed.";
    public string Kept => $"RepoLark keeps it in {_accounts.Vault.Name} and nowhere else.";
    public string KeepText => "Keep until RepoLark closes";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClosed))]
    public partial bool IsOpen { get; private set; }

    public bool IsClosed => !IsOpen;

    [ObservableProperty]
    public partial string Token { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    public partial bool IsAsking { get; private set; }

    public bool IsReady => !IsAsking;

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    [ObservableProperty]
    public partial bool CanKeep { get; private set; }

    public override bool Matches(string query) => base.Matches(query) || Contains("account token pull request " + Name, query);

    public override void Refresh() => OnPropertyChanged("");

    // Another token is another question.
    partial void OnTokenChanged(string value) => (_unsaved, CanKeep) = (null, false);

    [RelayCommand]
    private void Open()
    {
        Problem = null;
        IsOpen = true;
    }

    [RelayCommand]
    private void Cancel()
    {
        _asking?.Cancel();
        Close();
    }

    private void Close()
    {
        // The box holds a secret, so it is emptied however this ends.
        Token = "";
        Problem = null;
        IsOpen = false;
    }

    [RelayCommand]
    private Task OpenTokens() => _open(new($"https://{Label}/{(_type == HostType.AzureDevOps ? "_usersSettings/tokens" : "settings/personal-access-tokens/new")}"));

    [RelayCommand]
    private async Task Connect()
    {
        if (IsAsking || _accounts.Adapter(_type) is not { } host) return;
        Problem = null;
        if (HostToken.Parse(Token) is not { } token)
        {
            Problem = "That is not a token. Copy it from the page where it was made.";
            return;
        }
        using var asking = _asking = new();
        IsAsking = true;
        try
        {
            var access = await host.SignInAsync(Label, token, asking.Token);
            asking.Token.ThrowIfCancellationRequested();
            try
            {
                await _accounts.KeepAsync(access.Account, token);
            }
            catch (VaultException ex)
            {
                if (_accounts.For(Label) != access.Account)
                {
                    (_unsaved, CanKeep) = ((access, token), true);
                    Problem = $"{Name} accepted the token of {access.Account.Login}, but it was not saved. {ex.Message}";
                    return;
                }
                _say(ex.Message); // It is connected, and only the token before is left over.
            }
            _access = access;
            Close();
        }
        catch (OperationCanceledException)
        {
        }
        catch (HostException ex)
        {
            Problem = ex.Problem == HostProblem.SignIn ? $"{Name} did not accept this token. Check that it is complete and has not expired." : HostAccounts.Explain(ex);
        }
        finally
        {
            _asking = null;
            IsAsking = false;
            Refresh();
        }
    }

    [RelayCommand]
    private void KeepUntilClosed()
    {
        if (_unsaved is not { } unsaved) return;
        _accounts.KeepUntilClosed(unsaved.Access.Account, unsaved.Token);
        _access = unsaved.Access;
        Close();
        Refresh();
    }

    [RelayCommand]
    private async Task Disconnect()
    {
        if (Account is not { } account) return;
        try
        {
            await _accounts.DisconnectAsync(Label);
        }
        catch (VaultException ex)
        {
            Problem = $"The token is still in {_accounts.Vault.Name}, so {account.Login} stays connected. {ex.Message}";
            return;
        }
        _access = null;
        Close();
        Refresh();
        _say($"Disconnected {account.Login}. The token was removed from this computer and still works elsewhere. Revoke it on {Name} to end it.");
    }
}

// Each organization on Azure DevOps has an account of its own, so it is named before it can be connected.
internal sealed partial class AddOrganizationRow(Func<string, bool> add) : SettingRow("Azure DevOps organization")
{
    [ObservableProperty]
    public partial string Address { get; set; } = "";

    [RelayCommand]
    private void Add()
    {
        if (add(Address)) Address = "";
    }

    public override bool Matches(string query) => base.Matches(query) || Contains("account token pull request", query);
}
