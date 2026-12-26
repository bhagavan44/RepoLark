using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Pull requests on the host of a remote. Everything here follows something the user did, and nothing else in the
// workspace waits for it.
public partial class WorkspaceView
{
    // One after the other would take long, and all at once is unkind to the host.
    private const int StatesAtOnce = 4;

    private HostAccounts? _accounts;
    private CancellationTokenSource? _listing;
    // Whose pull requests the list can show. Another account is another list.
    private string _hosted = "";
    // Whether the host was asked where the first repository was forked from.
    private bool _knowsParent;

    internal HostAccounts? Accounts
    {
        get => _accounts;
        set
        {
            if (_accounts != null) _accounts.Changed -= OfferPullRequests;
            _accounts = value;
            if (_accounts != null) _accounts.Changed += OfferPullRequests;
        }
    }

    // Opens the settings where accounts are.
    internal Action? HostsRequested { get; set; }

    private void WirePullRequests()
    {
        PullRequests.ReadRequested += async () => await ReadPullRequestsAsync();
        PullRequests.RepositoryPicked += async () =>
        {
            _knowsParent = true; // The user knows better.
            await ReadPullRequestsAsync();
        };
        PullRequests.MoreRequested += async () => await ReadPullRequestsAsync(more: true);
        PullRequests.StopRequested += () => _listing?.Cancel();
        PullRequests.SettingsRequested += () => HostsRequested?.Invoke();
        PullRequests.CreateRequested += async () => await ReviewPullRequestAsync();
        PullRequests.LinkRequested += async link => await OpenPageAsync(link);
        WirePullRequestForm();
    }

    // The repositories the remotes lead to, that of the default remote first.
    private HostedRepository[] HostedRemotes() =>
        HostedBy(_remotes.OrderByDescending(remote => remote.IsDefault).SelectMany(remote => remote.FetchUrls.Concat(remote.PushUrls)));

    private HostedRepository[] HostedBy(IEnumerable<RemoteAddress> addresses)
    {
        if (_accounts is not { } accounts) return [];
        var found = new List<HostedRepository>();
        foreach (var address in addresses)
            if (accounts.Match(address) is { } repository && !found.Any(repository.IsSame)) found.Add(repository);
        return found.ToArray();
    }

    // Shows the view once there is an account for one of the remotes. Asks the host nothing.
    private void OfferPullRequests()
    {
        if (Repository != null) _accounts?.OfferFrom(_remotes.SelectMany(remote => remote.FetchUrls.Concat(remote.PushUrls)));
        var hosted = Repository == null ? [] : HostedRemotes();
        var key = string.Join('\n', hosted.Select(repository => $"{_accounts!.For(repository.AccountHost)!.Login}@{repository.Host}/{repository.Path}"));
        var model = PullRequests.Model;
        if (key != _hosted)
        {
            _hosted = key;
            _knowsParent = false;
            _listing?.Cancel();
            model.Clear();
            PullRequests.Filling = true;
            model.Repositories.Clear();
            foreach (var repository in hosted) model.Repositories.Add(repository);
            // The default remote says which one, unless it leads to several or to none of them.
            var first = _remotes.FirstOrDefault(remote => remote.IsDefault) is { } usual ? HostedBy(usual.FetchUrls.Concat(usual.PushUrls)) : [];
            model.Chosen = hosted.Length == 1 ? hosted[0] : first is [var only] ? only : null;
            PullRequests.Filling = false;
        }
        // The account was connected again since.
        else if (model.NeedsSettings && model.Chosen is { } chosen && _accounts?.NeedsSignIn(chosen.AccountHost) == false) model.Clear();
        PullRequestsNav.IsVisible = hosted.Length > 0;
        if (hosted.Length == 0 && PullRequests.IsVisible) Show(View.Changes);
        if (!PullRequestForm.Sending && (hosted.Length == 0 || _pulling is { } open && _accounts!.For(open.Source.AccountHost) == null)) ClosePullRequestForm();
        ForgetDisconnected();
    }

