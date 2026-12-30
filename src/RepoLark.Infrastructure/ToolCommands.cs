using RepoLark.Core;

namespace RepoLark.Infrastructure;

public enum DesktopPlatform { Windows, MacOS, Linux }

public enum ToolAction { Edit, Reveal, Terminal, VsCode }

// Which programs do an action on each platform. It touches neither the disk nor the environment, so every
// platform can be checked on any of them.
public static class ToolCommands
{
    // Windows runs these, or follows them elsewhere, so they are only ever shown as text.
    private static readonly string[] NeverShellOpened =
        [".exe", ".com", ".scr", ".msi", ".lnk", ".url", ".pif", ".hta", ".appref-ms"];

    // Target is a full path inside root, or root itself, with links followed. The programs are tried in order,
    // all in the repository folder. TextEditor is the desktop entry for plain text, which only Linux needs.
    public static IReadOnlyList<ProgramStart> For(DesktopPlatform platform, ToolAction action, string root,
        string target, bool isFile, string? textEditor = null)
    {
        var starts = (platform, action) switch
        {
            (DesktopPlatform.Windows, ToolAction.VsCode) => [new ProgramStart("Code.exe", root)],
            (DesktopPlatform.MacOS, ToolAction.VsCode) =>
            [
                new ProgramStart("/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code", root),
                new ProgramStart("code", root)
            ],
            (DesktopPlatform.Linux, ToolAction.VsCode) => [new ProgramStart("code", root)],
            (DesktopPlatform.Windows, ToolAction.Edit) => WindowsEdit(target),
            (DesktopPlatform.Windows, ToolAction.Reveal) => [WindowsReveal(target, isFile)],
            (DesktopPlatform.Windows, ToolAction.Terminal) =>
            [
                // Windows Terminal reads ";" in its arguments as another command, so it is given no path.
                new ProgramStart("wt.exe", "-d", "."),
                new ProgramStart("pwsh.exe") { UseShell = true },
                new ProgramStart("powershell.exe") { UseShell = true },
                new ProgramStart("cmd.exe") { UseShell = true }
            ],
            // -t is the default text editor.
            (DesktopPlatform.MacOS, ToolAction.Edit) => [new ProgramStart("/usr/bin/open", "-t", target)],
            (DesktopPlatform.MacOS, ToolAction.Reveal) =>
            [
                // A folder with an extension can be an application, which opening it would run.
                isFile || target[(target.LastIndexOf('/') + 1)..].Contains('.')
                    ? new ProgramStart("/usr/bin/open", "-R", target)
                    : new ProgramStart("/usr/bin/open", target)
            ],
            (DesktopPlatform.MacOS, ToolAction.Terminal) => [new ProgramStart("/usr/bin/open", "-a", "Terminal", target)],
            (_, ToolAction.Edit) => textEditor is { Length: > 0 }
                ? [new ProgramStart("gtk-launch", textEditor, target)]
                : Array.Empty<ProgramStart>(),
            // Only a folder is given to xdg-open, which would run some kinds of file.
            (_, ToolAction.Reveal) =>
                [new ProgramStart("xdg-open", isFile ? target[..Math.Max(1, target.LastIndexOf('/'))] : target)],
            _ => LinuxTerminals(target)
        };
        return starts.Select(start => start with { WorkingDirectory = root }).ToArray();
    }

    private static ProgramStart[] WindowsEdit(string file)
    {
        var notepad = new ProgramStart("notepad.exe", file);
        // Windows ignores dots and spaces at the end of a name.
        var name = file.TrimEnd('.', ' ');
        var dot = name.LastIndexOf('.');
        var extension = dot < 0 ? "" : name[dot..].ToLowerInvariant();
        return NeverShellOpened.Contains(extension) ? [notepad]
            // The "edit" action of the file's type. Most types have none.
            : [new ProgramStart(file) { UseShell = true, Verb = "edit" }, notepad];
    }

    private static ProgramStart WindowsReveal(string target, bool isFile)
    {
        // Explorer splits its arguments at commas unless the path is quoted. A Windows name has no quotes.
        if (target.Contains('"')) throw new IOException("Explorer cannot show a path with a quotation mark.");
        return new("explorer.exe") { CommandLine = isFile ? $"/select,\"{target}\"" : $"\"{target}\"" };
    }

    private static ProgramStart[] LinuxTerminals(string folder) =>
    [
        new("xdg-terminal-exec"), new("x-terminal-emulator"),
        new("gnome-terminal", $"--working-directory={folder}"), new("kgx"), new("ptyxis", "--new-window"),
        new("konsole", "--workdir", folder), new("xfce4-terminal", $"--working-directory={folder}"),
        new("mate-terminal", $"--working-directory={folder}"), new("lxterminal"), new("alacritty"),
        new("kitty"), new("xterm")
    ];
}
