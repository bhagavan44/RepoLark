using System.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// Checks where a path leads before any program is given it.
public sealed class DesktopTools(DesktopPlatform? platform = null, IProgramLauncher? launcher = null) : IDesktopTools
{
    private readonly DesktopPlatform _platform = platform ?? (OperatingSystem.IsWindows() ? DesktopPlatform.Windows
        : OperatingSystem.IsMacOS() ? DesktopPlatform.MacOS : DesktopPlatform.Linux);
    private readonly IProgramLauncher _launcher = launcher ?? new ProgramLauncher();

    public Task EditAsync(Repository trustedRoot, string path) => Task.Run(() =>
    {
        var (root, target) = Inside(trustedRoot, path);
        if (Directory.Exists(target)) throw new IOException($"{path} is a folder, so there is no file to edit.");
        if (!File.Exists(target)) throw new IOException($"{path} is no longer on disk.");
        string? editor = null;
        if (_platform == DesktopPlatform.Linux)
        {
            var query = new ProgramStart("xdg-mime", "query", "default", "text/plain") { WorkingDirectory = root };
            if (_launcher.Find(query.Program) is not { } program)
                throw new IOException("No text editor was found. Looked for xdg-mime.");
            try
            {
                editor = _launcher.Read(query with { Program = program }).Trim();
            }
            catch (Win32Exception)
            {
                throw new IOException("Cannot run xdg-mime to find the text editor.");
            }
            if (editor.Length == 0) throw new IOException("No text editor was found. Set a default for plain text.");
        }
        Start(ToolCommands.For(_platform, ToolAction.Edit, root, target, isFile: true, editor), "text editor");
    });

    public Task<string?> RevealAsync(Repository trustedRoot, string? path) => Task.Run(() =>
    {
        var (root, target) = Inside(trustedRoot, path);
        var isFile = File.Exists(target);
        string? note = null;
        if (!isFile && !Directory.Exists(target))
        {
            if (!Directory.Exists(root)) throw new IOException("The repository folder is no longer on disk.");
            while (!Directory.Exists(target)) target = Path.GetDirectoryName(target)!;
            note = $"{path} is no longer on disk. Showing the nearest folder.";
        }
        Start(ToolCommands.For(_platform, ToolAction.Reveal, root, target, isFile), "file manager");
        return note;
    });

    public Task OpenTerminalAsync(Repository trustedRoot) => OpenFolderAsync(trustedRoot, ToolAction.Terminal, "terminal");

    public Task OpenVsCodeAsync(Repository trustedRoot) => OpenFolderAsync(trustedRoot, ToolAction.VsCode, "VS Code installation");

    private Task OpenFolderAsync(Repository trustedRoot, ToolAction action, string kind) => Task.Run(() =>
    {
        var (root, _) = Inside(trustedRoot, null);
        if (!Directory.Exists(root)) throw new IOException("The repository folder is no longer on disk.");
        Start(ToolCommands.For(_platform, action, root, root, isFile: false), kind);
    });

    private void Start(IReadOnlyList<ProgramStart> starts, string kind)
    {
        foreach (var start in starts)
        {
            if (_launcher.Find(start.Program) is not { } program) continue;
            try
            {
                _launcher.Start(start with { Program = program });
                return;
            }
            catch (Win32Exception)
            {
                // The next one may work.
            }
        }
        // The file itself stands for what Windows would choose, so it is not named.
        var names = starts.Where(start => start.Verb == null).Select(start => Path.GetFileName(start.Program));
        throw new IOException($"No {kind} was found. Looked for {string.Join(", ", names)}.");
    }

    // The repository folder and the path in it, with every link followed. Refuses one that leads outside.
    private static (string Root, string Target) Inside(Repository repository, string? path)
    {
        repository.Verify?.Invoke();
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repository.RootPath));
        var root = Follow(Path.GetPathRoot(folder)!, folder[Path.GetPathRoot(folder)!.Length..]
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries));
        if (root == null) throw new IOException("Cannot follow the links to the repository folder.");
        if (string.IsNullOrEmpty(path)) return (root, root);
        var parts = path.TrimEnd('/').Split('/');
        if (parts.Any(part => part is "" or "." or ".." || OperatingSystem.IsWindows() && part.AsSpan().IndexOfAny('\\', ':') >= 0))
            throw new IOException($"{path} is not a path inside the repository.");
        var target = Follow(root, parts);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (target == null || !target.Equals(root, comparison)
            && !target.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, comparison))
            throw new IOException($"{path} leads outside the repository, so RepoLark did not open it.");
        return (root, target);
    }

    // Follows links one name at a time, as the system does, so that ".." in a link is taken from where the link
    // really is. What does not exist stays as written. Null when the links cannot be followed.
    private static string? Follow(string from, IEnumerable<string> names)
    {
        var current = from;
        var left = new Stack<string>(names.Reverse());
        var links = 0;
        try
        {
            while (left.TryPop(out var name))
            {
                if (name == ".") continue;
                if (name == "..")
                {
                    current = Path.GetDirectoryName(current) ?? current;
                    continue;
                }
                var next = Path.Combine(current, name);
                if (new FileInfo(next).LinkTarget is not { } link)
                {
                    current = next;
                    continue;
                }
                if (++links > 40) return null;
                var drive = Path.GetPathRoot(link)!;
                // Looking into a network share can send the user's sign-in to it.
                if (OperatingSystem.IsWindows() && drive.StartsWith(@"\\", StringComparison.Ordinal)
                    && !drive.Equals(Path.GetPathRoot(from), StringComparison.OrdinalIgnoreCase)) return null;
                if (drive.Length > 0) current = Path.GetFullPath(drive, current);
                foreach (var part in link[drive.Length..]
                             .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
                             .Reverse())
                    left.Push(part);
            }
            return current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
