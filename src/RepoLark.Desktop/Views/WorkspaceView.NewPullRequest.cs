using Avalonia.Controls;
using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Writing a pull request for the current branch, sending it once, and finding out about one whose answer was lost.
public partial class WorkspaceView
{
    // What was reviewed. A pull request is for this commit and nothing newer.
    private sealed record PullRequestReview(Repository Repository, PushPlan Plan, RemoteAddress Address, HostedRepository Source);

    private PullRequestReview? _pulling;
    private Control? _pullOpener;
    // Only the latest question counts.
    private int _pullAsked;
    private int _compareAsked;
    private CancellationTokenSource? _preparing;
    // The request that is on its way. Closing the tab does not stop it halfway.
    private CancellationTokenSource? _creating;
    // By branch, until its pull request is there.
    private readonly Dictionary<string, PullRequestText> _written = new(StringComparer.Ordinal);
    // Those that may be there already, until the host was asked.
    private readonly Dictionary<string, PullRequestDraft> _uncertain = new(StringComparer.Ordinal);

    // Null takes what fetches and pushes, and the reader, when they are Git's.
    internal IPublishedBranchReader? Published { get; set; }

    private void WirePullRequestForm()
    {
        PullRequestForm.CloseRequested += () =>
        {
            if (_creating != null) _creating.Cancel();
            else ClosePullRequestForm();
        };
        PullRequestForm.TargetChanged += async () => await CompareTargetAsync();
        PullRequestForm.CreateRequested += async () => await CreatePullRequestAsync();
        PullRequestForm.CheckRequested += async () => await SettlePullRequestAsync();
        SizeChanged += (_, _) => PullRequestForm.Fit(Bounds.Height);
        // One question at a time. The notice of a refused push is none.
        foreach (var other in ((Panel)PullRequestForm.Parent!).Children.OfType<UserControl>())
            if (other != PullRequestForm && other != Refused)
                other.PropertyChanged += (_, e) =>
                {
                    if (e.Property == IsVisibleProperty && other.IsVisible && _creating == null) ClosePullRequestForm();
                };
    }

    private void KeepWritten()
    {
        if (_pulling != null && PullRequestForm.IsForm) _written[_pulling.Plan.Branch] = PullRequestForm.Typed;
    }

    private void ClosePullRequestForm()
    {
        _pullAsked++;
        _compareAsked++;
        _preparing?.Cancel();
        if (!PullRequestForm.IsVisible) return;
        KeepWritten();
        var focused = PullRequestForm.IsKeyboardFocusWithin;
        _pulling = null;
        PullRequestForm.IsVisible = false;
        if (focused && _pullOpener is { IsEffectivelyVisible: true } opener) opener.Focus(NavigationMethod.Tab);
        else if (focused) Fetch.Focus();
    }