    // What the user wrote stays. What came from an account that is gone does not.
    private void ForgetDisconnected()
    {
        bool IsGone(HostedRepository? repository) => repository != null && _accounts?.For(repository.AccountHost) == null;
        foreach (var (branch, draft) in _uncertain.ToArray())
            if (IsGone(draft.Target)) _uncertain.Remove(branch);
        foreach (var (branch, text) in _written.ToArray())
            if (IsGone(text.Target)) _written[branch] = text with { Target = null, Reviewers = [] };
    }

    // Another repository was opened.
    private void ForgetPullRequests()
    {
        _hosted = "";
        PullRequests.Model.Clear();
        ClosePullRequestForm();
        _written.Clear();
        _uncertain.Clear();
    }

    private Task OpenPullRequestsAsync() =>
        PullRequests.Model is { IsRead: false, IsReading: false, HasProblem: false } ? ReadPullRequestsAsync() : Task.CompletedTask;

    private async Task ReadPullRequestsAsync(bool more = false)
    {
        var model = PullRequests.Model;
        if (_accounts is not { } accounts || model.Chosen is not { } repository || more && (model.IsReading || model.Next == null)) return;
        _listing?.Cancel();
        using var listing = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _listing = listing;
        if (more) (model.Problem, model.Note) = (null, null);
        else model.Clear();
        model.IsReading = true;
        try
        {
            if (accounts.Adapter(repository.Type) is not { } host) return;
            var token = await accounts.TokenAsync(repository.AccountHost);
            listing.Token.ThrowIfCancellationRequested();
            if (!_knowsParent)
            {
                var project = await host.ProjectAsync(repository, token, listing.Token);
                listing.Token.ThrowIfCancellationRequested();
                _knowsParent = true;
                // The pull requests of a fork are where it came from.
                if (project.Parent is { } parent)
                {
                    PullRequests.Filling = true;
                    var known = model.Repositories.FirstOrDefault(parent.IsSame);
                    if (known == null) model.Repositories.Add(known = parent);
                    model.Chosen = repository = known;
                    PullRequests.Filling = false;
                }
            }
            var page = await host.OpenAsync(repository, more ? model.Next : null, token, listing.Token);
            listing.Token.ThrowIfCancellationRequested();
            var before = model.Rows.Count;
            model.Add(page.Items);
            model.Next = page.Next;
            model.IsRead = true;
            await ReadStatesAsync(host, model.Rows.Skip(before).ToArray(), token, listing);
        }
        catch (OperationCanceledException)
        {
        }
        catch (HostException ex)
        {
            if (_listing != listing) return;
            if (ex.Problem == HostProblem.SignIn) accounts.Refuse(repository.AccountHost);
            // What was read already stays under it.
            model.Problem = HostAccounts.Explain(ex);
            model.NeedsSettings = ex.Problem is HostProblem.SignIn or HostProblem.Forbidden or HostProblem.SingleSignOn;
        }
        catch (VaultException ex)
        {
            if (_listing == listing) (model.Problem, model.NeedsSettings) = (ex.Message, true);
        }
        finally
        {
            if (_listing == listing)
            {
                _listing = null;
                model.IsReading = false;
            }
        }
    }

    // Reviews and checks of the rows. What cannot be read is said once, and the list stays as it is.
    private async Task ReadStatesAsync(IPullRequestHost host, PullRequestRow[] rows, HostToken token, CancellationTokenSource listing)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(listing.Token);
        using var turns = new SemaphoreSlim(StatesAtOnce);
        HostException? failure = null;

        async Task ReadAsync(PullRequestRow row)
        {
            await turns.WaitAsync(stop.Token);
            try
            {
                var state = await host.StateAsync(row.Request, token, stop.Token);
                if (!stop.IsCancellationRequested) row.State = state;
            }
            catch (HostException ex)
            {
                // The next would only fail the same way.
                failure ??= ex;
                stop.Cancel();
            }
            finally
            {
                turns.Release();
            }
        }

        try
        {
            await Task.WhenAll(rows.Select(ReadAsync));
        }
        catch (OperationCanceledException) when (failure != null)
        {
        }
        if (failure == null || listing.IsCancellationRequested) return;
        if (failure.Problem == HostProblem.SignIn) throw failure;
        PullRequests.Model.Note = $"Not every review and check was read. {HostAccounts.Explain(failure)}";
    }
}
