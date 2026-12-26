using System.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The Git and Hosts sections. Git's own settings are read from and written to the global Git config.
internal sealed partial class SettingsViewModel
{
    private InputRow _name = null!;
    private InputRow _email = null!;
    private SwitchRow _sign = null!;
    private IdentityFormRow _form = null!;
    private AddHostRow _addHost = null!;
    private SwitchRow _prune = null!;
    private ChoiceRow _titles = null!;
    private ChoiceRow _diverged = null!;
    private GitSettings? _git;
    private string? _gitProblem;

    // Null until Git is found.
    public Func<IGitConfig?> GitConfig { get; set; } = () => null;
    // The program in use and its version, or null without Git.
    public Func<(string Path, string Version)?> GitProgram { get; set; } = () => null;
    // The version of a program, or null when it is not Git.
    public Func<string, Task<string?>> CheckGit { get; set; } = _ => Task.FromResult<string?>(null);
    public Func<IRemoteSync?> RemoteSync { get; set; } = () => null;
    public Func<Task<string?>> PickGit { get; set; } = () => Task.FromResult<string?>(null);

    public Func<Task<string?>> PickFolder
    {
        set => _form.Pick = value;
    }

    private void CreateGitRows()
    {
        _name = new("Name", SaveIdentityAsync);
        _email = new("Email", SaveIdentityAsync);
        _sign = new("Sign commits", "Uses the key in your Git settings.",
            sign => ChangeGitAsync(git => git.SetSigningAsync(sign, default)));
        _form = new(AddIdentityAsync);
        _titles = new(_state, "Titles in repositories without a workflow", ["Any text", "Conventional"],
            s => (int)s.CommitTitles, (s, i) => s with { CommitTitles = (CommitTitles)i });
        _diverged = new(_state, "When you and the remote both have new commits", ["Ask me", "Merge", "Rebase"],
            s => (int)s.WhenDiverged, (s, i) => s with { WhenDiverged = (PullChoice)i });
        _prune = new("Forget branches that were deleted on the remote", "Your local branches are never removed.", prune =>
        {
            _state.Settings = _state.Settings with { PruneOnFetch = prune };
            return Task.CompletedTask;
        });
    }

    // The program in use changed.
    public void ShowGit()
    {
        ShowGroups();
        if (_git != null) _ = LoadGitAsync();
    }

    // Reads the config again, so changes made by other tools show.
    public async Task LoadGitAsync()
    {
        if (GitConfig() is not { } git) return;
        try
        {
            var read = await git.ReadAsync(default);
            var rebuild = _git == null || !read.Folders.SequenceEqual(_git.Folders) || _gitProblem != null;
            _git = read;
            _gitProblem = null;
            _name.Show(read.Identity.Name);
            _email.Show(read.Identity.Email);
            _sign.Show(read.SignCommits);
            // Rebuilding would take the focus away from the box the user moved to.
            if (rebuild) ShowGroups();
        }
        catch (Exception ex) when (IsGitFailure(ex))
        {
            _git = null;
            _gitProblem = (ex as GitException)?.Detail ?? ex.Message;
            ShowGroups();
        }
    }