    // Looks at what is here first, and asks the host only when the branch can have a pull request.
    private async Task ReviewPullRequestAsync()
    {
        if (_creating != null) return;
        await _reading;
        if (Repository is not { } repository || _accounts is not { } accounts || _operation != null) return;
        KeepWritten();
        var asked = ++_pullAsked;
        _preparing?.Cancel();
        using var preparing = _preparing = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pullOpener = PullRequests.Create;
        _pulling = null;
        ClosePullReview();
        ClosePushReview();
        const string title = "New pull request";
        PullRequestForm.ShowWaiting(title, "Reading the branch…");
        UpdateLayout();
        PullRequestForm.Cancel.Focus(NavigationMethod.Tab);
        try
        {
            if (_currentBranch is not { } branch)
            {
                PullRequestForm.ShowWaiting(title, "No branch is checked out. Switch to the branch you want reviewed first.");
                return;
            }
            var plan = await PlanPushAsync(repository, null, null);
            if (asked != _pullAsked || Repository != repository) return;
            if (Missing(plan) is { } missing)
            {
                PullRequestForm.ShowWaiting($"{title} from {branch}", missing.Text);
                PullRequestForm.Offer(missing.Action, missing.Run);
                return;
            }
            // Where the branch was pushed to says whose it is.
            var ends = plan.Remote.PushUrls.Select(url => (Address: url, Source: accounts.Match(url))).Where(pair => pair.Source != null)
                .DistinctBy(pair => $"{pair.Source!.Host}/{pair.Source.Path}".ToLowerInvariant()).ToArray();
            var (address, source) = ends.Length < 2 ? ends.FirstOrDefault() : ends.FirstOrDefault(pair => pair.Source!.IsSame(PullRequests.Model.Chosen));
            if (source == null && ends.Length > 1)
            {
                PullRequestForm.ShowWaiting($"{title} from {branch}", $"{plan.Remote.Name} pushes to {string.Join(" and ", ends.Select(pair => pair.Source!.Path))}. "
                    + "Choose the one to send it from in the list of repositories, then try again.");
                return;
            }
            if (source == null || accounts.Adapter(source.Type) is not { } host)
            {
                PullRequestForm.ShowWaiting($"{title} from {branch}", $"{plan.Remote.Name}, where this branch is, is not on a host with an account.");
                PullRequestForm.Offer("Open settings", HostsRequested);
                return;
            }
            PullRequestForm.ShowWaiting($"{title} from {branch}", $"Checking {branch} on {source.Path}…");
            if (await PublishedAsync(repository, plan, address, preparing.Token) is { } moved)
            {
                if (asked != _pullAsked) return;
                PullRequestForm.ShowWaiting($"{title} from {branch}", moved);
                PullRequestForm.Offer("Fetch", () =>
                {
                    ClosePullRequestForm();
                    FetchNow(null, new());
                });
                return;
            }
            var token = await accounts.TokenAsync(source.AccountHost);
            if (asked != _pullAsked) return;
            var project = await host.ProjectAsync(source, token, preparing.Token);
            var targets = project.Parent == null ? [project]
                : new[] { await host.ProjectAsync(project.Parent, token, preparing.Token), project };
            targets = await Task.WhenAll(targets.Select(async target => target with { Reviewers = await ReviewersAsync(target.Repository) }));
            var template = Reader is IPullRequestTemplateReader reader ? await reader.PullRequestTemplateAsync(repository, plan.Commit, preparing.Token) : null;
            if (asked != _pullAsked || Repository != repository) return;
            if (_status?.Head != plan.Commit || _currentBranch != branch)
            {
                ClosePullRequestForm();
                return;
            }
            var text = _written.GetValueOrDefault(branch)
                ?? new(targets[0].Repository, targets[0].DefaultBranch ?? "", "", template ?? "", false);
            _pulling = new(repository, plan, address, project.Repository);
            PullRequestForm.ShowForm(project.Repository, plan.Target, plan.Commit, targets, text);
            await CompareTargetAsync();
            if (asked != _pullAsked) return;
            if (_uncertain.ContainsKey(branch)) PullRequestForm.ShowUnknown(Uncertain(source));
            UpdateLayout();
            if (PullRequestForm.TitleBox.IsEffectivelyEnabled) PullRequestForm.TitleBox.Focus(NavigationMethod.Tab);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked != _pullAsked) return;
            PullRequestForm.ShowWaiting(title, "Nothing was sent.");
            ShowHostFailure(ex, "Cannot read the branch.");
        }
        finally
        {
            if (_preparing == preparing) _preparing = null;
        }

