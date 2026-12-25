using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Git;

namespace RepoLark.Desktop.Tests;

// Remotes changed in the window with Git itself, on a clone made for the test. Nothing leaves this computer.
public sealed class RemoteEditTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-remotes-");

    public RemoteEditTests()
    {
        foreach (var bare in new[] { Origin, Replacement })
            Git(_root.FullName, "init", "--quiet", "--bare", "--initial-branch=main", "--template=", bare);
        Git(_root.FullName, "init", "--quiet", "--initial-branch=main", "--template=", Local);
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"), ("commit.gpgSign", "false") })
            Git(Local, "config", key, value);
        Git(Local, "commit", "--quiet", "--allow-empty", "-m", "Start");
        Git(Local, "remote", "add", "origin", Origin);
        Git(Local, "push", "--quiet", "--set-upstream", "origin", "main");
        Git(Local, "push", "--quiet", Replacement, "main:from-replacement");
    }

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private string Local => Path.Combine(_root.FullName, "local");
    private string Origin => Path.Combine(_root.FullName, "origin.git");
    private string Replacement => Path.Combine(_root.FullName, "replacement.git");

    private string Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_root.FullName, "empty.gitconfig");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.Trim();
    }

    private string Config() => Git(Local, "config", "--local", "--list");

    private async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(ThemePreference theme = ThemePreference.Light,
        double width = 1200, double height = 800)
    {
        var window = new MainWindow(new GitReader(GitReader.Discover()!), new Store(), new SettingsStore { State = new() { Theme = theme } })
            { RemoteSync = new GitRemoteSync(GitReader.Discover()!), Width = width, Height = height };
        window.Show();
        await window.OpenAsync(new(Local));
        var workspace = window.ActiveView!.Workspace;
        workspace.Writer = new GitWriter(GitReader.Discover()!);
        workspace.Nav.SelectedIndex = 2;
        await Until(() => !workspace.IsBusy);
        // Turns the buttons on, as the writer came after the first read.
        workspace.Reload();
        await Until(() => !workspace.IsBusy);
        window.UpdateLayout();
        return (window, workspace);
    }

    internal static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    internal static async Task Press(MainWindow window, WorkspaceView workspace, Button button, Func<bool> done)
    {
        await Until(() => button.IsEffectivelyEnabled && button.IsEffectivelyVisible);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => done() && !workspace.IsBusy);
        window.UpdateLayout();
    }

    private static Button Named(WorkspaceView workspace, string name) => workspace.Branches.RemoteList.GetVisualDescendants()
        .OfType<Button>().Single(button => AutomationProperties.GetName(button) == name);

    internal static async Task Choose(MainWindow window, WorkspaceView workspace, string remote, string item)
    {
        await Until(() => !workspace.IsBusy);
        workspace.RemoteForm.Close();
        window.UpdateLayout();
        Named(workspace, $"More actions for {remote}").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var menu = workspace.Branches.RemoteList.RowMenu!;
        menu.Items.Cast<MenuItem>().Single(i => (string)i.Header! == item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        await Until(() => workspace.RemoteForm.IsVisible);
        window.UpdateLayout();
    }

    internal static RemoteRow[] Rows(WorkspaceView workspace) => workspace.Branches.RemoteList.Rows.Items.Cast<RemoteRow>().ToArray();

    private static string Fact(WorkspaceView workspace, string label) =>
        workspace.RemoteForm.Facts.Items.Cast<RefFact>().Single(fact => fact.Label == label).Value;

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ARemoteIsAddedWithTheKeyboardAndTakenBack(ThemePreference theme)
    {
        Git(Local, "remote", "set-url", "--push", "origin", Replacement);
        var before = Config();
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            var form = workspace.RemoteForm;
            var row = Assert.Single(Rows(workspace));
            Assert.Equal(("origin", true, true), (row.Name, row.Fetch.Contains("origin", StringComparison.Ordinal), row.Push.Contains("replacement", StringComparison.Ordinal)));
            WindowTests.Capture(window, $"{theme}-remotes");

            var add = workspace.Branches.RemoteList.Add;
            add.Focus(NavigationMethod.Tab);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.True(form.NameBox.IsFocused);
            Assert.False(form.Accept.IsEnabled);
            window.KeyTextInput("origin");
            Assert.Contains("already exists", form.NameProblem.Text);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(form.IsVisible);
            Assert.True(add.IsFocused);

            await Press(window, workspace, add, () => form.IsVisible);
            window.KeyTextInput("fork");
            form.AddressBox.Text = "https://me:s3cret@example.invalid/a.git";
            Assert.False(form.Accept.IsEnabled);
            Assert.True(form.AddressProblem.IsVisible);
            Assert.DoesNotContain("s3cret", form.AddressProblem.Text);
            window.UpdateLayout();
            WindowTests.Capture(window, $"{theme}-remote-add");
            form.AddressBox.Text = Replacement;
            Assert.Contains("Nothing is contacted", form.EffectText.Text);
            form.AddressBox.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Until(() => !form.IsVisible && !workspace.IsBusy);
            window.UpdateLayout();
            Assert.Equal("Added fork. Nothing was contacted.", workspace.BarText.Text);
            Assert.Equal(["fork", "origin"], Rows(workspace).Select(r => r.Name));
            Assert.Equal("Not fetched yet", Rows(workspace)[0].Note);
            Assert.False(File.Exists(Path.Combine(Local, ".git", "FETCH_HEAD")));
            // Fetching is the next step, and one of its own.
            Assert.True(Named(workspace, "Fetch fork").IsFocused);
            WindowTests.Capture(window, $"{theme}-remote-added");

            await Press(window, workspace, workspace.BarAction, () => Rows(workspace).Length == 1);
            Assert.Equal(before, Config());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARenameTakesTheFetchTimeAlongAndBack()
    {
        var (window, workspace) = await OpenAsync();
        try
        {
            var form = workspace.RemoteForm;
            await Press(window, workspace, Named(workspace, "Fetch origin"), () => Rows(workspace)[0].Note.Contains("Fetched", StringComparison.Ordinal));
            var before = Config();
            await Choose(window, workspace, "origin", "Rename…");
            Assert.Equal("origin", form.NameBox.Text);
            Assert.False(form.Accept.IsEnabled || form.NameProblem.IsVisible);
            Assert.StartsWith("1 branch remembered here moves with it: main", Fact(workspace, "Remote branches"));
            Assert.StartsWith("main keeps following it", Fact(workspace, "Local branches"));
            form.NameBox.Text = "upstream";
            await Press(window, workspace, form.Accept, () => !form.IsVisible);
            Assert.Equal("Renamed origin to upstream. Nothing was contacted.", workspace.BarText.Text);
            Assert.Contains("Fetched", Assert.Single(Rows(workspace)).Note);
            Assert.Equal("upstream/main", Git(Local, "rev-parse", "--abbrev-ref", "@{upstream}"));
            Assert.Equal("Up to date", workspace.SyncText.Text);
            await Press(window, workspace, workspace.BarAction, () => Rows(workspace)[0].Name == "origin");
            Assert.Contains("Fetched", Rows(workspace)[0].Note);
            Assert.Equal(before.Split('\n').Order(), Config().Split('\n').Order());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AChangedAddressForgetsTheFetchTimeAndTheNextFetchAsksTheNewPlace()
    {
        var (window, workspace) = await OpenAsync();
        try
        {
            var form = workspace.RemoteForm;
            await Press(window, workspace, Named(workspace, "Fetch origin"), () => Rows(workspace)[0].Note.Contains("Fetched", StringComparison.Ordinal));
            await Choose(window, workspace, "origin", "Change address…");
            Assert.Equal(Origin, form.AddressBox.Text);
            form.AddressBox.Text = Replacement;
            await Press(window, workspace, form.Accept, () => !form.IsVisible);
            Assert.EndsWith("Not fetched yet", Rows(workspace)[0].Note);
            // Another read does not take the time from the file of the last fetch either.
            await Press(window, workspace, workspace.Refresh, () => true);
            Assert.EndsWith("Not fetched yet", Rows(workspace)[0].Note);
            Assert.DoesNotContain("ago", workspace.FetchedText.Text ?? "");
            await Press(window, workspace, workspace.BarAction, () => Rows(workspace)[0].Note.Contains("Fetched", StringComparison.Ordinal));

            await Choose(window, workspace, "origin", "Change address…");
            form.AddressBox.Text = Replacement;
            await Press(window, workspace, form.Accept, () => !form.IsVisible);
            Assert.DoesNotContain("from-replacement", Git(Local, "for-each-ref"));
            await Press(window, workspace, Named(workspace, "Fetch origin"), () => Rows(workspace)[0].Note.Contains("Fetched", StringComparison.Ordinal));
            Assert.Contains("refs/remotes/origin/from-replacement", Git(Local, "for-each-ref"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ARemovalNamesWhatIsLostAndStartsOnCancel(ThemePreference theme)
    {
        var commit = Git(Local, "commit-tree", "HEAD^{tree}", "-p", "HEAD", "-m", "Only there");
        Git(Local, "update-ref", "refs/remotes/origin/experiment", commit);
        var small = theme == ThemePreference.Dark;
        var (window, workspace) = await OpenAsync(theme, small ? 800 : 1200, small ? 560 : 800);
        try
        {
            var form = workspace.RemoteForm;
            await Choose(window, workspace, "origin", "Remove…");
            Assert.True(form.Cancel.IsFocused);
            Assert.Equal("2 branches remembered here are deleted: experiment, main", Fact(workspace, "Remote branches"));
            Assert.Equal("main stays and loses its upstream.", Fact(workspace, "Local branches"));
            Assert.StartsWith("1 commit is on no other branch or tag here: see experiment.", form.Warning.Text);
            WindowTests.Capture(window, $"{theme}-remote-remove");
            // The warning is on screen in the smallest window too, without scrolling.
            Assert.DoesNotContain(form.Warning.GetVisualAncestors(), parent => parent == form.Scroller);
            Assert.True(form.Accept.TranslatePoint(new(0, form.Accept.Bounds.Height), window)!.Value.Y <= window.Bounds.Height);
            await Press(window, workspace, form.Cancel, () => !form.IsVisible);
            Assert.Equal("origin", Git(Local, "remote"));

            await Choose(window, workspace, "origin", "Remove…");
            await Press(window, workspace, form.Accept, () => !form.IsVisible);
            Assert.Equal("Removed origin from this repository. No longer following it: main.", workspace.BarText.Text);
            Assert.False(workspace.BarAction.IsVisible);
            Assert.Empty(Rows(workspace));
            Assert.Equal("", Git(Local, "remote"));
            Assert.DoesNotContain("refs/remotes", Git(Local, "for-each-ref"));
            Assert.True(workspace.Branches.RemoteList.Add.IsFocused);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AStoredSecretIsNowhereOnScreen()
    {
        Git(Local, "config", "remote.origin.url", "https://me:s3cret@example.invalid/a.git");
        var (window, workspace) = await OpenAsync();
        try
        {
            var form = workspace.RemoteForm;
            void Clean()
            {
                window.UpdateLayout();
                foreach (var control in window.GetVisualDescendants().OfType<Control>())
                {
                    var said = $"{(control as TextBlock)?.Text} {(control as TextBox)?.Text} {ToolTip.GetTip(control)} {AutomationProperties.GetName(control)}";
                    Assert.DoesNotContain("s3cret", said);
                }
            }
            Clean();
            foreach (var item in new[] { "Rename…", "Remove…", "Change address…" })
            {
                await Choose(window, workspace, "origin", item);
                Clean();
            }
            Assert.Equal("example.invalid/a", Fact(workspace, "Fetch address"));
            Assert.Equal("", form.AddressBox.Text ?? "");
            Assert.Contains("Enter a whole new one.", form.Warning.Text);
            Assert.False(form.Accept.IsEnabled);
            WindowTests.Capture(window, "remote-address-hidden");
            form.AddressBox.Text = Replacement;
            await Press(window, workspace, form.Accept, () => !form.IsVisible);
            // Going back would need the secret.
            Assert.False(workspace.BarAction.IsVisible);
            Clean();
            Assert.DoesNotContain("s3cret", Config());
            Assert.All(((ActivityViewModel)window.StatusBar.Activity.DataContext!).Finished, entry => Assert.DoesNotContain("s3cret", $"{entry.Title} {entry.State}"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EachAddressOfTwoIsChangedApartAndSeveralAreLeftAlone()
    {
        Git(Local, "remote", "set-url", "--push", "origin", Replacement);
        var (window, workspace) = await OpenAsync();
        try
        {
            var form = workspace.RemoteForm;
            await Choose(window, workspace, "origin", "Change address…");
            Assert.True(form.Sides.IsVisible);
            form.PushSide.IsChecked = true;
            Assert.Equal(Replacement, form.AddressBox.Text);
            form.AddressBox.Text = "git@example.invalid:me/a.git";
            WindowTests.Capture(window, "remote-address-push");
            await Press(window, workspace, form.Accept, () => !form.IsVisible);
            Assert.Equal("Changed the push address of origin. Nothing was contacted.", workspace.BarText.Text);
            Assert.Equal((Origin, "git@example.invalid:me/a.git"), (Git(Local, "config", "remote.origin.url"), Git(Local, "config", "remote.origin.pushurl")));

            Git(Local, "remote", "set-url", "--add", "--push", "origin", Replacement);
            await Choose(window, workspace, "origin", "Change address…");
            form.PushSide.IsChecked = true;
            Assert.Contains("2 push addresses", form.Blocked.Text);
            Assert.False(form.AddressBox.IsVisible || form.Accept.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WhatChangedElsewhereIsNotOverwritten()
    {
        var (window, workspace) = await OpenAsync();
        try
        {
            var form = workspace.RemoteForm;
            await Choose(window, workspace, "origin", "Remove…");
            Git(Local, "remote", "set-url", "origin", Replacement);
            await Press(window, workspace, form.Accept, () => form.Problem.IsVisible);
            Assert.True(form.IsVisible);
            Assert.Equal(Replacement, Git(Local, "config", "remote.origin.url"));
            Assert.Contains("refs/remotes/origin/main", Git(Local, "for-each-ref"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EveryTabOfTheRepositoryShowsTheNewName()
    {
        var linked = Path.Combine(_root.FullName, "linked");
        Git(Local, "worktree", "add", "--quiet", "-b", "side", linked);
        Git(linked, "branch", "--quiet", "--set-upstream-to=origin/main");
        var (window, workspace) = await OpenAsync();
        try
        {
            await window.OpenAsync(new(linked));
            var sibling = window.ActiveView!.Workspace;
            await Until(() => !sibling.IsBusy);
            window.OpenFolder(Local);
            await Choose(window, workspace, "origin", "Rename…");
            workspace.RemoteForm.NameBox.Text = "upstream";
            await Press(window, workspace, workspace.RemoteForm.Accept, () => !workspace.RemoteForm.IsVisible);
            window.OpenFolder(linked);
            await Until(() => !sibling.IsBusy && Rows(sibling) is [{ Name: "upstream" }]);
        }
        finally
        {
            window.Close();
        }
    }
}
