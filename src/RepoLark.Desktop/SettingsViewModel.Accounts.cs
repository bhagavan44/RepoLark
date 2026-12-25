using RepoLark.Core;

namespace RepoLark.Desktop;

// Accounts for pull requests, in the Hosts section.
internal sealed partial class SettingsViewModel
{
    public Func<Uri, Task<bool>> OpenLink { get; set; } = _ => Task.FromResult(false);

    private SettingGroup AccountGroup() => new("Accounts for pull requests",
        [.. _accounts.Offered.Select(entry => AccountFor(entry.Host, entry.Type)), _addOrganization ??= new(AddOrganization)],
        "Optional. Without one, RepoLark never contacts these hosts except through Git, and everything else works the same.");

    private AddOrganizationRow? _addOrganization;

    // Shows the form for its token. Nothing is asked of the host before there is one.
    private bool AddOrganization(string typed)
    {
        if (HostedRepository.AzureAccount(typed) is not { } organization)
        {
            Say("Enter the name of an organization, or its address, such as dev.azure.com/contoso.");
            return false;
        }
        _accounts.Offer(organization);
        var row = AccountFor(organization, HostType.AzureDevOps);
        if (row.IsConnected) Say($"{organization} is connected already.");
        else
        {
            row.OpenCommand.Execute(null);
            Say($"Paste a token to connect {organization}.");
        }
        return true;
    }

    private AccountRow AccountFor(string host, HostType type)
    {
        if (!_accountRows.TryGetValue(host, out var row))
            _accountRows[host] = row = new(_accounts, host, type, Say, async link =>
            {
                if (!await OpenLink(link)) Say("Cannot open the browser.");
            });
        row.Refresh();
        return row;
    }

    private void ShowAccounts()
    {
        // The rows say the rest themselves, and drawing the list again would take the focus.
        var shown = Groups.SelectMany(group => group.Rows).OfType<AccountRow>().Select(row => row.Label).ToArray();
        foreach (var row in _accountRows.Values) row.Refresh();
        if (shown.Length > 0 && !shown.SequenceEqual(_accounts.Offered.Select(entry => entry.Host)) && string.IsNullOrWhiteSpace(Query)) ShowGroups();
    }
}
