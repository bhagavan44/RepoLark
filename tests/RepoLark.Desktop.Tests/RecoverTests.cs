using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

public sealed class RecoverTests : IDisposable
{
    private static readonly string Tip = new('a', 40), Lost = new('b', 40), Gone = new('c', 40), Old = new('d', 40);
    private static readonly Commit Here = new(Tip, [Old], "Avery Chen", "2026-06-13", "Tidy the toolbar");
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-recover-");

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private sealed class Logs(WindowTests.Reader reader) : IRecoveryReader, IRecoveryKeeper
    {
        public List<string> Reads { get; } = [];
        public RefLogState State { get; set; } = RefLogState.Read;
        public Exception? Error { get; set; }
        public Commit? Head { get; set; } = Here;
        public List<KeptCommit> Kept { get; } =
        [
            new(new($"refs/repolark/recovery/20260612T101500123Z-{Lost[..8]}-amend", Lost, RecoveryKind.Amend,
                DateTimeOffset.Now.AddDays(-3)), CommitKeeper.Recovery)
            {
                Details = new(Lost, [Old], "Avery Chen", "2026-06-12", "Try a wider sidebar")
            }
        ];

        public Task<RefLogPage> LogAsync(Repository trustedRoot, string reference, RefLogCursor? from, CancellationToken token)
        {
            Reads.Add($"{reference} {from?.Offset}".TrimEnd());
            if (Error != null) throw Error;
            if (State != RefLogState.Read) return Task.FromResult(new RefLogPage(State, []) { Head = Head });
            var now = DateTimeOffset.Now;
            RefLogEntry[] entries = from != null
                ? [new(Old, now.AddDays(-40), "commit: Start", CommitKeeper.Ref) { Details = new(Old, [], "Avery Chen", "2026-05-01", "Start") }]
                :
                [
                    new(Tip, now.AddMinutes(-5), "reset: moving to HEAD~1", CommitKeeper.Ref) { Details = Here },
                    new(Lost, now.AddHours(-2), "commit (amend): Try a wider sidebar with a title that does not fit in the list", CommitKeeper.LogOnly)
                    {
                        Details = new(Lost, [Old], "Avery Chen", "2026-06-12", "Try a wider sidebar with a title that does not fit in the list")
                    },
                    new(Gone, now.AddDays(-35), "commit: Try a narrower sidebar", CommitKeeper.Gone)
                ];
            return Task.FromResult(new RefLogPage(State, entries, from == null ? new(500, Gone) : null) { Head = Head });
        }

        public Task<IReadOnlyList<KeptCommit>> KeptAsync(Repository trustedRoot, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<KeptCommit>>(Kept.ToArray());

        public Task<RecoveryRef> KeepAsync(Repository trustedRoot, string commit, RecoveryKind kind, CancellationToken token) =>
            throw new NotSupportedException();

        public Task RemoveKeptAsync(Repository trustedRoot, RecoveryRef kept, CancellationToken token)
        {
            reader.Writes.Add($"remove {kept.Name}");
            Kept.RemoveAll(k => k.Ref == kept);
            return Task.CompletedTask;
        }
    }

    private sealed class Screen : IDisposable
    {
        public Screen(ThemePreference theme = ThemePreference.Light)
        {
            Window = new MainWindow(Reader, settings: new SettingsStore { State = new() { Theme = theme } });
            Git = new(Reader);
            Window.Show();
        }

        public WindowTests.Reader Reader { get; } = new() { Files = [new("src/a.cs", ".M")] };
        public MainWindow Window { get; }
        public Logs Git { get; }
        public WorkspaceView Workspace { get; private set; } = null!;
        public RecoverView View => Workspace.HistoryView.Recover;

        public async Task OpenAsync(int view)
        {
            await Window.OpenAsync(new("Projects/Orchard"));
            Workspace = Window.ActiveView!.Workspace;
            (Workspace.RecoveryReader, Workspace.RecoveryKeeper) = (Git, Git);
            Workspace.Nav.SelectedIndex = view;
            await IdleAsync();
            Workspace.Reload();
            await IdleAsync();
        }

        public async Task IdleAsync()
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await WindowTests.WaitFor(() => !Workspace.IsBusy);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
        }

        public async Task ClickAsync(Button button)
        {
            Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await IdleAsync();
        }

        public async Task SelectAsync(int index)
        {
            View.Entries.SelectedIndex = index;
            await IdleAsync();
        }

        public void Dispose() => Window.Close();
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ALostCommitIsComparedAndRecoveredWithoutSwitching(ThemePreference theme)
    {
        using var screen = new Screen(theme);
        await screen.OpenAsync(1);
        var (workspace, history, view) = (screen.Workspace, screen.Workspace.HistoryView, screen.View);
        Assert.True(history.RecoverLink.IsEffectivelyVisible);
        WindowTests.Capture(screen.Window, $"{theme}-recover-link");
        await screen.ClickAsync(history.RecoverLink);
        Assert.True(view.IsVisible);
        Assert.False(history.Browser.IsVisible);
        Assert.True(view.Sources.IsKeyboardFocusWithin);
        Assert.Equal(["In use", "On no branch", "Deleted"], view.Entries.Items.Cast<RecoverRow>().Select(row => row.State));
        Assert.Contains("never committed", view.Limits.Text);
        Assert.Equal("3+ entries", view.Count.Text);

        await screen.SelectAsync(1);
        Assert.True(history.Details.IsVisible);
        Assert.Equal(Tip, history.Details.BaseId);
        Assert.EndsWith("aaaaaaaa → bbbbbbbb", history.Details.Comparison.Text);
        Assert.False(history.Details.RevertButton.IsVisible);
        Assert.StartsWith("No branch or tag has this commit.", view.ChosenText.Text);
        Assert.False(view.Remove.IsVisible);
        WindowTests.Capture(screen.Window, $"{theme}-recover-commit");

        // A diff takes the whole view, and going back finds the same commit.
        history.Details.CommitFiles.SelectedIndex = 0;
        history.Details.CommitFiles.Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await screen.IdleAsync();
        Assert.True(history.Details.CommitDiff.IsVisible);
        Assert.False(view.IsVisible || history.Browser.IsVisible);
        Assert.Equal("← Recover", history.Back.Content);
        await screen.ClickAsync(history.Back);
        Assert.True(view.IsVisible);
        Assert.True(history.Details.IsVisible);
        Assert.Equal(1, view.Entries.SelectedIndex);

        await screen.ClickAsync(view.Restore);
        var form = workspace.NewBranch;
        Assert.True(form.IsVisible);
        Assert.False(form.SwitchBox.IsChecked);
        Assert.Equal(new BranchStart(Lost), form.Start);
        form.NameBox.Text = "rescued";
        screen.Window.UpdateLayout();
        WindowTests.Capture(screen.Window, $"{theme}-recover-form");
        var reads = screen.Git.Reads.Count;
        await screen.ClickAsync(form.Create);
        Assert.DoesNotContain(screen.Reader.Writes, write => write.Contains("switch", StringComparison.Ordinal));
        Assert.StartsWith("Created rescued from bbbbbbbb.", workspace.BarText.Text);
        Assert.Equal("Undo", workspace.BarAction.Content);
        // What is lost can be different now.
        Assert.Equal(reads + 1, screen.Git.Reads.Count);
        Assert.True(view.IsVisible);

        await screen.SelectAsync(2);
        Assert.False(history.Details.IsVisible);
        Assert.False(view.Restore.IsVisible);
        Assert.Contains("cannot be recovered here", view.ChosenText.Text);
        await screen.ClickAsync(view.More);
        Assert.Equal(("HEAD 500", 4, false), (screen.Git.Reads[^1], view.Entries.ItemCount, view.More.IsVisible));

        view.Sources.Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await screen.IdleAsync();
        Assert.False(view.IsVisible);
        Assert.True(history.Browser.IsVisible);
        Assert.False(history.Details.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task WhatRepoLarkKeptIsListedAndRemovedOnlyAfterAsking(ThemePreference theme)
    {
        using var screen = new Screen(theme);
        await screen.OpenAsync(2);
        var (workspace, view) = (screen.Workspace, screen.View);
        WindowTests.Capture(screen.Window, $"{theme}-recover-from-branches");
        await screen.ClickAsync(workspace.Branches.RecoverButton);
        Assert.Equal(1, workspace.Nav.SelectedIndex);
        view.Sources.SelectedIndex = 1;
        await screen.IdleAsync();
        var row = Assert.IsType<RecoverRow>(Assert.Single(view.Entries.Items));
        Assert.Equal(("Kept before amending", "Kept by RepoLark"), (row.What, row.State));
        Assert.Contains("not pushed", view.Limits.Text);
        await screen.SelectAsync(0);
        Assert.True(view.Restore.IsVisible);
        WindowTests.Capture(screen.Window, $"{theme}-recover-kept");

        await screen.ClickAsync(view.Remove);
        Assert.StartsWith("Stop keeping bbbbbbbb, Try a wider sidebar? No branch or tag has it", workspace.BarText.Text);
        Assert.True(workspace.BarKeep.IsFocused);
        screen.Window.UpdateLayout();
        WindowTests.Capture(screen.Window, $"{theme}-recover-remove");
        await screen.ClickAsync(workspace.BarKeep);
        Assert.Empty(screen.Reader.Writes);
        await screen.ClickAsync(view.Remove);
        await screen.ClickAsync(workspace.BarAction);
        Assert.Equal([$"remove refs/repolark/recovery/20260612T101500123Z-{Lost[..8]}-amend"], screen.Reader.Writes);
        Assert.Empty(view.Entries.Items);
        Assert.StartsWith("RepoLark keeps nothing here.", view.Nothing.Text);
        Assert.Equal(1, view.Sources.SelectedIndex);
    }

    [AvaloniaTheory]
    [InlineData(RefLogState.Off, "core.logAllRefUpdates")]
    [InlineData(RefLogState.None, "has not kept a log of HEAD")]
    [InlineData(RefLogState.Empty, "expired or was removed")]
    [InlineData(RefLogState.Unsupported, "git reflog")]
    public async Task AnEmptyListSaysWhy(RefLogState state, string said)
    {
        using var screen = new Screen();
        screen.Git.State = state;
        await screen.OpenAsync(1);
        await screen.ClickAsync(screen.Workspace.HistoryView.RecoverLink);
        Assert.True(screen.View.Nothing.IsVisible);
        Assert.Contains(said, screen.View.Nothing.Text);
    }

    [AvaloniaFact]
    public async Task AFailedReadIsShownInPlaceAndLeavingClosesTheList()
    {
        using var screen = new Screen();
        screen.Git.Error = new GitException("Git command failed.", "fatal: bad object");
        await screen.OpenAsync(1);
        var (history, view) = (screen.Workspace.HistoryView, screen.View);
        await screen.ClickAsync(history.RecoverLink);
        Assert.Equal(("Cannot read Git's log. Refresh to try again.", "fatal: bad object"), (view.Problem.Text, view.Problem.Detail));

        screen.Git.Error = null;
        view.Sources.SelectedIndex = 2;
        await screen.IdleAsync();
        Assert.Null(view.Problem.Text);
        Assert.StartsWith("refs/heads/", screen.Git.Reads[^1]);
        // Comparing goes on in the history, from the commit that was found.
        await screen.SelectAsync(1);
        await screen.ClickAsync(history.CompareFrom);
        Assert.True(history.Browser.IsVisible);
        Assert.Equal(Lost, history.ComparisonBase!.Id);

        await screen.Workspace.OpenRecoverAsync();
        screen.Workspace.Nav.SelectedIndex = 0;
        screen.Workspace.Nav.SelectedIndex = 1;
        await screen.IdleAsync();
        Assert.False(view.IsVisible);
        Assert.True(history.Browser.IsVisible);
    }

    [AvaloniaFact]
    public async Task WithoutAFirstCommitOnTheBranchACommitCanStillBeFound()
    {
        using var screen = new Screen();
        screen.Git.Head = null;
        await screen.OpenAsync(1);
        await screen.ClickAsync(screen.Workspace.HistoryView.RecoverLink);
        await screen.SelectAsync(1);
        var details = screen.Workspace.HistoryView.Details;
        Assert.Null(details.BaseId);
        Assert.False(details.RevertButton.IsVisible || details.CherryPickButton.IsVisible || details.BranchButton.IsVisible);
    }

    private string Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root.FullName, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_root.FullName, "..", "no.gitconfig");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.Trim();
    }

    [AvaloniaFact]
    public async Task AnAbandonedCommitIsRecoveredInTheWindowWithGitItself()
    {
        Git("init", "--quiet", "--initial-branch=main", "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"), ("commit.gpgSign", "false"),
                     ("core.autocrlf", "false") })
            Git("config", key, value);
        var file = Path.Combine(_root.FullName, "a.txt");
        File.WriteAllText(file, "one\n");
        Git("add", "a.txt");
        Git("commit", "--quiet", "-m", "One");
        File.WriteAllText(file, "two\n");
        Git("commit", "--quiet", "-am", "Two");
        var lost = Git("rev-parse", "HEAD");
        Git("reset", "--quiet", "--hard", "HEAD~1");
        File.WriteAllText(file, "mine\n");
        string State() => string.Join('\n', Git("symbolic-ref", "HEAD"), Git("rev-parse", "HEAD"), Git("ls-files", "--stage"),
            Git("status", "--porcelain"), File.ReadAllText(file));
        var before = State();

