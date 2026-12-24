using System.Text;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// Reads a repository from its files, for the trust prompt and to see where its folder leads. It never runs
// Git, and everything it reads is treated as hostile: sizes are limited, and a path that leads to a
// network share is not opened, because opening one can send the user's sign-in to it.
public static class RepositoryInspector
{
    private const int ConfigLimit = 512 * 1024;
    private const int HookLimit = 16 * 1024;
    private const int FileLimit = 30;

    private const string Bare = "This is a bare repository, with no files to edit. Open a working copy of it instead.";

    private const string NetworkPath = "Some settings point to a network location, which was not opened. There may be more hooks than are listed.";

    // The names Git runs as hooks.
    private static readonly string[] HookNames =
    [
        "applypatch-msg", "pre-applypatch", "post-applypatch", "pre-commit", "pre-merge-commit", "prepare-commit-msg",
        "commit-msg", "post-commit", "pre-rebase", "post-checkout", "post-merge", "pre-push", "pre-receive", "update",
        "proc-receive", "post-receive", "post-update", "reference-transaction", "push-to-checkout", "pre-auto-gc",
        "post-rewrite", "sendemail-validate", "fsmonitor-watchman", "post-index-change"
    ];

    public static TrustPreview Read(string folder) => Read(folder, GlobalFiles());

    public static bool IsBare(string folder) =>
        !RepositoryScanner.IsRepository(folder) && File.Exists(Path.Combine(folder, "HEAD"))
        && Directory.Exists(Path.Combine(folder, "objects")) && Directory.Exists(Path.Combine(folder, "refs"));

    // Where the folder's repository is now, with links followed. Null when there is none that can be followed.
    public static RepositoryTarget? Locate(string folder)
    {
        var root = RepositoryScanner.Resolve(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        if (Directories(new Reader(root), root) is not var (git, common)) return null;
        var resolved = RepositoryScanner.Resolve(git);
        if (!File.Exists(Path.Combine(resolved, "HEAD"))) return null;
        return new(root, resolved, common == git ? resolved : RepositoryScanner.Resolve(common));
    }

    // Throws when Git must not run in the folder: it is bare, or no longer leads where the user approved. A folder
    // that is gone passes, and the Git command reports it.
    public static void Require(string folder, RepositoryTarget? approved)
    {
        if (IsBare(folder)) throw new RepositoryRefusedException(Bare);
        if (approved != null && RepositoryScanner.IsRepository(folder) && Locate(folder) != approved)
            throw new RepositoryRefusedException(
                "This folder now leads to a different repository. Close this tab and open it again to review it.");
    }

    public static void CheckGitTarget(RepositoryTarget? approved, RepositoryTarget actual)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        bool Matches(string expected, string path) =>
            string.Equals(expected, RepositoryScanner.Resolve(path), comparison);
        if (approved == null || !Matches(approved.WorkTree, actual.WorkTree)
            || !Matches(approved.GitDirectory, actual.GitDirectory)
            || !Matches(approved.CommonDirectory, actual.CommonDirectory))
            throw new RepositoryRefusedException(
                "Git reports a different working tree or Git directory. Check the repository before trusting it again.");
    }

    // The folder that .git names, and the one that linked worktrees share.
    private static (string Git, string Common)? Directories(Reader reader, string root)
    {
        var dotGit = Path.Combine(root, ".git");
        var git = Directory.Exists(dotGit) ? dotGit : reader.Pointer(dotGit, "gitdir:", root);
        return git == null ? null : (git, reader.Pointer(Path.Combine(git, "commondir"), "", git) ?? git);
    }

    internal static TrustPreview Read(string folder, IReadOnlyList<string> globalFiles)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var reader = new Reader(root);
        if (Directories(reader, root) is not var (gitDir, common))
            return new(File.Exists(Path.Combine(root, ".git")), null, [], IsBare(root) ? Bare : reader.Unread);

        foreach (var file in globalFiles) reader.Config(file, own: false);
        reader.Config(Path.Combine(common, "config"), own: true);
        if (reader.WorktreeConfig) reader.Config(Path.Combine(gitDir, "config.worktree"), own: true);

