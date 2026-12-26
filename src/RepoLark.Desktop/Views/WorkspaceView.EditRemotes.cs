using Avalonia.Controls;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Adding, renaming, changing and removing remotes. Only settings and remembered branches change here, and nothing is
// contacted. Fetching is a step of its own.
public partial class WorkspaceView
{
    private enum RemoteAsk { Add, Rename, Address, Remove }

    // What the open form is about. The setup is what the user was shown, and null for a new remote.
    private (RemoteAsk Ask, RemoteSetup? Setup)? _remoteAsk;
    // Only the latest preview asked for is shown.
    private int _remoteAsked;

    // Null takes the writer and the reader, which can do this when they are Git's.
    internal IRemoteEditor? RemoteEditor { get; set; }
    internal IRemoteSetupReader? RemoteSetups { get; set; }

    private IRemoteEditor? RemoteWriter => Writer == null ? null : RemoteEditor ?? Writer as IRemoteEditor;

    private void WireRemoteForm()
    {
        var list = Branches.RemoteList;
        list.AddRequested += AskForRemote;
        list.FetchRequested += async name => await FetchRemoteAsync(name);
        list.RenameRequested += async (name, opener) => await PreviewRemoteAsync(RemoteAsk.Rename, name, opener);
        list.AddressRequested += async (name, opener) => await PreviewRemoteAsync(RemoteAsk.Address, name, opener);
        list.RemoveRequested += async (name, opener) => await PreviewRemoteAsync(RemoteAsk.Remove, name, opener);
        RemoteForm.Accepted += async (name, address, push) =>
        {
            switch (_remoteAsk)
            {
                case (RemoteAsk.Add, _): await AddRemoteAsync(name, address); break;
                case (RemoteAsk.Rename, { } setup): await RenameRemoteAsync(setup, name); break;
                case (RemoteAsk.Address, { } setup): await ChangeAddressAsync(setup, address, push); break;
                case (RemoteAsk.Remove, { } setup): await RemoveRemoteAsync(setup); break;
            }
        };
        RemoteForm.Closed += () => _remoteAsk = null;
        // One question at a time. The notice of a refused push is none.
        foreach (var other in ((Panel)RemoteForm.Parent!).Children.OfType<UserControl>())
            if (other != RemoteForm && other != Refused)
                other.PropertyChanged += (_, e) =>
                {
                    if (e.Property == IsVisibleProperty && other.IsVisible) CloseRemoteForm();
                };
        SizeChanged += (_, _) => RemoteForm.Fit(Bounds.Height);
    }

    private void CloseRemoteForm()
    {
        _remoteAsked++;
        RemoteForm.Close();
    }

    private bool ReadyToAskRemote()
    {
        if (RemoteWriter == null || Repository == null || IsBusy) return false;
        CloseRemoteForm();
        CloseRefForms();
        NewBranch.Close();
        ClosePullReview();
        ClosePushReview();
        Branches.Problem.Text = null;
        return true;
    }

    // Takes in the remotes that were just read, and drops what is about one that is gone or has another address. That
    // can also have happened in another tab or a terminal.
    private void TakeRemotes(IReadOnlyList<GitRemote> remotes)
    {
        var before = _remotes;
        _remotes = remotes;
        ShowRemoteRows();
        if (!_remotesKnown) return;
        static bool Same(GitRemote a, GitRemote b) => a.FetchUrls.SequenceEqual(b.FetchUrls) && a.PushUrls.SequenceEqual(b.PushUrls);
        var gone = before.Where(old => remotes.All(now => now.Name != old.Name)).ToArray();
        var added = remotes.Where(now => before.All(old => old.Name != now.Name)).ToArray();
        foreach (var old in before)
        {
            var now = remotes.FirstOrDefault(remote => remote.Name == old.Name);
            if (now != null && Same(now, old)) continue;
            // The same addresses under a new name, and no other remote it could be, is a rename.
            var renamed = now == null && gone.Count(other => Same(other, old)) == 1
                && added.Where(other => Same(other, old)).ToArray() is [var only] ? only.Name : null;
            LetGo(old, now, renamed);
        }
    }