        var window = new MainWindow(new GitReader(GitReader.Discover()!));
        window.Show();
        try
        {
            await window.OpenAsync(new(_root.FullName));
            var workspace = window.ActiveView!.Workspace;
            var view = workspace.HistoryView.Recover;
            workspace.Writer = new GitWriter(GitReader.Discover()!);
            workspace.Reload();
            await WindowTests.WaitFor(() => !workspace.IsBusy);
            await workspace.OpenRecoverAsync();
            var row = view.Entries.Items.Cast<RecoverRow>().Single(r => r.Id == lost);
            Assert.Equal("On no branch", row.State);
            view.Entries.SelectedItem = row;
            await WindowTests.WaitFor(() => !workspace.IsBusy && workspace.HistoryView.Details.IsVisible);
            window.UpdateLayout();
            view.Restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WindowTests.WaitFor(() => workspace.NewBranch.IsVisible);

            workspace.NewBranch.NameBox.Text = "main";
            Assert.False(workspace.NewBranch.Create.IsEnabled);
            workspace.NewBranch.NameBox.Text = "rescued";
            workspace.NewBranch.Create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WindowTests.WaitFor(() => !workspace.IsBusy && !workspace.NewBranch.IsVisible);
            Assert.Equal(lost, Git("rev-parse", "refs/heads/rescued"));
            Assert.Equal(before, State());
            await WindowTests.WaitFor(() => view.Entries.Items.Cast<RecoverRow>().Any(r => r.Id == lost && r.State == "In use"));

            workspace.BarAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WindowTests.WaitFor(() => !workspace.IsBusy && workspace.BarText.Text == "rescued was removed.");
            Assert.Equal("refs/heads/main", Git("for-each-ref", "--format=%(refname)"));
            Assert.Equal(before, State());
        }
        finally
        {
            window.Close();
        }
    }
}
