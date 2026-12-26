using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;

namespace RepoLark.Desktop.Tests;

// What the window says about a workspace that cannot be opened, about a crash, and about a lock that one left.
public sealed class StartUpTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-startup-ui-");

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private string At(string path) => Path.Combine(_root.FullName, path);

    private void Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root.FullName, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = At("empty.gitconfig");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    private static string[] Shown(Control note) => note.GetVisualDescendants().OfType<TextBlock>()
        .Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)).Select(text => text.Text!).ToArray();

    [Fact]
    public async Task WhyTheWorkspaceCannotBeOpenedIsSaidAndTheFileStays()
    {
        var path = At("workspace.db");
        async Task<string> ProblemAsync()
        {
            var before = File.ReadAllBytes(path);
            var (store, problem) = await StartUp.OpenWorkspaceAsync(path);
            Assert.Null(store);
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Contains(path, problem);
            return problem!;
        }

        var (first, none) = await StartUp.OpenWorkspaceAsync(path);
        Assert.NotNull(first);
        Assert.Null(none);
        void Version(int version)
        {
            using var db = new SqliteConnection($"Data Source={path};Pooling=False");
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = $"PRAGMA user_version={version}";
            command.ExecuteNonQuery();
        }
        Version(99);
        Assert.Contains("Install that version again", await ProblemAsync());
        File.WriteAllText(path, "This is no database, and it is long enough for SQLite to see that at once. ".PadRight(200));
        Assert.Contains("is damaged. Close RepoLark, put a backup in its place", await ProblemAsync());

        File.Delete(path);
        Directory.CreateDirectory(path);
        Assert.Contains("Check access to the file", (await StartUp.OpenWorkspaceAsync(path)).Problem);
        // A file where the folder should be.
        File.WriteAllText(At("taken"), "");
        Assert.Contains("Check access to the file", (await StartUp.OpenWorkspaceAsync(At("taken/workspace.db"))).Problem);
    }

    [Fact]
    public void EveryProblemAndEveryOperationHasItsOwnWords()
    {
        var problems = Enum.GetValues<WorkspaceProblem>().Select(problem => StartUp.Describe(problem, "/data/workspace.db")).ToArray();
        Assert.Equal(problems.Length, problems.Distinct().Count());
        Assert.All(problems, problem => Assert.EndsWith("what you change here is lost when you close RepoLark.", problem));

        Assert.Null(StartUp.Interrupted([]));
        foreach (var kind in Enum.GetValues<OperationKind>())
        {
            var text = StartUp.Interrupted([kind, kind])!;
            Assert.StartsWith($"RepoLark closed before this finished: {OperationText.Title(kind)}. It may have taken effect, and RepoLark does not repeat it. ", text);
        }
        Assert.Contains("finished: Commit, Push. It", StartUp.Interrupted([OperationKind.Commit, OperationKind.Push]));
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task TheAppStartsWithoutItsWorkspaceAndTheReasonStaysUntilItIsDismissed(ThemePreference theme)
    {
        var path = At("workspace.db");
        File.WriteAllText(path, "damaged".PadRight(200));
        var (store, problem) = await StartUp.OpenWorkspaceAsync(path);
        var window = new MainWindow(store: store, settings: new SettingsStore { State = new() { Theme = theme } });
        window.Show();
        try
        {
            Assert.False(window.Notices.IsVisible);
            window.Notify(problem!);
            window.Notify(StartUp.Interrupted([OperationKind.Push])!);
            // What the status bar says about Git comes and goes, and this does not.
            await Until(() => window.StatusBar.VersionLabel.Text?.StartsWith("Git ", StringComparison.Ordinal) == true);
            window.UpdateLayout();
            Assert.True(window.Notice.IsEffectivelyVisible && window.Home.IsEffectivelyVisible);
            Assert.StartsWith(problem!, window.Notice.Text);
            Assert.Contains("closed before this finished: Push.", window.Notice.Text);
            WindowTests.Capture(window, $"{theme}-startup-notice");

            Assert.Equal("Dismiss message", AutomationProperties.GetName(window.DismissNotice));
            Assert.True(window.DismissNotice.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.False(window.Notices.IsVisible);
            // The next one does not bring the old ones back.
            window.Notify("Something else.");
            Assert.Equal("Something else.", window.Notice.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task ALeftoverLockIsExplainedAndNotRemoved(ThemePreference theme)
    {
        Git("init", "--quiet", "--initial-branch=main", "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"), ("commit.gpgSign", "false") })
            Git("config", key, value);
        File.WriteAllText(At("tree.txt"), "a\n");
        Git("add", "--", "tree.txt");
        Git("commit", "--quiet", "-m", "Plant");
        File.WriteAllText(At("tree.txt"), "b\n");
        Git("add", "--", "tree.txt");
        var window = new MainWindow(new GitReader(GitReader.Discover()!), settings: new SettingsStore { State = new() { Theme = theme } });
        window.Show();
        try
        {
            await window.OpenAsync(new(_root.FullName));
            var workspace = window.ActiveView!.Workspace;
            workspace.Writer = new GitWriter(GitReader.Discover()!);
            await Until(() => !workspace.IsBusy);
            workspace.Reload();
            await Until(() => !workspace.IsBusy);
            var view = workspace.LocalView;
            view.CommitSubject.Text = "Grow";
            var held = At(".git/index.lock");
            File.WriteAllText(held, "");
            await Until(() => view.CommitButton.IsEffectivelyEnabled);
            view.CommitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => view.CommitProblem.IsVisible && !workspace.IsBusy);
            window.UpdateLayout();
            Assert.Contains(ErrorNote.LockAdvice, Shown(view.CommitProblem));
            Assert.Contains("index.lock", view.CommitProblem.Detail);
            Assert.True(File.Exists(held));
            WindowTests.Capture(window, $"{theme}-leftover-lock");

            // Once the user has removed it, the same button works.
            File.Delete(held);
            view.CommitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => string.IsNullOrEmpty(view.CommitSubject.Text) && !workspace.IsBusy);
            Assert.False(view.CommitProblem.IsVisible);
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData("fatal: Unable to create '/a/.git/index.lock': File exists.", true)]
    [InlineData("error: cannot lock ref 'refs/heads/main': Unable to create '/a/.git/refs/heads/main.lock': File exists.", true)]
    [InlineData("error: could not lock config file .git/config: File exists", true)]
    [InlineData("error: could not lock config file .git/config: Permission denied", false)]
    [InlineData("fatal: Unable to create '/a/.git/index.lock': Permission denied", false)]
    [InlineData("error: cannot lock ref 'refs/heads/main': is at 1 but expected 2", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyALockFileThatIsThereGetsTheAdvice(string? detail, bool expected) => Assert.Equal(expected, ErrorNote.NamesLock(detail));
}