        // Without them the rest still works.
        async Task<IReadOnlyList<HostReviewer>?> ReviewersAsync(HostedRepository repository)
        {
            if (accounts.Adapter(repository.Type) is not { } asked) return null;
            try
            {
                var found = await asked.ReviewersAsync(repository, await accounts.TokenAsync(repository.AccountHost), preparing.Token);
                var self = accounts.For(repository.AccountHost)?.Login;
                return found?.Where(person => person.Account == null || !person.Account.Equals(self, StringComparison.OrdinalIgnoreCase)).ToArray();
            }
            catch (HostException ex) when (ex.Problem != HostProblem.SignIn)
            {
                return [];
            }
        }
    }

    // Why the branch cannot have a pull request yet, and what to do about it.
    private (string Text, string? Action, Action? Run)? Missing(PushPlan plan)
    {
        async void Send()
        {
            ClosePullRequestForm();
            await StartPushAsync();
        }

        async void Take()
        {
            ClosePullRequestForm();
            await ReviewPullAsync();
        }

        if (_unsettled.ContainsKey(plan.Branch)) return ("It is not known whether the last push of this branch arrived.", "Check the push…", Send);
        if (plan.Remote.PushBlocked is { } reason) return ($"RepoLark does not push to {plan.Remote.Name}. {reason}", null, null);
        if (plan.Known == null) return ($"{plan.Branch} is not published yet. A pull request needs the branch on the host.", "Publish…", Send);
        var ahead = plan.Comparison.Ahead == 1 ? "1 commit" : $"{plan.Comparison.Ahead:N0} commits";
        var behind = plan.Comparison.Behind == 1 ? "1 commit" : $"{plan.Comparison.Behind:N0} commits";
        return plan.Comparison.Relation switch
        {
            BranchRelation.Equal => null,
            BranchRelation.Ahead => ($"{ahead} of {plan.Branch} {(plan.Comparison.Ahead == 1 ? "is" : "are")} not pushed yet.", "Push…", Send),
            BranchRelation.Behind => ($"{plan.Destination} has {behind} that {plan.Branch} does not have here.", "Pull…", Take),
            _ => ($"{plan.Branch} and {plan.Destination} have diverged. Bring them together first.", "Pull…", Take)
        };
    }

    // Null when the branch on the remote is exactly the commit here, asked of the remote itself.
    private async Task<string?> PublishedAsync(Repository repository, PushPlan plan, RemoteAddress address, CancellationToken token)
    {
        if ((Published ?? Sync() as IPublishedBranchReader) is not { } remote) throw new IOException("The remote cannot be asked from here.");
        var tip = await remote.PublishedTipAsync(repository, plan.Request(false), address, interactive: true, token);
        return tip == plan.Commit ? null
            : tip == null ? $"{plan.Remote.Name} has no branch {plan.Target} any more. Fetch to see what is there."
            : $"{plan.Destination} has moved since the last fetch. Fetch to see what is there.";
    }

    // Lists what the target would get, as far as it is known here. Asks no host.
    private async Task CompareTargetAsync()
    {
        var asked = ++_compareAsked;
        if (_pulling is not { } review || PullRequestForm.Target is not { } target) return;
        var changed = _status?.Files.Count ?? 0;
        var left = changed == 0 ? "" : $" {(changed == 1 ? "1 uncommitted change" : $"{changed:N0} uncommitted changes")} on this computer will not be in it.";
        var branch = PullRequestForm.TargetBranch;
        var remote = _remotes.FirstOrDefault(entry => entry.FetchUrls.Any(url => target.Repository.IsSame(_accounts?.Match(url))));
        if (remote == null || _refs.All.Commits.GetValueOrDefault($"refs/remotes/{remote.Name}/{branch}") is not { } tip || Reader is not IBranchComparer comparer)
        {
            PullRequestForm.ShowCommits(null, $"The commits of {target.Repository.Path}:{branch} are not on this computer, so RepoLark cannot list what is new.{left}");
            SuggestTitle(review, null);
            return;
        }
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            var comparison = await comparer.CompareAsync(review.Repository, tip, review.Plan.Commit, _lifetime.Token);
            if (asked != _compareAsked || _pulling != review) return;
            PullRequestForm.ShowCommits(comparison, (comparison.Behind == 0
                ? $"{remote.Name}/{branch} has every commit of {review.Plan.Branch}, as of the last fetch."
                : $"Compared with {remote.Name}/{branch}, as of the last fetch.") + left);
            SuggestTitle(review, comparison);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _compareAsked) PullRequestForm.ShowCommits(null, $"RepoLark could not compare the branches.{left}");
        }
    }

    // One commit says it all. More of them have only the name of the branch in common.
    private void SuggestTitle(PullRequestReview review, BranchComparison? comparison)
    {
        if (!string.IsNullOrEmpty(PullRequestForm.TitleBox.Text) || _written.ContainsKey(review.Plan.Branch)) return;
        PullRequestForm.TitleBox.Text = comparison is { Behind: 1, OnlyTheirs: [var only] } ? only.Subject : TitleFrom(review.Plan.Branch);
    }

    internal static string TitleFrom(string branch)
    {
        var words = branch[(branch.LastIndexOf('/') + 1)..].Replace('-', ' ').Replace('_', ' ').Trim();
        return words.Length == 0 ? "" : char.ToUpperInvariant(words[0]) + words[1..];
    }

    // Called when the status or refs were read again while the form is open.
    private void UpdatePullRequestForm()
    {
        if (_creating != null || !PullRequestForm.IsVisible) return;
        if (_pulling is not { } review) return;
        if (_currentBranch != review.Plan.Branch) ClosePullRequestForm();
        else if (_status?.Head != review.Plan.Commit) ShowPullMoved("The branch has other commits than when you opened this.");
    }

    private void ShowPullMoved(string text)
    {
        PullRequestForm.ShowMoved($"{text} Nothing was sent.");
        PullRequestForm.Offer("Review again", async () => await ReviewPullRequestAsync());
    }

    private void ShowHostFailure(Exception ex, string failed)
    {
        ShowProblem(PullRequestForm.Problem, ex switch
        {
            HostException host => HostAccounts.Explain(host),
            VaultException or RefusedException or SyncException => ex.Message,
            _ => failed
        }, ex);
        if (ex is VaultException or HostException { Problem: HostProblem.SignIn or HostProblem.Forbidden or HostProblem.SingleSignOn })
            PullRequestForm.Offer("Open settings", HostsRequested);
        else if (!PullRequestForm.IsForm) PullRequestForm.Offer("Try again", async () => await ReviewPullRequestAsync());
        if (ex is HostException { Problem: HostProblem.SignIn } && PullHost() is { } name) _accounts?.Refuse(name);
    }

    private string? PullHost() => (_pulling?.Source ?? HostedRemotes().FirstOrDefault())?.AccountHost;

    private static string Uncertain(HostedRepository source) =>
        $"The answer of {RemoteHost.Name(source.Type)} was lost, so the pull request may be there. RepoLark did not send it again. Check before you do.";

    private async Task CreatePullRequestAsync()
    {
        if (_creating != null || _pulling is not { } review || PullRequestForm.Target is not { } target || _accounts is not { } accounts
            || accounts.Adapter(review.Source.Type) is not { } host || Reader is not { } reader) return;
        var typed = PullRequestForm.Typed;
        var branch = review.Plan.Branch;
        // The host names the branch as the remote does, which can differ from its name here.
        var draft = new PullRequestDraft(review.Source, review.Plan.Target, review.Plan.Commit, target.Repository, typed.Branch, typed.Title.Trim(),
            typed.Description, typed.IsDraft) { Reviewers = typed.Reviewers };
        _written[branch] = typed;
        PullRequestForm.Problem.Text = null;
        PullRequestForm.Offer(null, null);
        PullRequestForm.Sending = true;
        PullRequestForm.Cancel.Focus(NavigationMethod.Tab);
        using var creating = _creating = new();
        using var run = Item == null ? null : State?.Activity.Start(OperationKind.CreatePullRequest, Item.Name, Item.Path, creating.Cancel);
        CreationResult? result = null;
        Exception? failure = null;
        string? moved = null;
        try
        {
            // What was reviewed has to be what is there now.
            RepositoryStatus now;
            using (await EnterReadAsync(creating.Token)) now = await reader.ReadAsync(review.Repository, creating.Token);
            moved = now.Branch != branch || now.Head != review.Plan.Commit ? "The branch has other commits than when you opened this."
                : await PublishedAsync(review.Repository, review.Plan, review.Address, creating.Token);
            if (moved != null) run?.Fail(OperationCause.Changed);
            else
            {
                var token = await accounts.TokenAsync(draft.Target.AccountHost);
                result = await PullRequestCreation.CreateOnceAsync(host, draft, token, () => run?.Begin(), creating.Token);
            }
        }
        catch (OperationCanceledException)
        {
            run?.Stop(unchanged: true);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            run?.Fail(ex);
            failure = ex;
        }
        _creating = null;
        switch (result?.Outcome)
        {
            case CreationOutcome.Created:
                run?.Succeed();
                break;
            case CreationOutcome.Existing:
                run?.Fail(OperationCause.Changed);
                break;
            case CreationOutcome.NotFound:
                run?.Fail(OperationCause.Offline);
                break;
            case CreationOutcome.Unknown:
                run?.Lose();
                break;
        }
        // Without the form, there is another repository here now.
        if (_lifetime.IsCancellationRequested || _pulling != review) return;
        PullRequestForm.Sending = false;
        if (moved != null) ShowPullMoved(moved);
        else if (failure != null) ShowHostFailure(failure, "Cannot create the pull request. Nothing was sent.");
        else if (result != null) ShowCreated(draft, branch, result);
        else PullRequestForm.Problem.Text = "Canceled. Nothing was sent.";
        if (PullRequestForm.IsVisible) FocusPullRequestForm();
    }

    private void FocusPullRequestForm()
    {
        UpdateLayout();
        Button[] buttons = [PullRequestForm.Check, PullRequestForm.Act, PullRequestForm.Create, PullRequestForm.Cancel];
        buttons.First(button => button is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } || button == PullRequestForm.Cancel).Focus(NavigationMethod.Tab);
    }

    private void ShowCreated(PullRequestDraft draft, string branch, CreationResult result)
    {
        var name = RemoteHost.Name(draft.Target.Type);
        _uncertain.Remove(branch);
        switch (result)
        {
            case { Outcome: CreationOutcome.Created, Request: { } made }:
                ClosePullRequestForm();
                _written.Remove(branch);
                if (made.Repository.PageOf(made.Number) is { } page)
                    Offer($"Created pull request #{made.Number} in {draft.Target.Path}.", "Open", () => OpenPageAsync(page));
                if (PullRequests is { IsVisible: true, Model.IsRead: true }) _ = ReadPullRequestsAsync();
                break;
            case { Outcome: CreationOutcome.Existing, Request: { } there }:
                PullRequestForm.Problem.Text = $"There is already a pull request for these two branches: #{there.Number} {there.Title}. Nothing was created.";
                if (there.Repository.PageOf(there.Number) is { } link)
                    PullRequestForm.Offer($"Open #{there.Number}", async () => await OpenPageAsync(link));
                break;
            case { Outcome: CreationOutcome.NotFound }:
                PullRequestForm.Problem.Text = $"The answer of {name} was lost, and it lists no such pull request. What you wrote is still here. "
                    + "RepoLark looks for one again before it sends anything.";
                break;
            default:
                _uncertain[branch] = draft;
                PullRequestForm.ShowUnknown(Uncertain(draft.Source));
                break;
        }
    }

    // Asks the host whether the pull request is there. Sends nothing.
    private async Task SettlePullRequestAsync()
    {
        if (_creating != null || _pulling is not { } review || !_uncertain.TryGetValue(review.Plan.Branch, out var draft)
            || _accounts is not { } accounts || accounts.Adapter(draft.Target.Type) is not { } host) return;
        PullRequestForm.Check.IsEnabled = false;
        try
        {
            var result = await PullRequestCreation.LookAsync(host, draft, await accounts.TokenAsync(draft.Target.AccountHost));
            if (_lifetime.IsCancellationRequested || _pulling != review) return;
            if (result.Outcome != CreationOutcome.Unknown) PullRequestForm.Sending = false;
            ShowCreated(draft, review.Plan.Branch, result);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (_pulling == review) ShowHostFailure(ex, "Cannot check the host.");
        }
        finally
        {
            PullRequestForm.Check.IsEnabled = true;
            if (_pulling == review && PullRequestForm.IsVisible) FocusPullRequestForm();
        }
    }
}