    private static bool IsGitFailure(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception;

    private async Task<bool> ChangeGitAsync(Func<IGitConfig, Task> change)
    {
        if (GitConfig() is not { } git) return false;
        var done = false;
        try
        {
            await change(git);
            done = true;
        }
        catch (Exception ex) when (IsGitFailure(ex))
        {
            Say($"Git could not change your settings. {(ex as GitException)?.Detail ?? ex.Message}");
        }
        await LoadGitAsync();
        return done;
    }

    private Task SaveIdentityAsync()
    {
        var identity = new GitIdentity(_name.Value.Trim(), _email.Value.Trim());
        return ChangeGitAsync(git => git.SetIdentityAsync(identity, default));
    }

    private async Task AddIdentityAsync(IdentityFormRow form)
    {
        var (folder, identity) = (form.Folder!, new GitIdentity(form.Name.Trim(), form.Email.Trim()));
        if (await ChangeGitAsync(git => git.SetFolderIdentityAsync(folder, identity, default))) form.CancelCommand.Execute(null);
    }

    private async Task RemoveIdentityAsync(FolderIdentity folder)
    {
        if (!await ChangeGitAsync(git => git.RemoveFolderIdentityAsync(folder, default))) return;
        Offer($"Removed the identity for {folder.Folder}",
            () => _ = ChangeGitAsync(git => git.RestoreFolderIdentityAsync(folder, default)));
    }

    private IReadOnlyList<SettingGroup> GitGroups()
    {
        var program = GitProgram();
        var help = program?.Path;
        if (program is { } old && !GitVersions.ChecksMissingCommits(old.Version))
            help += $"\nOlder than Git {GitVersions.TriesCommits}, so Release flow does not check for missing commits.";
        var choose = new ActionRow(program is { } found ? $"Git {found.Version}" : "Git was not found", help,
            "Choose another", ChooseGitAsync);
        SettingRow[] programRows = _state.Settings.GitPath == null ? [choose]
            : [choose, new ActionRow("Chosen by you", null, "Use the detected one", () =>
            {
                _state.Settings = _state.Settings with { GitPath = null };
                ShowGroups();
                return Task.CompletedTask;
            })];
        var programGroup = new SettingGroup("Git program", programRows);
        _prune.Show(_state.Settings.PruneOnFetch);
        _diverged.Refresh();
        var fetchGroup = new SettingGroup("Fetch and pull", [_diverged, _prune]);
        _titles.Refresh();
        if (_git == null)
            return
            [
                new("Identity", [new TextRow(_gitProblem == null ? "Reading your Git settings…" : "Cannot read your Git settings",
                    help: _gitProblem)]),
                new("Commits", [_titles]),
                fetchGroup,
                programGroup
            ];
        SettingRow[] folders =
        [
            .. _git.Folders.Select(folder => new ActionRow(folder.Folder,
                string.Join(", ", new[] { folder.Identity.Name, folder.Identity.Email }.Where(part => part.Length > 0)),
                "Remove", () => RemoveIdentityAsync(folder))),
            _form
        ];
        return
        [
            new("Identity", [_name, _email], "Shown on your commits. Saved to your global Git settings, so other Git tools use it too."),
            new("Different identity by folder", folders, "For example, a personal email for personal projects."),
            new("Commits", [_titles, _sign]),
            fetchGroup,
            programGroup
        ];
    }

    private async Task ChooseGitAsync()
    {
        if (await PickGit() is not { } path) return;
        if (await CheckGit(path) == null)
        {
            Say($"That is not Git {GitVersions.Minimum} or later. Nothing was changed.");
            return;
        }
        _state.Settings = _state.Settings with { GitPath = path };
        ShowGroups();
        await LoadGitAsync();
    }

    private IReadOnlyList<SettingGroup> HostGroups()
    {
        var used = _state.Repositories.Select(r => r.Host).OfType<string>().GroupBy(host => host)
            .ToDictionary(group => group.Key, group => group.Count());
        var own = _state.Settings.Hosts;
        // The user's hosts, and those in their repositories that the name does not identify.
        SettingRow[] rows =
        [
            .. own.Select(host => host.Address).Union(used.Keys.Where(address => RemoteHost.Recognize(address) == null))
                .Order(StringComparer.Ordinal)
                .Select(address =>
                {
                    var entry = own.FirstOrDefault(host => host.Address == address);
                    return new HostRow(address, used.GetValueOrDefault(address), entry?.Type,
                        type => SetHost(address, type), entry == null ? null : () => RemoveHost(entry),
                        used.ContainsKey(address) ? () => CheckSignInAsync(address) : null);
                }),
            _addHost
        ];
        string[] recognized = ["github.com", "gitlab.com", "dev.azure.com", "bitbucket.org"];
        return
        [
            new("Your own hosts", rows,
                "Addresses in your repositories that RepoLark cannot recognize by name appear here. " +
                "RepoLark never asks for or stores passwords."),
            AccountGroup(),
            new("Recognized automatically",
                recognized.Select(SettingRow (host) => used.ContainsKey(host)
                    ? new ActionRow(host, RemoteHost.Name(RemoteHost.Recognize(host)!.Value), "Check sign-in", () => CheckSignInAsync(host))
                    : new TextRow(host, RemoteHost.Name(RemoteHost.Recognize(host)!.Value))).ToArray())
        ];
    }

    // Asks one repository on the host for its branches. The user started it, so a sign-in window may appear.
    private async Task CheckSignInAsync(string address)
    {
        if (RemoteSync() is not { } sync || _state.Repositories.FirstOrDefault(r => r.Host == address) is not { } item) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        Say($"Checking sign-in to {address}…");
        try
        {
            await sync.CheckSignInAsync(item.Repository, limit.Token);
            foreach (var other in _state.Repositories.Where(r => r.Host == address)) other.SignInNeeded = false;
            Say($"Signed in to {address}");
        }
        catch (OperationCanceledException)
        {
            Say($"{address} did not answer.");
        }
        catch (SyncException ex)
        {
            if (ex.Kind == SyncFailure.SignIn) item.SignInNeeded = true;
            Say($"{ex.Message} {ex.Detail}");
        }
        catch (Exception ex) when (IsGitFailure(ex))
        {
            Say((ex as GitException)?.Detail ?? ex.Message);
        }
    }

    private void SetHost(string address, HostType? type)
    {
        var others = _state.Settings.Hosts.Where(host => host.Address != address);
        _state.Settings = _state.Settings with { Hosts = new(others.Append(new(address, type))) };
    }

    private bool AddHost(string typed)
    {
        var address = RemoteHost.FromAddress(typed);
        if (address == null)
        {
            Say("Enter a host address, such as git.example.com.");
            return false;
        }
        if (_state.Settings.Hosts.All(host => host.Address != address)) SetHost(address, null);
        return true;
    }

    private void RemoveHost(HostSetting removed)
    {
        _state.Settings = _state.Settings with { Hosts = new(_state.Settings.Hosts.Where(host => host != removed)) };
        Offer($"Removed {removed.Address}", () => SetHost(removed.Address, removed.Type));
    }
}
