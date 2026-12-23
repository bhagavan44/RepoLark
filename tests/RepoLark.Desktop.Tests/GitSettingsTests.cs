using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using RepoLark.Core;
using Xunit;
using Reader = RepoLark.Desktop.Tests.WindowTests.Reader;

namespace RepoLark.Desktop.Tests;

public class GitSettingsTests
{
    private static SettingsViewModel Open(MainWindow window, string section)
    {
        window.Shell.OpenSettings();
        var model = (SettingsViewModel)window.Settings.DataContext!;
        model.Section = model.Sections.Single(s => s.Name == section);
        window.UpdateLayout();
        return model;
    }

    private static T Named<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>()
        .Single(control => Avalonia.Automation.AutomationProperties.GetName(control) == name && control.IsEffectivelyVisible);

    private static IEnumerable<string> Labels(SettingsViewModel model) =>
        model.Groups.SelectMany(group => group.Rows).Select(row => row.Label);

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void IdentityAndSigningAreSavedWhenTheUserLeavesThem(int theme)
    {
        var config = new FakeGitConfig
        {
            Settings = new(new("Ada", "ada@example.invalid"), false,
                [new("C:/work", new("Ada", "work@example.invalid"), "gitdir/i:C:/work/", "work.config")])
        };
        var window = new MainWindow(new Reader(), settings: new SettingsStore { State = new() { Theme = (ThemePreference)theme } })
        {
            GitSettings = config, Width = 1100, Height = 900
        };
        window.Show();
        try
        {
            var model = Open(window, "Git");
            var name = Named<TextBox>(window.Settings, "Name");
            Assert.Equal("Ada", name.Text);
            Capture(window, $"{window.ActualThemeVariant.Key}-settings-git");

            // Leaving an untouched box writes nothing, and typing alone writes nothing.
            name.Focus();
            Named<TextBox>(window.Settings, "Email").Focus();
            name.Focus();
            name.Text = "Grace";
            Assert.Empty(config.Writes);
            Named<TextBox>(window.Settings, "Email").Focus();
            Assert.Equal(["identity Grace ada@example.invalid"], config.Writes);

            Named<ToggleButton>(window.Settings, "Sign commits").IsChecked = true;
            Assert.Equal("signing True", config.Writes[^1]);

            var remove = Named<Button>(window.Settings, "Remove, C:/work");
            remove.Command!.Execute(null);
            Assert.Equal("remove C:/work", config.Writes[^1]);
            Assert.DoesNotContain("C:/work", Labels(model));
            model.UndoCommand.Execute(null);
            Assert.Equal("restore C:/work", config.Writes[^1]);
            Assert.Contains("C:/work", Labels(model));

            // The form appears once a folder is chosen, and stays open if Git refuses.
            var form = model.Groups.SelectMany(group => group.Rows).OfType<IdentityFormRow>().Single();
            form.Pick = () => Task.FromResult<string?>("C:/play");
            form.ChooseCommand.Execute(null);
            Assert.True(form.IsOpen);
            (form.Name, form.Email) = ("Ada", "play@example.invalid");
            config.Error = new GitException("Git command failed.", "error: could not lock config file");
            form.AddCommand.Execute(null);
            Assert.True(form.IsOpen);
            Assert.StartsWith("Git could not change your settings. error: could not lock", model.Message);
            config.Error = null;
            form.AddCommand.Execute(null);
            Assert.False(form.IsOpen);
            Assert.Equal("folder C:/play play@example.invalid", config.Writes[^1]);
            Assert.Contains("C:/play", Labels(model));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AnUnreadableConfigSaysWhy()
    {
        var config = new FakeGitConfig { Error = new GitException("Git command failed.", "fatal: bad config line 1") };
        var window = new MainWindow(new Reader()) { GitSettings = config };
        window.Show();
        try
        {
            var model = Open(window, "Git");
            var row = model.Groups[0].Rows.Single();
            Assert.Equal(("Cannot read your Git settings", "fatal: bad config line 1"), (row.Label, row.Help));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnotherGitProgramIsCheckedBeforeItIsUsed()
    {
        var store = new SettingsStore();
        var window = new MainWindow(new Reader(), settings: store) { GitSettings = new FakeGitConfig() };
        window.Show();
        try
        {
            var model = Open(window, "Git");
            var program = Path.Combine(Path.GetTempPath(), "not-git.exe");
            model.PickGit = () => Task.FromResult<string?>(program);
            var choose = model.Groups.SelectMany(group => group.Rows).OfType<ActionRow>().Single(row => row.Button == "Choose another");
            await choose.Run.ExecuteAsync(null);
            Assert.Null(store.State.GitPath);
            Assert.Equal("That is not Git 2.25 or later. Nothing was changed.", model.Message);

            // A Git that cannot check for missing commits is said to be too old for it.
            model.GitProgram = () => ("git", "2.39.5");
            model.ShowGit();
            var old = model.Groups.SelectMany(group => group.Rows).OfType<ActionRow>().Single(row => row.Button == "Choose another");
            Assert.Equal("git\nOlder than Git 2.40, so Release flow does not check for missing commits.", old.Help);

            model.CheckGit = _ => Task.FromResult<string?>("2.50.0");
            await choose.Run.ExecuteAsync(null);
            Assert.Equal(program, store.State.GitPath);
            var detected = model.Groups.SelectMany(group => group.Rows).OfType<ActionRow>().Single(row => row.Button == "Use the detected one");
            await detected.Run.ExecuteAsync(null);
            Assert.Null(store.State.GitPath);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void HostsOfUnknownKindCanBeGivenAType()
    {
        static string Folder(string name) => Path.Combine(Path.GetTempPath(), "RepoLark-tests", name);
        var store = new Store
        {
            State = new() { Repositories = [new(Folder("Orchard"), false, default), new(Folder("Meadow"), false, default)] }
        };
        var settings = new SettingsStore();
        var window = new MainWindow(new Reader(), store, settings) { Width = 1100, Height = 800 };
        window.Show();
        try
        {
            foreach (var item in window.Shell.State.Repositories)
                item.Apply(new(new("main", "", []), "git.example.com", null));
            var model = Open(window, "Hosts");
            var row = model.Groups[0].Rows.OfType<HostRow>().Single();
            Assert.Equal(("git.example.com", "2 repositories", -1, false), (row.Label, row.Help, row.Selected, row.CanRemove));

            Named<ComboBox>(window.Settings, "Type of git.example.com").SelectedIndex = 1;
            Assert.Equal([new HostSetting("git.example.com", HostType.GitLab)], settings.State.Hosts);
            Assert.All(window.Shell.State.Repositories, item => Assert.Equal("GitLab", item.Remote));
            window.UpdateLayout();
            Capture(window, $"{window.ActualThemeVariant.Key}-settings-hosts");

            var add = model.Groups[0].Rows.OfType<AddHostRow>().Single();
            add.Address = "not a host";
            add.AddCommand.Execute(null);
            Assert.Equal("Enter a host address, such as git.example.com.", model.Message);
            Assert.Equal("not a host", add.Address);
            add.Address = "https://Code.Example.org/a/b";
            add.AddCommand.Execute(null);
            Assert.Equal(["git.example.com", "code.example.org"], settings.State.Hosts.Select(h => h.Address));
            window.UpdateLayout();

            Named<Button>(window.Settings, "Remove git.example.com").Command!.Execute(null);
            Assert.Equal(["code.example.org"], settings.State.Hosts.Select(h => h.Address));
            Assert.All(window.Shell.State.Repositories, item => Assert.Equal("git.example.com", item.Remote));
            model.UndoCommand.Execute(null);
            Assert.All(window.Shell.State.Repositories, item => Assert.Equal("GitLab", item.Remote));
        }
        finally
        {
            window.Close();
        }
    }

    private static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        using var bitmap = window.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        if (Environment.GetEnvironmentVariable("REPOLARK_SCREENSHOTS") is { } folder)
            bitmap.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private sealed class FakeGitConfig : IGitConfig
    {
        public GitSettings Settings { get; set; } = new(GitIdentity.None, false, []);
        public List<string> Writes { get; } = [];
        public Exception? Error { get; set; }

        private Task Write(string what, GitSettings after)
        {
            if (Error != null) return Task.FromException(Error);
            Writes.Add(what);
            Settings = after;
            return Task.CompletedTask;
        }

        public Task<GitSettings> ReadAsync(CancellationToken token) =>
            Error == null ? Task.FromResult(Settings) : Task.FromException<GitSettings>(Error);

        public Task SetIdentityAsync(GitIdentity identity, CancellationToken token) =>
            Write($"identity {identity.Name} {identity.Email}", Settings with { Identity = identity });

        public Task SetSigningAsync(bool sign, CancellationToken token) => Write($"signing {sign}", Settings with { SignCommits = sign });

        public Task SetFolderIdentityAsync(string folder, GitIdentity identity, CancellationToken token) =>
            Write($"folder {folder} {identity.Email}",
                Settings with { Folders = [.. Settings.Folders, new(folder, identity, folder, "file")] });

        public Task RemoveFolderIdentityAsync(FolderIdentity folder, CancellationToken token) =>
            Write($"remove {folder.Folder}", Settings with { Folders = Settings.Folders.Where(f => f != folder).ToArray() });

        public Task RestoreFolderIdentityAsync(FolderIdentity folder, CancellationToken token) =>
            Write($"restore {folder.Folder}", Settings with { Folders = [.. Settings.Folders, folder] });
    }
}
