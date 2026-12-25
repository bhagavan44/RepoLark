using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop;

// Who is signed in to which host, and the tokens in use. Makes no request and opens no vault by itself: each call
// follows something the user did.
internal sealed class HostAccounts
{
    private readonly AppState _state;
    // Read from the vault once, and never written anywhere.
    private readonly Dictionary<string, HostToken> _tokens = new(StringComparer.Ordinal);
    // Those the user keeps only until the app closes.
    private readonly Dictionary<string, HostAccount> _untilClosed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);
    // Organizations the user named or opened a repository of, until the app closes.
    private readonly HashSet<string> _organizations = new(StringComparer.Ordinal);

    public HostAccounts(AppState state)
    {
        _state = state;
        var (accounts, hosts) = (state.Settings.Accounts, state.Settings.Hosts);
        state.SettingsChanged += () =>
        {
            if (accounts.Equals(state.Settings.Accounts) && hosts.Equals(state.Settings.Hosts)) return;
            (accounts, hosts) = (state.Settings.Accounts, state.Settings.Hosts);
            Changed?.Invoke();
        };
    }

    // Tests put their own here.
    public ITokenVault Vault { get; set; } = TokenVault.System();
    public IReadOnlyList<IPullRequestHost> Hosts { get; set; } = [new GitHubPullRequests(), new AzurePullRequests()];

    public event Action? Changed;

    public HostAccount? For(string host) =>
        _untilClosed.GetValueOrDefault(host) ?? _state.Settings.Accounts.FirstOrDefault(account => account.Host == host);

    public bool IsUntilClosed(string host) => _untilClosed.ContainsKey(host);

    // The host did not accept the token, or it is gone from the vault.
    public bool NeedsSignIn(string host) => _refused.Contains(host);

    public IPullRequestHost? Adapter(HostType type) => Hosts.FirstOrDefault(host => host.Type == type);

    private static HostType TypeOf(string host) => HostedRepository.IsAzureAccount(host) ? HostType.AzureDevOps : HostType.GitHub;

    // The hosts to offer an account for: those that are known, those the user named, and any that has an account.
    // Of servers of one's own, RepoLark only knows those of GitHub.
    public IReadOnlyList<(string Host, HostType Type)> Offered =>
    [
        .. new[] { ("github.com", HostType.GitHub) }
            .Concat(_state.Settings.Hosts.Where(host => host is { Type: HostType.GitHub, Address: not "github.com" })
                .OrderBy(host => host.Address, StringComparer.Ordinal).Select(host => (host.Address, host.Type!.Value)))
            .Concat(_state.Settings.Accounts.Concat(_untilClosed.Values).Select(account => (account.Host, account.Type))
                .Concat(_organizations.Select(host => (host, HostType.AzureDevOps))).OrderBy(entry => entry.Item1, StringComparer.Ordinal))
            .DistinctBy(entry => entry.Item1)
    ];

    // Lists an organization to connect. Asks it nothing.
    public void Offer(string organization)
    {
        if (_organizations.Add(organization) && For(organization) == null) Changed?.Invoke();
    }

    public void OfferFrom(IEnumerable<RemoteAddress> addresses)
    {
        foreach (var address in addresses)
            if (HostedRepository.Match(address, _state.Settings.Hosts) is { Type: HostType.AzureDevOps } found) Offer(found.AccountHost);
    }

    // The repository an address leads to, when there is an account that can ask about it.
    public HostedRepository? Match(RemoteAddress address) =>
        HostedRepository.Match(address, _state.Settings.Hosts) is { } found && Adapter(found.Type) != null && For(found.AccountHost) != null ? found : null;

    // Throws VaultException when the vault cannot be read, and HostException when it has no token any more.
    public async Task<HostToken> TokenAsync(string host)
    {
        if (For(host) is not { } account) throw new HostException(TypeOf(host), HostProblem.SignIn);
        if (NeedsSignIn(host)) throw new HostException(account.Type, HostProblem.SignIn);
        if (_tokens.TryGetValue(host, out var known)) return known;
        var token = await Vault.ReadAsync(account);
        // The account can have been changed while the vault asked to be unlocked.
        if (!Equals(For(host), account)) throw new HostException(account.Type, HostProblem.SignIn);
        if (token == null)
        {
            Refuse(host);
            throw new HostException(account.Type, HostProblem.SignIn);
        }
        return _tokens[host] = token;
    }

    // What went wrong, with the words of the host and the time to come back when there are any.
    public static string Explain(HostException failure) => failure.Message
        + (failure.RetryAt is { } at ? $" It takes them again at {at.LocalDateTime.ToString(at.LocalDateTime.Date == DateTime.Today ? "t" : "g")}." : "")
        + (string.IsNullOrEmpty(failure.Said) ? "" : $" It said: “{failure.Said}”");

    // Called when the host turned the token down. It is not sent again.
    public void Refuse(string host)
    {
        _tokens.Remove(host);
        if (_refused.Add(host)) Changed?.Invoke();
    }

    // The vault first, so the settings never name an account whose token was not kept.
    public async Task KeepAsync(HostAccount account, HostToken token)
    {
        await Vault.SaveAsync(account, token);
        var before = _state.Settings.Accounts.FirstOrDefault(entry => entry.Host == account.Host);
        _untilClosed.Remove(account.Host);
        Take(account, token);
        _state.Settings = _state.Settings with
        {
            Accounts = new(_state.Settings.Accounts.Where(entry => entry.Host != account.Host).Append(account))
        };
        Changed?.Invoke();
        // Another person's token on this host is of no more use.
        if (before != null && before.Login != account.Login) await Vault.DeleteAsync(before);
    }

    public void KeepUntilClosed(HostAccount account, HostToken token)
    {
        _untilClosed[account.Host] = account;
        Take(account, token);
        Changed?.Invoke();
    }

    private void Take(HostAccount account, HostToken token)
    {
        _tokens[account.Host] = token;
        _refused.Remove(account.Host);
    }

    // The account stays listed when the vault does not let go of its token, so the user knows it is still there.
    public async Task DisconnectAsync(string host)
    {
        _tokens.Remove(host);
        var saved = _state.Settings.Accounts.FirstOrDefault(account => account.Host == host);
        if (saved != null) await Vault.DeleteAsync(saved);
        // Something can have asked for it while the vault was busy.
        _tokens.Remove(host);
        _untilClosed.Remove(host);
        _refused.Remove(host);
        if (saved != null) _state.Settings = _state.Settings with { Accounts = new(_state.Settings.Accounts.Where(account => account.Host != host)) };
        Changed?.Invoke();
    }
}
