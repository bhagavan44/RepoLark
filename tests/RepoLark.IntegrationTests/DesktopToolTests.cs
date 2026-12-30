using System.ComponentModel;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public class DesktopToolTests
{
    private sealed class Launcher : IProgramLauncher
    {
        public HashSet<string>? Present { get; set; }
        public HashSet<string> Broken { get; } = [];
        public string Editor { get; set; } = "org.gnome.TextEditor.desktop\n";
        public List<ProgramStart> Started { get; } = [];

        public string? Find(string program) => Present == null || Present.Contains(program) ? program : null;

        public void Start(ProgramStart start)
        {
            if (Broken.Contains(start.Program)) throw new Win32Exception();
            Started.Add(start);
        }

        public string Read(ProgramStart start)
        {
            Assert.Equal(["query", "default", "text/plain"], start.Arguments);
            return Editor;
        }
    }

    // Names a shell or an argument parser could take for something else. Windows allows all of these.
    public static TheoryData<string> Names => new()
    {
        "two words.txt", "naïve – ファイル.txt", "-rf", "--help", "a;b&c.txt", "$(touch x).txt", "it's `here`.txt",
        "comma,name.txt", "folder with space/-n", "%PATH%.txt"
    };

    private static (RepositoryFixture, Repository, Launcher, DesktopTools) Setup(DesktopPlatform platform = DesktopPlatform.MacOS)
    {
        var fixture = new RepositoryFixture();
        var launcher = new Launcher();
        return (fixture, new(fixture.Root), launcher, new(platform, launcher));
    }

    private static string Write(RepositoryFixture fixture, string name)
    {
        var path = Path.Combine(fixture.Root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    // The end of a full path. The start can differ where the temporary folder is behind a link.
    private static void EndsAt(RepositoryFixture fixture, string name, string actual)
    {
        Assert.True(Path.IsPathFullyQualified(actual));
        Assert.EndsWith(Path.Combine(Path.GetFileName(fixture.Root), name.Replace('/', Path.DirectorySeparatorChar)), actual);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task AnUnusualNameReachesTheProgramAsOneFullPath(string name)
    {
        var (fixture, repository, launcher, tools) = Setup();
        using var _ = fixture;
        Write(fixture, name);

        await tools.EditAsync(repository, name);
        Assert.Null(await tools.RevealAsync(repository, name));

        Assert.Equal(["-t", "-R"], launcher.Started.Select(start => start.Arguments[0]));
        Assert.All(launcher.Started, start =>
        {
            Assert.Equal("/usr/bin/open", start.Program);
            Assert.Equal(2, start.Arguments.Length);
            EndsAt(fixture, name, start.Arguments[1]);
            Assert.False(start.UseShell);
            Assert.Null(start.CommandLine);
            Assert.EndsWith(Path.GetFileName(fixture.Root), start.WorkingDirectory);
        });
    }

    [Fact]
    public async Task ADeletedPathShowsTheNearestFolderAndCannotBeEdited()
    {
        var (fixture, repository, launcher, tools) = Setup();
        using var _ = fixture;
        Directory.CreateDirectory(Path.Combine(fixture.Root, "src"));

        var note = await tools.RevealAsync(repository, "src/gone/deep.cs");
        Assert.Equal("src/gone/deep.cs is no longer on disk. Showing the nearest folder.", note);
        EndsAt(fixture, "src", Assert.Single(launcher.Started).Arguments[^1]);

        var error = await Assert.ThrowsAsync<IOException>(() => tools.EditAsync(repository, "src/gone/deep.cs"));
        Assert.Equal("src/gone/deep.cs is no longer on disk.", error.Message);
        error = await Assert.ThrowsAsync<IOException>(() => tools.EditAsync(repository, "src"));
        Assert.Contains("is a folder", error.Message);
        Assert.Single(launcher.Started);
    }

    [Fact]
    public async Task APathThatLeadsOutOfTheRepositoryIsRefused()
    {
        var (fixture, repository, launcher, tools) = Setup();
        using var _ = fixture;
        using var outside = new RepositoryFixture();
        File.WriteAllText(Path.Combine(outside.Root, "secret.txt"), "x");
        Directory.CreateDirectory(Path.Combine(outside.Root, "deep"));
        Write(fixture, "inside/real.txt");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(fixture.Root, "folder-out"), outside.Root);
            File.CreateSymbolicLink(Path.Combine(fixture.Root, "file-out"), Path.Combine(outside.Root, "secret.txt"));
            File.CreateSymbolicLink(Path.Combine(fixture.Root, "relative-out"),
                Path.Combine("..", Path.GetFileName(outside.Root), "secret.txt"));
            // A link whose target goes through another link, and one that uses ".." after a link.
            File.CreateSymbolicLink(Path.Combine(fixture.Root, "twice"), Path.Combine("folder-out", "secret.txt"));
            Directory.CreateSymbolicLink(Path.Combine(fixture.Root, "deep-out"), Path.Combine(outside.Root, "deep"));
            File.CreateSymbolicLink(Path.Combine(fixture.Root, "up"), Path.Combine("deep-out", "..", "secret.txt"));
            File.CreateSymbolicLink(Path.Combine(fixture.Root, "within"), Path.Combine("inside", "real.txt"));
            File.CreateSymbolicLink(Path.Combine(fixture.Root, "circle"), "circle");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This account cannot make symbolic links.");
        }

        foreach (var path in new[] { "file-out", "relative-out", "twice", "up", "folder-out", "folder-out/secret.txt",
                     "folder-out/gone.txt", "circle", "../x", "inside/../../x", "/etc/passwd" })
        {
            var edit = await Assert.ThrowsAsync<IOException>(() => tools.EditAsync(repository, path));
            var reveal = await Assert.ThrowsAsync<IOException>(() => tools.RevealAsync(repository, path));
            Assert.Equal(edit.Message, reveal.Message);
        }
        Assert.Empty(launcher.Started);

        // A link that stays inside is followed.
        await tools.EditAsync(repository, "within");
        EndsAt(fixture, "inside/real.txt", Assert.Single(launcher.Started).Arguments[^1]);
    }

    [Fact]
    public async Task NothingStartsForARepositoryThatMayNotBeUsed()
    {
        var (fixture, _, launcher, tools) = Setup();
        using var owned = fixture;
        Write(fixture, "a.txt");
        var repository = new Repository(fixture.Root) { Verify = () => throw new RepositoryRefusedException("Not trusted.") };

        await Assert.ThrowsAsync<RepositoryRefusedException>(() => tools.EditAsync(repository, "a.txt"));
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => tools.RevealAsync(repository, null));
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => tools.OpenTerminalAsync(repository));
        await Assert.ThrowsAsync<RepositoryRefusedException>(() => tools.OpenVsCodeAsync(repository));
        Assert.Empty(launcher.Started);
    }

    [Theory]
    [InlineData(DesktopPlatform.Windows, "No terminal was found. Looked for wt.exe, pwsh.exe, powershell.exe, cmd.exe.")]
    [InlineData(DesktopPlatform.MacOS, "No terminal was found. Looked for open.")]
    [InlineData(DesktopPlatform.Linux, "No terminal was found. Looked for xdg-terminal-exec, x-terminal-emulator, "
        + "gnome-terminal, kgx, ptyxis, konsole, xfce4-terminal, mate-terminal, lxterminal, alacritty, kitty, xterm.")]
    public async Task AnAbsentTerminalSaysWhatWasLookedFor(DesktopPlatform platform, string message)
    {
        var (fixture, repository, launcher, tools) = Setup(platform);
        using var _ = fixture;
        launcher.Present = [];
        Assert.Equal(message, (await Assert.ThrowsAsync<IOException>(() => tools.OpenTerminalAsync(repository))).Message);
    }

    [Fact]
    public async Task AbsentEditorsAndFileManagersAreNamedAndTheNextProgramIsTried()
    {
        var (fixture, repository, launcher, tools) = Setup(DesktopPlatform.Linux);
        using var _ = fixture;
        Write(fixture, "a.txt");
        async Task<string> Fails(Func<Task> action) => (await Assert.ThrowsAsync<IOException>(action)).Message;

        launcher.Present = [];
        Assert.Equal("No text editor was found. Looked for xdg-mime.", await Fails(() => tools.EditAsync(repository, "a.txt")));
        Assert.Equal("No file manager was found. Looked for xdg-open.", await Fails(() => tools.RevealAsync(repository, null)));
        launcher.Present = ["xdg-mime"];
        Assert.Equal("No text editor was found. Looked for gtk-launch.", await Fails(() => tools.EditAsync(repository, "a.txt")));
        launcher.Editor = "\n";
        Assert.StartsWith("No text editor was found. Set a default", await Fails(() => tools.EditAsync(repository, "a.txt")));

        // One that is missing or does not start gives way to the next.
        launcher.Present = ["gnome-terminal", "xterm"];
        launcher.Broken.Add("gnome-terminal");
        await tools.OpenTerminalAsync(repository);
        Assert.Equal("xterm", Assert.Single(launcher.Started).Program);
    }

    [Theory]
    [InlineData(DesktopPlatform.Windows, "Code.exe")]
    [InlineData(DesktopPlatform.MacOS, "/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code")]
    [InlineData(DesktopPlatform.Linux, "code")]
    public async Task VsCodeReceivesTheWorktreeAsOneArgument(DesktopPlatform platform, string program)
    {
        var (fixture, repository, launcher, tools) = Setup(platform);
        using var _ = fixture;
        await tools.OpenVsCodeAsync(repository);
        var start = Assert.Single(launcher.Started);
        Assert.Equal(program, start.Program);
        Assert.EndsWith(Path.GetFileName(fixture.Root), start.WorkingDirectory);
        Assert.Equal(start.WorkingDirectory, Assert.Single(start.Arguments));
        Assert.False(start.UseShell);
        Assert.Null(start.CommandLine);

        launcher.Present = [];
        var error = await Assert.ThrowsAsync<IOException>(() => tools.OpenVsCodeAsync(repository));
        Assert.Contains("VS Code", error.Message);
        Assert.Single(launcher.Started);
    }

    private const string Root = @"C:\work\my app";

    [Theory]
    [InlineData("-x; calc $(y).txt")]
    [InlineData("a,b & c.ps1")]
    public void WindowsCommandsKeepThePathWhole(string name)
    {
        var file = $@"{Root}\{name}";
        var edit = ToolCommands.For(DesktopPlatform.Windows, ToolAction.Edit, Root, file, true);
        Assert.Equal((file, "edit", true), (edit[0].Program, edit[0].Verb, edit[0].UseShell));
        Assert.Equal(("notepad.exe", file), (edit[1].Program, Assert.Single(edit[1].Arguments)));

        var reveal = Assert.Single(ToolCommands.For(DesktopPlatform.Windows, ToolAction.Reveal, Root, file, true));
        Assert.Equal(("explorer.exe", $"/select,\"{file}\""), (reveal.Program, reveal.CommandLine));
        var folder = Assert.Single(ToolCommands.For(DesktopPlatform.Windows, ToolAction.Reveal, Root, Root, false));
        Assert.Equal($"\"{Root}\"", folder.CommandLine);

        var terminals = ToolCommands.For(DesktopPlatform.Windows, ToolAction.Terminal, Root, Root, false);
        Assert.Equal(["-d", "."], terminals[0].Arguments);
        // No path is in any argument, so Windows Terminal finds no ";" to split at.
        Assert.All(terminals, start => Assert.DoesNotContain(start.Arguments, argument => argument.Contains(Root)));
        Assert.All(edit.Concat(terminals).Append(reveal), start => Assert.Equal(Root, start.WorkingDirectory));
    }

    [Theory]
    [InlineData("tool.exe")]
    [InlineData("tool.LNK")]
    [InlineData("tool.msi. ")]
    [InlineData("page.url")]
    public void WindowsOnlyShowsAProgramOrAShortcutAsText(string name)
    {
        var start = Assert.Single(ToolCommands.For(DesktopPlatform.Windows, ToolAction.Edit, Root, $@"{Root}\{name}", true));
        Assert.Equal(("notepad.exe", null, false), (start.Program, start.Verb, start.UseShell));
    }

    [Fact]
    public void WindowsRefusesAQuotationMarkThatWouldEndTheQuoting() => Assert.Throws<IOException>(() =>
        ToolCommands.For(DesktopPlatform.Windows, ToolAction.Reveal, Root, Root + "\\a\" /root,x", true));

    [Theory]
    [InlineData("run.command")]
    [InlineData("\"quoted\" $(x); -n.sh")]
    public void MacAndLinuxNeverHandAFileToTheDefaultHandler(string name)
    {
        const string root = "/home/u/my app";
        var file = $"{root}/{name}";

        ProgramStart One(DesktopPlatform platform, ToolAction action, string target, bool isFile) =>
            Assert.Single(ToolCommands.For(platform, action, root, target, isFile, "editor.desktop"));

        Assert.Equal(["-t", file], One(DesktopPlatform.MacOS, ToolAction.Edit, file, true).Arguments);
        Assert.Equal(["-R", file], One(DesktopPlatform.MacOS, ToolAction.Reveal, file, true).Arguments);
        Assert.Equal([root], One(DesktopPlatform.MacOS, ToolAction.Reveal, root, false).Arguments);
        // Opening this folder would start the application.
        Assert.Equal(["-R", root + "/Evil.app"], One(DesktopPlatform.MacOS, ToolAction.Reveal, root + "/Evil.app", false).Arguments);
        Assert.Equal(["-a", "Terminal", root], One(DesktopPlatform.MacOS, ToolAction.Terminal, root, false).Arguments);

        var edit = One(DesktopPlatform.Linux, ToolAction.Edit, file, true);
        Assert.Equal(("gtk-launch", "editor.desktop", file), (edit.Program, edit.Arguments[0], edit.Arguments[1]));
        var reveal = One(DesktopPlatform.Linux, ToolAction.Reveal, file, true);
        Assert.Equal(("xdg-open", root), (reveal.Program, Assert.Single(reveal.Arguments)));
        Assert.Equal([root], One(DesktopPlatform.Linux, ToolAction.Reveal, root, false).Arguments);

        var terminals = ToolCommands.For(DesktopPlatform.Linux, ToolAction.Terminal, root, root, false);
        Assert.Contains(terminals, start => start.Arguments.SequenceEqual(["--working-directory=" + root]));
        Assert.All(terminals, start => Assert.Equal((root, false, null), (start.WorkingDirectory, start.UseShell, start.CommandLine)));
    }

    [Fact]
    public void AProcessGetsAnArgumentListAndNoShell()
    {
        var info = ProgramLauncher.Prepare(new("tool", "a b", "$(x)", "\"q\"") { WorkingDirectory = "folder" });
        Assert.False(info.UseShellExecute);
        Assert.Equal(["a b", "$(x)", "\"q\""], info.ArgumentList);
        Assert.Equal(("", "folder"), (info.Arguments, info.WorkingDirectory));
    }

    [Fact]
    public void ARealProgramReceivesArgumentsAsTheyAre()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs /bin/echo.");
        var launcher = new ProgramLauncher();
        var output = launcher.Read(new("/bin/echo", "-x", "$(id); `id`", "a  b"));
        Assert.Equal("-x $(id); `id` a  b\n", output);
        Assert.Null(launcher.Find("repolark-no-such-tool"));
        Assert.Null(launcher.Find("/repolark/no/such/tool"));
    }
}
