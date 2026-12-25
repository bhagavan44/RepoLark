using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

// Amending in the window with Git itself, in a repository made for the test.
public sealed class AmendTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-amend-ui-");

    public AmendTests()
    {
        Git("init", "--quiet", "--initial-branch=main", "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            Git("config", key, value);
        Write("src/Sidebar.cs", "a\n");
        Commit("Create Orchard workspace");
        Write("src/Sidebar.cs", "a\nb\n");
        Commit("Widen the sidebar\n\nIt was too narrow.");
    }

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private string At(string path) => Path.Combine(_root.FullName, path);

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllText(At(path), text);
    }

    private void Commit(string message)
    {
        Git("add", "--all");
        Git("commit", "--quiet", "-m", message);
    }

    private void Hook(string name, string script)
    {
        Write(".git/hooks/" + name, "#!/bin/sh\n" + script + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(At(".git/hooks/" + name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private string Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root.FullName, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = At("empty.gitconfig");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.Trim();
    }

    private string Head => Git("rev-parse", "HEAD");
    private string Kept => Git("for-each-ref", "--format=%(objectname)", "refs/repolark");

    private async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(ThemePreference theme = ThemePreference.Light, double height = 860)
    {
        var window = new MainWindow(new GitReader(GitReader.Discover()!), settings: new SettingsStore { State = new() { Theme = theme } }) { Height = height };
        window.Show();
        await window.OpenAsync(new(_root.FullName));
        var workspace = window.ActiveView!.Workspace;
        workspace.Writer = new GitWriter(GitReader.Discover()!);
        await Until(() => !workspace.IsBusy);
        // Turns the buttons on, as the writer came after the first read.
        await RefreshAsync(window, workspace);
        return (window, workspace);
    }

    private static async Task RefreshAsync(MainWindow window, WorkspaceView workspace)
    {
        workspace.Reload();
        await Until(() => !workspace.IsBusy);
        window.UpdateLayout();
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    private static async Task Press(MainWindow window, Button button, Func<bool> done)
    {
        await Until(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => done() && !window.ActiveView!.Workspace.IsBusy);
        window.UpdateLayout();
    }

    private static Task TurnOnAsync(MainWindow window, WorkspaceView workspace) =>
        Press(window, workspace.LocalView.Amend, () => workspace.LocalView.Model.Amending);

    private static Task ReviewAsync(MainWindow window, WorkspaceView workspace) =>
        Press(window, workspace.LocalView.CommitButton, () => workspace.AmendReview.IsVisible);

    private static string[] Facts(WorkspaceView workspace) =>
        workspace.AmendReview.Facts.Items.Cast<RefFact>().Select(fact => fact.Automation).ToArray();

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task TheMessageIsEditedApartFromTheDraftThenReviewedAmendedAndUndone(ThemePreference theme)
    {
        var (old, parent) = (Head, Git("rev-parse", "HEAD~1"));
        Write("src/Tree.cs", "tree\n");
        Git("add", "--all");
        var staged = Git("write-tree");
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            var view = workspace.LocalView;
            view.CommitSubject.Text = "A draft";
            view.CommitDescription.Text = "Not done yet.";
            Assert.True(view.Amend.IsEnabled);
            Assert.False(view.AmendSubject.IsEffectivelyVisible);

            await TurnOnAsync(window, workspace);
            Assert.True(view.Amend.IsChecked);
            Assert.False(view.CommitSubject.IsEffectivelyVisible || view.CommitDescription.IsEffectivelyVisible);
            Assert.Equal(("Widen the sidebar", "It was too narrow."), (view.AmendSubject.Text, view.AmendDescription.Text));
            Assert.Equal($"Amending {old[..8]} Widen the sidebar", view.AmendNote.Text);
            Assert.Equal("55", view.Model.Left.ToString());
            Assert.False(view.CommitPushButton.IsEnabled);
            Assert.Equal("Review the amend…", view.Model.CommitText);
            // Something is staged, so the message may stay.
            view.AmendSubject.Text = "Widen the sidebar again";
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-amend-message");

            // Off and on again: the draft is back as it was, and so is the old message.
            await Press(window, view.Amend, () => !view.Model.Amending);
            Assert.False(view.Amend.IsChecked);
            Assert.Equal(("A draft", "Not done yet."), (view.CommitSubject.Text, view.CommitDescription.Text));
            await TurnOnAsync(window, workspace);
            Assert.Equal("Widen the sidebar", view.AmendSubject.Text);
            view.AmendSubject.Text = "Widen the sidebar again";

            await ReviewAsync(window, workspace);
            var review = workspace.AmendReview;
            Assert.Equal($"Amend {old[..8]}?", review.Title.Text);
            Assert.Equal([$"Replaces: {old} · Widen the sidebar", $"Parent: {parent}", "New title: Widen the sidebar again",
                "Staged on top: 1 file: src/Tree.cs", "On a remote: Not as of the last fetch"], Facts(workspace));
            Assert.Equal(["src/Sidebar.cs, Modified", "src/Tree.cs, Added"], review.Result.Files.Items.Cast<ComparedFile>().Select(file => file.Automation));
            Assert.False(review.Shared.IsVisible);
            Assert.True(review.Cancel.IsFocused);
            Assert.Equal(old, Head);
            WindowTests.Capture(window, $"{theme}-amend-review");

            await Press(window, review.Amend, () => workspace.Bar.IsVisible);
            Assert.False(review.IsVisible || view.Model.Amending);
            var made = Head;
            Assert.Equal((staged, parent), (Git("rev-parse", "HEAD^{tree}"), Git("rev-parse", "HEAD~1")));
            Assert.Equal("Widen the sidebar again\n\nIt was too narrow.", Git("log", "-1", "--format=%B"));
            Assert.Equal(old, Kept);
            Assert.Equal($"Amended {old[..8]}. It is now {made[..8]}. The old commit is under Recover lost commits, Kept by RepoLark.",
                workspace.BarText.Text);
            Assert.Equal("A draft", view.CommitSubject.Text);
            WindowTests.Capture(window, $"{theme}-amend-done");

            await Press(window, workspace.BarAction, () => view.Model.Amending);
            Assert.Equal((old, staged), (Head, Git("write-tree")));
            // The message that was written is there to go on with, and the draft is still apart.
            Assert.Equal("Widen the sidebar again", view.AmendSubject.Text);
            Assert.StartsWith("Amend undone.", workspace.BarText.Text);
            await Press(window, view.Amend, () => !view.Model.Amending);
            Assert.Equal(("A draft", "Not done yet."), (view.CommitSubject.Text, view.CommitDescription.Text));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light, 860)]
    [InlineData(ThemePreference.Dark, 860)]
    [InlineData(ThemePreference.Light, 480)]
    public async Task ASharedCommitIsAmendedOnlyOnceThatIsConfirmed(ThemePreference theme, double height)
    {
        var old = Head;
        Git("update-ref", "refs/remotes/origin/main", old);
        var (window, workspace) = await OpenAsync(theme, height);
        try
        {
            if (height < 860) window.Width = window.MinWidth;
            await TurnOnAsync(window, workspace);
            var view = workspace.LocalView;
            Assert.Equal("Edit the message or stage files", view.Model.CommitText);
            Assert.False(view.CommitButton.IsEnabled);
            view.AmendSubject.Text = "Widen it";
            await ReviewAsync(window, workspace);
            var review = workspace.AmendReview;
            Assert.Contains("Staged on top: Nothing. Only the message changes.", Facts(workspace));
            Assert.Contains("On a remote: On origin/main, as of the last fetch", Facts(workspace));
            Assert.True(review.Shared.IsEffectivelyVisible);
            Assert.StartsWith("origin/main already has this commit.", review.SharedText.Text);
            Assert.Contains("RepoLark does not force a push", review.SharedText.Text);
            Assert.False(review.Amend.IsEnabled);
            WindowTests.Capture(window, $"{theme}-amend-shared-{height}");
            var end = review.TranslatePoint(new(0, review.Bounds.Height), window)!.Value.Y;
            Assert.True(end <= window.Bounds.Height, $"The review ends at {end}");
            review.Confirm.IsChecked = true;
            Assert.True(review.Amend.IsEnabled);
            // Each review asks again.
            review.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(review.IsVisible);
            Assert.True(view.Model.Amending);
            await ReviewAsync(window, workspace);
            Assert.False(review.Amend.IsEnabled);
            review.Confirm.IsChecked = true;
            await Press(window, review.Amend, () => workspace.Bar.IsVisible);
            Assert.Equal((old, old), (Git("rev-parse", "origin/main"), Kept));
            Assert.NotEqual(old, Head);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(860)]
    [InlineData(480)]
    public async Task ARejectingHookKeepsTheMessageAndTheDraft(double height)
    {
        Git("update-ref", "refs/remotes/origin/main", "HEAD");
        Hook("commit-msg", "echo Name a ticket >&2\nexit 1");
        var old = Head;
        var (window, workspace) = await OpenAsync(height: height);
        try
        {
            if (height < 860) window.Width = window.MinWidth;
            var view = workspace.LocalView;
            view.CommitSubject.Text = "A draft";
            await TurnOnAsync(window, workspace);
            view.AmendSubject.Text = "Widen it";
            await ReviewAsync(window, workspace);
            var review = workspace.AmendReview;
            review.Confirm.IsChecked = true;
            await Press(window, review.Amend, () => review.Problem.IsVisible);
            WindowTests.Capture(window, $"amend-hook-{height}");
            // The answers stay on screen in the smallest window.
            var end = review.Buttons.TranslatePoint(new(0, review.Buttons.Bounds.Height), window)!.Value.Y;
            Assert.True(end <= window.StatusBar.TranslatePoint(default, window)!.Value.Y, $"The buttons end at {end}");
            Assert.Equal("Cannot amend. The commit is as it was, and your message is kept.", review.Problem.Text);
            Assert.Contains("Name a ticket", review.Problem.Detail);
            Assert.Equal((old, ""), (Head, Kept));
            Assert.Equal("Widen it", view.AmendSubject.Text);
            // It can be tried again from here.
            Assert.True(review.Amend.IsEffectivelyEnabled);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await Press(window, view.Amend, () => !view.Model.Amending);
            Assert.Equal("A draft", view.CommitSubject.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CancelingSaysThatTheCommitIsAsItWas()
    {
        Hook("commit-msg", "touch .git/waiting\nsleep 30");
        var old = Head;
        var (window, workspace) = await OpenAsync();
        try
        {
            await TurnOnAsync(window, workspace);
            workspace.LocalView.AmendSubject.Text = "Widen it";
            await ReviewAsync(window, workspace);
            workspace.AmendReview.Amend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => File.Exists(At(".git/waiting")));
            workspace.Cancel();
            await Until(() => !workspace.IsBusy && workspace.Message == "Amend canceled. The commit is as it was.");
            Assert.Equal((old, ""), (Head, Kept));
            Assert.Equal("Widen it", workspace.LocalView.AmendSubject.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AnUnknownOutcomeSaysWhereTheOldCommitIs()
    {
        // Another program moves the branch while the hook runs, so Git refuses to move it.
        Hook("commit-msg", "git update-ref refs/heads/main HEAD~1");
        var old = Head;
        var (window, workspace) = await OpenAsync();
        try
        {
            var view = workspace.LocalView;
            await TurnOnAsync(window, workspace);
            view.AmendSubject.Text = "Widen it";
            await ReviewAsync(window, workspace);
            await Press(window, workspace.AmendReview.Amend, () => workspace.Problem.IsVisible);
            Assert.StartsWith($"Whether {old[..8]} was amended is not known.", workspace.Problem.Text);
            Assert.Contains("Kept by RepoLark", workspace.Problem.Text);
            Assert.Equal(old, Kept);
            Assert.False(workspace.AmendReview.IsVisible);
            // The message stays to be read, but not for another commit.
            Assert.Equal("Widen it", view.AmendSubject.Text);
            Assert.StartsWith("The branch has changed since.", view.AmendNote.Text);
            Assert.False(view.CommitButton.IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task WhatChangesDuringTheReviewIsReviewedAgain()
    {
        var (window, workspace) = await OpenAsync();
        try
        {
            var view = workspace.LocalView;
            var review = workspace.AmendReview;
            await TurnOnAsync(window, workspace);
            view.AmendSubject.Text = "Widen it";
            await ReviewAsync(window, workspace);
            view.AmendSubject.Text = "Widen it more";
            Assert.False(review.Amend.IsVisible);
            await Press(window, review.Again, () => review.Amend.IsVisible);
            Assert.Contains("New title: Widen it more", Facts(workspace));

            Write("src/Tree.cs", "tree\n");
            Git("add", "--all");
            await RefreshAsync(window, workspace);
            Assert.StartsWith("The staged files changed.", review.Blocked.Text);
            await Press(window, review.Again, () => review.Amend.IsVisible);
            Assert.Contains("Staged on top: 1 file: src/Tree.cs", Facts(workspace));

            // Staged by another program, and not noticed yet.
            Write("src/Leaf.cs", "leaf\n");
            Git("add", "--all");
            var old = Head;
            review.Amend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !workspace.IsBusy && review.Problem.IsVisible);
            Assert.Contains("changed", review.Problem.Text);
            Assert.Equal((old, ""), (Head, Kept));

            Git("commit", "--quiet", "-m", "Elsewhere");
            await RefreshAsync(window, workspace);
            Assert.False(review.IsVisible);
            Assert.StartsWith("The branch has changed since.", view.AmendNote.Text);
            await Press(window, view.Amend, () => !view.Model.Amending);
            await TurnOnAsync(window, workspace);
            Assert.Equal("Elsewhere", view.AmendSubject.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AmendIsOffWithAReasonWhereItCannotBeDone()
    {
        Git("switch", "--quiet", "--orphan", "fresh");
        var (window, workspace) = await OpenAsync();
        try
        {
            var amend = workspace.LocalView.Amend;
            Assert.False(amend.IsEnabled);
            Assert.Equal("There is no commit to amend yet.", ToolTip.GetTip(amend));
            Assert.True(ToolTip.GetShowOnDisabled(amend));

            Git("switch", "--quiet", "main");
            Git("bisect", "start");
            await RefreshAsync(window, workspace);
            await Press(window, amend, () => workspace.LocalView.CommitProblem.IsVisible);
            Assert.Equal("Cannot amend. Finish the bisect first.", workspace.LocalView.CommitProblem.Text);
            Assert.False(amend.IsChecked);
            Assert.False(workspace.LocalView.Model.Amending);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(null, false, "The last push to origin was cut off, so it may have this commit.")]
    [InlineData("unknown", false, "Git could not tell whether a remote has this commit.")]
    [InlineData("none", true, null)]
    public void WhatMayBeOnARemoteNeedsTheSameConfirmation(string? remotes, bool enabled, string? warning)
    {
        var preview = new AmendPreview("refs/heads/main", new(new('a', 40), [], "Avery Chen", "2026-06-12", "Tidy"), "Tidy")
        {
            Remotes = remotes == "unknown" ? null : []
        };
        var review = new AmendReviewView();
        review.Open(preview, "Tidy up", "main", cut: remotes == null ? "origin" : null);
        Assert.Equal((enabled, !enabled), (review.Amend.IsEnabled, review.Shared.IsVisible));
        if (warning != null) Assert.StartsWith(warning, review.SharedText.Text);
        review.Confirm.IsChecked = true;
        Assert.True(review.Amend.IsEnabled);
    }

    [Fact]
    public async Task TheSavedDraftIsNeverTouchedAndAnUneditedMessageStaysToTheLetter()
    {
        var store = new Drafts();
        var model = new WorkingChangesViewModel { Titles = CommitTitles.Conventional };
        using var binding = new CommitDraftBinding(model, store, new(new("tree", "git", "git"), 1), () => { });
        var restoring = binding.RestoreAsync();
        const string message = "Not typed\nstill the title\n\n\nBody  \n";
        model.StartAmending(new(new('a', 40), [], "Avery Chen", "2026-06-12", "Not typed"), message);
        Assert.False(model.ShowType);
        // Read while amending, the saved draft goes where drafts go.
        store.Load.SetResult(new(Guid.NewGuid(), "saved", "draft", "fix"));
        await restoring;
        Assert.Equal(("Not typed", message), (model.AmendSummary, model.AmendMessage));
        model.AmendSummary = "Edited";
        // No type is put before it.
        Assert.StartsWith("Edited\n\nstill the title", model.AmendMessage);
        model.StopAmending();
        Assert.Equal(("saved", "draft", "fix"), (model.Summary, model.Description, model.CommitType));
        Assert.True(model.ShowType);
        Assert.Equal(0, store.Saves);
    }

    private sealed class Drafts : ICommitDraftStore
    {
        public TaskCompletionSource<CommitDraft?> Load { get; } = new();
        public int Saves { get; private set; }
        public Task<CommitDraft?> ReadDraftAsync(DraftKey key) => Load.Task;
        public Task SaveDraftAsync(DraftKey key, CommitDraft draft)
        {
            Saves++;
            return Task.CompletedTask;
        }
        public Task ClearDraftAsync(DraftKey key, Guid submitted) => throw new NotSupportedException();
        public Task MoveDraftAsync(RepositoryTarget from, DraftKey to) => throw new NotSupportedException();
        public Task ForgetDraftAsync(RepositoryTarget target) => throw new NotSupportedException();
    }
}