    private void LetGo(GitRemote old, GitRemote? now, string? renamed)
    {
        if (_review?.State.Remote == old.Name) ClosePullReview();
        if (_push?.Remote.Name == old.Name) ClosePushReview();
        if (_refusal?.Remote == old.Name)
        {
            if (renamed != null) _refusal = _refusal with { Remote = renamed };
            else ForgetRefusal();
            ShowRefusal();
        }
        if (RemoteForm.IsVisible && _remoteAsk is { Setup: { } setup } && setup.Name == old.Name)
            RemoteForm.Stop($"{old.Name} changed since this was read. Close this and look again.");

        foreach (var (branch, request) in _unsettled.Where(entry => entry.Value.Remote == old.Name).ToArray())
        {
            var shown = _lost == request;
            if (renamed != null)
            {
                // The remote can still be asked, under its new name.
                var moved = _unsettled[branch] = request with { Remote = renamed };
                if (!shown) continue;
                _lost = moved;
                PushReview.ShowUnknown(moved, PushReview.Problem.Detail);
            }
            else if (now == null || !now.PushUrls.SequenceEqual(request.Addresses))
            {
                _unsettled.Remove(branch);
                if (shown) ClosePushReview();
                Problem.Text = $"The last push of {branch} to {old.Name} was cut off. RepoLark can no longer find out whether it arrived, because "
                    + (now == null ? $"{old.Name} was removed." : $"{old.Name} has another address.");
            }
        }
    }

    private void ShowRemoteRows() => Branches.RemoteList.Show(
        _remotes.Select(remote => RemoteRow.Create(remote, FetchedNote(remote.Name), RemoteWriter != null)).ToArray(), RemoteWriter != null);

    private string FetchedNote(string remote)
    {
        if (FetchTimeOf(remote) is not { } time) return "Not fetched yet";
        return $"Fetched {(RelativeTime.Format(time, DateTimeOffset.Now) is { } age ? char.ToLower(age[0]) + age[1..] : time.LocalDateTime.ToString("d"))}";
    }

    private string LastFetch(RemoteSetup setup, string then) =>
        FetchTimeOf(setup.Name) == null ? $"{FetchedNote(setup.Name)}." : $"{FetchedNote(setup.Name)}. {then}";

    // A few names, and how many more there are.
    private static string Few(IReadOnlyList<string> names)
    {
        const int most = 5;
        return string.Join(", ", names.Take(most)) + (names.Count > most ? $" and {names.Count - most:N0} more" : "");
    }

    private static string HowMany(int count) => count == 1 ? "1 branch" : $"{count:N0} branches";

    private const string NoContact = "Only settings on this computer change. Nothing is contacted: fetch afterwards to see whether it works.";

    private void AskForRemote(Control? opener)
    {
        if (!ReadyToAskRemote()) return;
        _remoteAsk = (RemoteAsk.Add, null);
        RemoteForm.Open(new("Add a remote", "Add remote", NoContact)
        {
            Name = _remotes.Count == 0 ? "origin" : "", Address = _ => "",
            CheckName = name => RemoteNames.Check(name, _remotes.Select(remote => remote.Name)),
            CheckAddress = (address, _) => RemoteAddresses.Check(address)
        }, opener);
    }