        // A relative hooks path is taken from the top of the working tree.
        var directories = new List<string?>
        {
            reader.HooksPath is { Length: > 0 } chosen ? reader.Resolve(chosen, root) : Path.Combine(common, "hooks")
        };
        // A conditional include may or may not apply, so what it names is listed as well.
        directories.AddRange(reader.ConditionalHooks.Select(path => reader.Resolve(path, root)));
        var hooks = directories.OfType<string>().Distinct().SelectMany(reader.Hooks)
            .OrderBy(hook => hook.Name, StringComparer.Ordinal).ToArray();
        return new(true, reader.Remote(), hooks, reader.Unread);
    }

    // The user's own config files, which can name a hooks folder relative to the repository.
    private static string[] GlobalFiles()
    {
        if (Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL") is { Length: > 0 } only) return [only];
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var shared = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } set ? set : Path.Combine(home, ".config");
        return [Path.Combine(shared, "git", "config"), Path.Combine(home, ".gitconfig")];
    }

    private sealed class Reader(string root)
    {
        private readonly List<(string Name, string Url)> _remotes = [];
        private readonly List<(string Base, string Prefix)> _rewrites = [];
        private int _files;

        public string? HooksPath { get; private set; }
        public List<string> ConditionalHooks { get; } = [];
        public bool WorktreeConfig { get; private set; }
        public string? Unread { get; private set; }

        // The full path, or null when it must not be opened.
        public string? Resolve(string path, string from)
        {
            try
            {
                if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
                    path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
                var full = Path.GetFullPath(path, from);
                // On Windows a path starting with two separators is a network share or a device.
                if (OperatingSystem.IsWindows() && full.StartsWith(@"\\", StringComparison.Ordinal)
                    && !string.Equals(Path.GetPathRoot(full), Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase))
                {
                    Unread = NetworkPath;
                    return null;
                }
                return full;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                return null;
            }
        }

        // A file holding the path of a folder, such as the .git file of a worktree.
        public string? Pointer(string file, string prefix, string from)
        {
            if (Text(file, 4096) is not { } text || !text.StartsWith(prefix, StringComparison.Ordinal)) return null;
            var path = text[prefix.Length..].Trim();
            return path.Length == 0 ? null : Resolve(path, from);
        }

        // At most this much of a file. Null when it is missing or cannot be read.
        private string? Text(string path, int limit)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buffer = new byte[limit + 1];
                var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                var text = Encoding.UTF8.GetString(buffer, 0, Math.Min(length, limit)).TrimStart('\uFEFF');
                return length > limit ? text + "\n… (the rest is not shown)" : text;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                or ArgumentException or NotSupportedException)
            {
                Unread ??= "Some files could not be read. There may be more hooks than are listed.";
                return null;
            }
        }

        public void Config(string path, bool own, bool conditional = false)
        {
            if (_files++ >= FileLimit || Text(path, ConfigLimit) is not { } text) return;
            foreach (var (section, sub, key, value) in Entries(text))
            {
                if (value == null)
                {
                    if (section == "extensions" && key == "worktreeconfig" && own) WorktreeConfig = true;
                    continue;
                }
                if (section == "core" && sub == null && key == "hookspath")
                {
                    if (conditional) ConditionalHooks.Add(value);
                    else HooksPath = value;
                }
                else if (section == "extensions" && key == "worktreeconfig" && own)
                    WorktreeConfig = value.ToLowerInvariant() is "true" or "yes" or "on" or "1";
                else if (section == "remote" && sub != null && key == "url" && own) _remotes.Add((sub, value));
                else if (section == "url" && sub != null && key == "insteadof") _rewrites.Add((sub, value));
                else if (key == "path" && (section == "include" || section == "includeif")
                    && Resolve(value, Path.GetDirectoryName(path)!) is { } included)
                    Config(included, own, conditional || section == "includeif");
            }
        }

        // origin, or else the first remote, as Git would reach it.
        public string? Remote()
        {
            if (_remotes.Count == 0) return null;
            var url = _remotes.FirstOrDefault(r => r.Name == "origin").Url ?? _remotes[0].Url;
            var rewrite = _rewrites.Where(r => r.Prefix.Length > 0 && url.StartsWith(r.Prefix, StringComparison.Ordinal))
                .OrderByDescending(r => r.Prefix.Length).FirstOrDefault();
            if (rewrite.Base != null) url = rewrite.Base + url[rewrite.Prefix.Length..];
            var others = _remotes.Select(r => r.Name).Distinct().Count() - 1;
            return RemoteHost.Display(url) + (others == 0 ? "" : $" (and {others} more)");
        }

        public IEnumerable<Hook> Hooks(string directory)
        {
            foreach (var name in HookNames)
            {
                // Git for Windows also runs a program of the hook's name.
                foreach (var file in OperatingSystem.IsWindows() ? [name, name + ".exe"] : new[] { name })
                {
                    var path = Path.Combine(directory, file);
                    if (!File.Exists(path) || !Runs(path)) continue;
                    var text = Text(path, HookLimit) ?? "This file could not be read.";
                    yield return new(file, text.Contains('\0') ? "This is a program, not a script." : text);
                }
            }
        }

        // Elsewhere than Windows, Git runs only a hook that is marked executable.
        private static bool Runs(string path)
        {
            if (OperatingSystem.IsWindows()) return true;
            try
            {
                return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }
    }

    // The entries of a config file, read as Git reads them. Section and key are in lower case.
    private static List<(string Section, string? Sub, string Key, string? Value)> Entries(string text)
    {
        var entries = new List<(string, string?, string, string?)>();
        var section = "";
        string? sub = null;
        var at = 0;
        text = text.Replace("\r\n", "\n");

        char Peek() => at < text.Length ? text[at] : '\n';
        void SkipLine()
        {
            while (at < text.Length && text[at] != '\n') at++;
        }

        while (at < text.Length)
        {
            var c = text[at];
            if (char.IsWhiteSpace(c)) at++;
            else if (c is '#' or ';') SkipLine();
            else if (c == '[')
            {
                var start = ++at;
                while (Peek() is not (']' or ' ' or '\t' or '\n')) at++;
                section = text[start..at].ToLowerInvariant();
                sub = null;
                // The older form, [section.subsection].
                if (section.IndexOf('.') is var dot and > 0) (section, sub) = (section[..dot], section[(dot + 1)..]);
                while (Peek() is ' ' or '\t') at++;
                if (Peek() == '"')
                {
                    var name = new StringBuilder();
                    for (at++; Peek() is not ('"' or '\n'); at++)
                    {
                        if (Peek() == '\\') at++;
                        if (Peek() != '\n') name.Append(Peek());
                    }
                    sub = name.ToString();
                    if (Peek() == '"') at++;
                }
                // A key may follow the header on the same line.
                if (Peek() == ']') at++;
                else SkipLine();
            }
            else if (char.IsAsciiLetter(c))
            {
                var start = at;
                while (at < text.Length && (char.IsAsciiLetterOrDigit(text[at]) || text[at] == '-')) at++;
                var key = text[start..at].ToLowerInvariant();
                while (Peek() is ' ' or '\t') at++;
                if (Peek() != '=')
                {
                    entries.Add((section, sub, key, null));
                    SkipLine();
                    continue;
                }
                at++;
                var value = new StringBuilder();
                var spaces = new StringBuilder();
                var quoted = false;
                for (; Peek() != '\n'; at++)
                {
                    var next = text[at];
                    if (!quoted && next is '#' or ';') break;
                    if (!quoted && next is ' ' or '\t')
                    {
                        if (value.Length > 0) spaces.Append(next);
                        continue;
                    }
                    value.Append(spaces);
                    spaces.Clear();
                    if (next == '"') quoted = !quoted;
                    else if (next == '\\')
                    {
                        at++;
                        // A backslash at the end of a line carries the value on to the next.
                        if (Peek() != '\n') value.Append(Peek() switch { 'n' => '\n', 't' => '\t', 'b' => '\b', var other => other });
                    }
                    else value.Append(next);
                }
                SkipLine();
                entries.Add((section, sub, key, value.ToString()));
            }
            else SkipLine();
        }
        return entries;
    }
}