    private async Task PreviewRemoteAsync(RemoteAsk ask, string name, Control? opener)
    {
        if (!ReadyToAskRemote() || (RemoteSetups ?? Reader as IRemoteSetupReader) is not { } reader) return;
        var asked = _remoteAsked;
        var repository = Repository!;
        RemoteSetup? setup;
        try
        {
            using var slot = await EnterReadAsync(_lifetime.Token);
            setup = await reader.RemoteSetupAsync(repository, name, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            if (asked == _remoteAsked) ShowProblem(Branches.Problem, $"Cannot read {name}. Refresh, then try again.", ex);
            return;
        }
        // Something else was asked for, or changed, while this was read.
        if (asked != _remoteAsked || Repository != repository || _writing) return;
        if (setup == null)
        {
            Branches.Problem.Text = $"There is no remote named {name} any more. Refresh to update the list.";
            return;
        }
        _remoteAsk = (ask, setup);
        RemoteForm.Open(ask switch
        {
            RemoteAsk.Rename => RenameQuestion(setup),
            RemoteAsk.Address => AddressQuestion(setup),
            _ => RemoveQuestion(setup)
        }, opener);
    }

    private static List<RefFact> Addresses(RemoteSetup setup)
    {
        static string List(IReadOnlyList<RemoteAddress> urls) => urls.Count == 0 ? "None" : string.Join(", ", urls.Select(url => url.Display));
        var (stored, push) = (setup.Stored, setup.StoredPush);
        var facts = new List<RefFact>
        {
            new(stored.Count > 1 ? "Fetch addresses" : "Fetch address", List(stored)),
            new(push.Count > 1 ? "Push addresses" : "Push address", push.Count == 0 && stored.Count < 2 ? "The same" : List(push.Count == 0 ? stored : push))
        };
        // What Git makes of them, when its rewriting rules say something else.
        var used = setup.Remote;
        if (!used.FetchUrls.SequenceEqual(stored) || !used.PushUrls.SequenceEqual(push.Count == 0 ? stored : push))
            facts.Add(new("Git uses", used.FetchUrls.SequenceEqual(used.PushUrls) ? List(used.FetchUrls)
                : $"{List(used.FetchUrls)} to fetch, {List(used.PushUrls)} to push"));
        return facts;
    }

    private static string? PushSettings(RemoteSetup setup)
    {
        // A branch that follows it too is in the list of those already.
        var pushers = setup.Pushers.Except(setup.Followers).ToArray();
        var parts = new List<string>();
        if (pushers.Length > 0) parts.Add($"{Few(pushers)} {(pushers.Length == 1 ? "pushes" : "push")} to it.");
        if (setup.PushDefaultOutside) parts.Add("Your own Git settings name it as where pushes go. They are left as they are.");
        else if (setup.PushDefault) parts.Add("It is where pushes go by default.");
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    // The question about a push that was cut off can only be asked where it went.
    private string? Unsettled(string remote) =>
        _unsettled.Values.Where(request => request.Remote == remote).Select(request => request.Branch).ToArray() is { Length: > 0 } branches
            ? $"The last push of {Few(branches)} to {remote} was cut off. RepoLark can no longer find out whether it arrived after this." : null;

    private RemoteQuestion RenameQuestion(RemoteSetup setup)
    {
        var facts = Addresses(setup);
        var all = setup.Branches.Concat(setup.Others).ToArray();
        facts.Add(new("Remote branches", all.Length == 0 ? "None remembered here." : $"{HowMany(all.Length)} remembered here {(all.Length == 1 ? "moves" : "move")} with it: {Few(all)}"));
        facts.Add(new("Local branches", setup.Followers.Count == 0 ? "None follow it."
            : $"{Few(setup.Followers)} {(setup.Followers.Count == 1 ? "keeps" : "keep")} following it under the new name."));
        if (PushSettings(setup) is { } push) facts.Add(new("Pushes", push));
        facts.Add(new("Last fetch", LastFetch(setup, "The time moves along.")));
        return new($"Rename {setup.Name}", "Rename", "Only the name on this computer changes. Nothing is contacted.")
        {
            Facts = facts, Name = setup.Name, Blocked = _ => setup.Blocked,
            // The name it has is no mistake, but there is nothing to do yet.
            CheckName = name => name == setup.Name ? ""
                : RemoteNames.Check(name, _remotes.Select(remote => remote.Name))
                    ?? (_refs.All.RemoteBranches.Any(branch => branch.Remote == name)
                        ? $"Branches of an earlier remote named {name} are still here. Choose another name." : null)
        };
    }

    private RemoteQuestion AddressQuestion(RemoteSetup setup)
    {
        var facts = Addresses(setup);
        var count = setup.Branches.Count;
        facts.Add(new("Remote branches", count == 0 ? "None remembered here."
            : $"{HowMany(count)} {(count == 1 ? "stays" : "stay")} as last seen at the old address, until you fetch."));
        facts.Add(new("Local branches", setup.Followers.Count == 0 ? "None follow it."
            : $"{Few(setup.Followers)} {(setup.Followers.Count == 1 ? "keeps" : "keep")} following it, at the new address."));
        if (PushSettings(setup) is { } push) facts.Add(new("Pushes", push));
        facts.Add(new("Last fetch", LastFetch(setup, "A new fetch address clears the time.")));
        bool Hidden(bool side) => (side ? setup.StoredPush : setup.Stored).Count == 1 && (side ? setup.PushAddress : setup.Address) == null;
        var hidden = Hidden(false) || Hidden(true)
            ? "An address stored here holds sign-in details or is one RepoLark does not accept, so it is not shown in full. Enter a whole new one." : null;
        return new($"Change the address of {setup.Name}", "Change address", NoContact)
        {
            Facts = facts, BothSides = setup.StoredPush.Count > 0, Blocked = setup.AddressBlocked,
            Warning = string.Join(" ", new[] { hidden, Unsettled(setup.Name) }.OfType<string>()) is { Length: > 0 } warning ? warning : null,
            Address = side => (side ? setup.PushAddress : setup.Address) ?? "",
            CheckAddress = (address, side) => address == (side ? setup.PushAddress : setup.Address) ? "" : RemoteAddresses.Check(address)
        };
    }

    private RemoteQuestion RemoveQuestion(RemoteSetup setup)
    {
        var facts = Addresses(setup);
        facts.Add(new("Remote branches", setup.Branches.Count == 0 ? "None remembered here."
            : $"{HowMany(setup.Branches.Count)} remembered here {(setup.Branches.Count == 1 ? "is" : "are")} deleted: {Few(setup.Branches)}"));
        if (setup.Others.Count > 0) facts.Add(new("Left behind", $"{Few(setup.Others)}, which its fetch rules leave out."));
        facts.Add(new("Local branches", setup.Followers.Count == 0 ? "None follow it."
            : $"{Few(setup.Followers)} {(setup.Followers.Count == 1 ? "stays and loses its" : "stay and lose their")} upstream."));
        if (PushSettings(setup) is { } push) facts.Add(new("Pushes", push));
        facts.Add(new("Last fetch", LastFetch(setup, "The time is forgotten.")));
        var one = setup.OnlyHere == 1;
        var commits = one ? "1 commit" : $"{setup.OnlyHere:N0} commits";
        var only = setup.OnlyHere == 0 ? null
            : $"{commits} {(one ? "is" : "are")} on no other branch or tag here"
              + (setup.OnlyHereBranches.Count > 0 ? $": see {Few(setup.OnlyHereBranches)}" : "")
              + (one ? ". Git deletes it in time. Make a branch first to keep it." : ". Git deletes them in time. Make a branch first to keep them.");
        return new($"Remove {setup.Name}?", $"Remove {setup.Name}",
            "Only this computer changes. The repository at that address keeps everything, and is not contacted. This cannot be undone.")
        {
            Facts = facts, Blocked = _ => setup.Blocked, Removes = true,
            Warning = string.Join(" ", new[] { only, Unsettled(setup.Name) }.OfType<string>()) is { Length: > 0 } warning ? warning : null
        };
    }

    // Runs one change. What Git said about a failure, and how far it got, goes where the change was asked for.
    private async Task<bool> ChangeRemoteAsync(OperationKind kind, string progress, Func<IRemoteEditor, Repository, CancellationToken, Task> change,
        ErrorNote note)
    {
        if (RemoteWriter is not { } editor || Repository is not { } repository) return false;
        // A way back that was offered can name a remote as it was.
        HideBar();
        note.Text = null;
        GitException? failure = null;
        var canceled = false;
        var done = await ChangeAsync(kind, progress, async token =>
        {
            try
            {
                await change(editor, repository, token);
                if (note == RemoteForm.Problem) CloseRemoteForm();
            }
            catch (OperationCanceledException)
            {
                // It is only canceled before Git starts.
                canceled = true;
                Run?.Stop(unchanged: true);
                throw;
            }
            catch (GitException ex)
            {
                failure = ex;
                throw;
            }
        }, "Cannot change the remote. Check it, then try again.", "", note, refs: true);
        if (failure != null) ShowProblem(note, failure.Message, failure);
        if (failure is RemotePartlyException && note == RemoteForm.Problem) RemoteForm.Stop("What this showed is out of date.");
        if (canceled) Report("Canceled. Nothing was changed.");
        return done;
    }

    // The remote is as wanted, whatever else Git said.
    private void NoteRemoteProblem(string said, RemoteChanged changed)
    {
        if (changed.Problem is not { } problem) return;
        Problem.Text = $"{said} Git also reported a problem.";
        Problem.Detail = problem;
    }

    private async Task AddRemoteAsync(string name, string address)
    {
        RemoteChanged? added = null;
        if (!await ChangeRemoteAsync(OperationKind.AddRemote, $"Adding {name}…",
                async (editor, repository, token) => added = await editor.AddRemoteAsync(repository, name, address, token), RemoteForm.Problem)) return;
        var said = $"Added {name}. Nothing was contacted.";
        if (added!.CanUndo) Offer(said, "Undo", async () =>
        {
            if (await ChangeRemoteAsync(OperationKind.RemoveRemote, $"Removing {name}…",
                    (editor, repository, token) => editor.RemoveRemoteAsync(repository, added.After, token), Problem))
                Tell($"{name} was removed.");
        });
        else Tell(said);
        NoteRemoteProblem(said, added);
        Branches.RemoteList.FocusFetch(name);
    }

    private async Task RenameRemoteAsync(RemoteSetup setup, string name)
    {
        var old = setup.Name;
        var at = FetchTimeOf(old);
        RemoteChanged? renamed = null;
        var done = await ChangeRemoteAsync(OperationKind.RenameRemote, $"Renaming {old}…", async (editor, repository, token) =>
        {
            renamed = await editor.RenameRemoteAsync(repository, setup, name, token);
            MoveFetchTime(old, name, at);
        }, RemoteForm.Problem);
        if (!done)
        {
            // Git can have stopped after it gave the remote its new name.
            if (_remotesKnown && _remotes.Any(remote => remote.Name == name) && _remotes.All(remote => remote.Name != old)) ShowMoved(old, name, at);
            return;
        }
        var said = $"Renamed {old} to {name}. Nothing was contacted.";
        if (renamed!.CanUndo) Offer(said, "Undo", async () =>
        {
            var latest = FetchTimeOf(name);
            if (await ChangeRemoteAsync(OperationKind.RenameRemote, $"Renaming {name} back…", async (editor, repository, token) =>
                {
                    await editor.RenameRemoteAsync(repository, renamed.After, old, token);
                    MoveFetchTime(name, old, latest);
                }, Problem))
                Tell($"The remote is named {old} again.");
        });
        else Tell(said);
        NoteRemoteProblem(said, renamed);
        Branches.RemoteList.FocusFetch(name);
    }

    private DateTimeOffset? FetchTimeOf(string remote) => Item == null ? null : State?.Fetches.Of(Item, remote);

    private void MoveFetchTime(string from, string to, DateTimeOffset? at)
    {
        if (Item != null) State?.Fetches.Rename(Item, from, to, at);
    }

    private void ShowMoved(string from, string to, DateTimeOffset? at)
    {
        MoveFetchTime(from, to, at);
        ShowRemoteRows();
        ShowFetched();
    }

    private async Task ChangeAddressAsync(RemoteSetup setup, string address, bool push)
    {
        var name = setup.Name;
        var before = push ? setup.PushAddress : setup.Address;
        var at = FetchTimeOf(name);
        var shown = Item?.FetchedAt;
        RemoteChanged? changed = null;
        if (!await ChangeRemoteAsync(OperationKind.ChangeRemote, $"Changing the address of {name}…", async (editor, repository, token) =>
            {
                changed = await editor.ChangeAddressAsync(repository, setup, address, push, token);
                // What was fetched came from somewhere else. A push address says nothing about that.
                if (!push) ForgetFetched(name);
            }, RemoteForm.Problem)) return;
        var said = $"Changed the {(push ? "push " : "")}address of {name}. Nothing was contacted.";
        if (changed!.CanUndo && before != null) Offer(said, "Undo", async () =>
        {
            if (await ChangeRemoteAsync(OperationKind.ChangeRemote, $"Changing the address of {name} back…", async (editor, repository, token) =>
                {
                    await editor.ChangeAddressAsync(repository, changed.After, before, push, token);
                    if (push || Item == null) return;
                    State?.Fetches.Restore(Item, name, at);
                    Item.FetchedAt = shown;
                }, Problem))
                Tell($"{name} has its old address again.");
        });
        else Tell(said);
        NoteRemoteProblem(said, changed);
        Branches.RemoteList.FocusFetch(name);
    }

    private void ForgetFetched(string remote)
    {
        if (Item == null) return;
        if (_remotes.Count < 2 || _remotes.Any(r => r.IsDefault && r.Name == remote)) Item.FetchedAt = null;
        State?.Fetches.Forget(Item, remote);
    }

    private async Task RemoveRemoteAsync(RemoteSetup setup)
    {
        var name = setup.Name;
        if (!await ChangeRemoteAsync(OperationKind.RemoveRemote, $"Removing {name}…", async (editor, repository, token) =>
            {
                await editor.RemoveRemoteAsync(repository, setup, token);
                ForgetFetched(name);
            }, RemoteForm.Problem)) return;
        Tell($"Removed {name} from this repository." + (setup.Followers.Count == 0 ? ""
            : $" No longer following it: {Few(setup.Followers)}."));
        Branches.RemoteList.Add.Focus(Avalonia.Input.NavigationMethod.Tab);
    }
}
