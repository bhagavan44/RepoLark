using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Reads and writes user.name, user.email, commit.gpgsign and includeIf "gitdir:" rules in the
// global config. Nothing else in the file is changed.
public sealed class GitConfig : IGitConfig
{
    private const string OwnFile = ".gitconfig-repolark-";
    private readonly string? _globalFile;

    public GitConfig(string executable) => Executable = executable;

    // For tests, which must never touch the user's own config.
    internal GitConfig(string executable, string globalFile) : this(executable) => _globalFile = globalFile;

    public string Executable { get; set; }

    private static bool IgnoresCase => !OperatingSystem.IsLinux();

    private string GlobalFile => _globalFile
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gitconfig");

    public async Task<GitSettings> ReadAsync(CancellationToken token)
    {
        var entries = await ListAsync(token, "--global", "--includes");
        string Last(string key) => entries.LastOrDefault(e => e.Key == key).Value ?? "";
        // A key written without a value means true.
        var sign = entries.LastOrDefault(e => e.Key == "commit.gpgsign");
        var folders = new List<FolderIdentity>();
        foreach (var (key, value) in await ListAsync(token, "--global"))
        {
            if (value == null || Condition(key) is not { } condition) continue;
            var included = await ListAsync(token, "--file", Resolve(value));
            var identity = new GitIdentity(
                included.LastOrDefault(e => e.Key == "user.name").Value ?? "",
                included.LastOrDefault(e => e.Key == "user.email").Value ?? "");
            // An include that sets neither is not an identity, and is none of RepoLark's business.
            if (identity != GitIdentity.None) folders.Add(new(Folder(condition), identity, condition, value));
        }
        return new(new(Last("user.name"), Last("user.email")),
            sign.Key != null && (sign.Value == null || sign.Value.ToLowerInvariant() is "true" or "yes" or "on" or "1"), folders);
    }

    public async Task SetIdentityAsync(GitIdentity identity, CancellationToken token)
    {
        await SetAsync("user.name", identity.Name, token);
        await SetAsync("user.email", identity.Email, token);
        await KeepFoldersLastAsync(token);
    }

    public Task SetSigningAsync(bool sign, CancellationToken token) => SetAsync("commit.gpgsign", sign ? "true" : "false", token);

    public async Task SetFolderIdentityAsync(string folder, GitIdentity identity, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(folder)) throw new InvalidDataException("Choose a folder.");
        if (identity.Name.Length == 0 && identity.Email.Length == 0) throw new InvalidDataException("Enter a name or an email.");
        var condition = ConditionFor(folder);
        var existing = (await ReadAsync(token)).Folders.LastOrDefault(f =>
            string.Equals(f.Condition, condition, IgnoresCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            && Path.GetFileName(f.IncludePath).StartsWith(OwnFile, StringComparison.Ordinal));
        var file = existing?.IncludePath ?? Path.Combine(Path.GetDirectoryName(GlobalFile)!,
            OwnFile + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(condition)))[..12]).Replace('\\', '/');
        await SetAsync("user.name", identity.Name, token, "--file", Resolve(file));
        await SetAsync("user.email", identity.Email, token, "--file", Resolve(file));
        if (existing == null) await AddAsync(condition, file, token);
    }

    public async Task RemoveFolderIdentityAsync(FolderIdentity folder, CancellationToken token)
    {
        var key = Key(folder.Condition);
        var values = (await ListAsync(token, "--global")).Count(e => e.Key == key);
        // Another file included under the same condition has to stay. Matching the value needs Git 2.30.
        if (values > 1) await RunAsync(token, "config", "--global", "--fixed-value", "--unset-all", "--", key, folder.IncludePath);
        else if (values == 1) await RunAsync(token, "config", "--global", "--unset-all", "--", key);
    }

    public async Task RestoreFolderIdentityAsync(FolderIdentity folder, CancellationToken token) =>
        await AddAsync(folder.Condition, folder.IncludePath, token);

    private Task AddAsync(string condition, string file, CancellationToken token) =>
        RunAsync(token, "config", "--global", "--add", "--", Key(condition), file);

    // Git applies the config from top to bottom. A name or email written below a folder rule would
    // win over it, so such rules are moved back under.
    private async Task KeepFoldersLastAsync(CancellationToken token)
    {
        var entries = await ListAsync(token, "--global");
        var lastIdentity = entries.FindLastIndex(e => e.Key is "user.name" or "user.email");
        foreach (var folder in (await ReadAsync(token)).Folders)
        {
            var index = entries.FindIndex(e => e.Key == Key(folder.Condition) && e.Value == folder.IncludePath);
            if (index < 0 || index > lastIdentity) continue;
            await RemoveFolderIdentityAsync(folder, token);
            await RestoreFolderIdentityAsync(folder, token);
        }
    }

    private static string Key(string condition) => $"includeif.{condition}.path";

    // The condition of an includeIf rule that matches by folder, or null for any other key.
    private static string? Condition(string key)
    {
        if (!key.StartsWith("includeif.", StringComparison.Ordinal) || !key.EndsWith(".path", StringComparison.Ordinal)) return null;
        var condition = key[10..^5];
        return condition.StartsWith("gitdir:", StringComparison.Ordinal) || condition.StartsWith("gitdir/i:", StringComparison.Ordinal)
            ? condition : null;
    }

    // A trailing slash makes the rule cover everything inside. Characters Git reads as patterns are escaped.
    private static string ConditionFor(string folder)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Replace('\\', '/').TrimEnd('/');
        if (OperatingSystem.IsMacOS())
        {
            if (path == "/var") path = "/private/var";
            else if (path.StartsWith("/var/", StringComparison.Ordinal)) path = "/private" + path;
            else if (path == "/tmp") path = "/private/tmp";
            else if (path.StartsWith("/tmp/", StringComparison.Ordinal)) path = "/private" + path;
        }
        var escaped = new StringBuilder(IgnoresCase ? "gitdir/i:" : "gitdir:");
        foreach (var character in path)
        {
            if (character is '*' or '?' or '[' or '\\') escaped.Append('\\');
            escaped.Append(character);
        }
        return escaped.Append('/').ToString();
    }

    private static string Folder(string condition)
    {
        var pattern = condition[(condition.IndexOf(':') + 1)..];
        var folder = System.Text.RegularExpressions.Regex.Replace(pattern, @"\\(.)", "$1").TrimEnd('/');
        if (OperatingSystem.IsMacOS())
        {
            if (folder == "/private/var") folder = "/var";
            else if (folder.StartsWith("/private/var/", StringComparison.Ordinal)) folder = folder["/private".Length..];
            else if (folder == "/private/tmp") folder = "/tmp";
            else if (folder.StartsWith("/private/tmp/", StringComparison.Ordinal)) folder = folder["/private".Length..];
        }
        return folder;
    }

    // Git takes a relative include path from the folder of the file naming it, and ~ from the home folder.
    private string Resolve(string path) => path.StartsWith("~/", StringComparison.Ordinal)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
        : Path.GetFullPath(path, Path.GetDirectoryName(GlobalFile)!);

    // Sets one value, or removes the key when the value is empty.
    private async Task SetAsync(string key, string value, CancellationToken token, params string[] where)
    {
        if (where.Length == 0) where = ["--global"];
        if (value.Length > 0) await RunAsync(token, ["config", .. where, "--replace-all", "--", key, value]);
        // Exit code 5 says there was nothing to remove.
        else await RunAsync(token, ["config", .. where, "--unset-all", "--", key], 5);
    }

    // A config file that does not exist holds nothing.
    private async Task<List<(string Key, string? Value)>> ListAsync(CancellationToken token, params string[] where)
    {
        var file = where is ["--file", var named] ? named : _globalFile;
        if (file != null && !File.Exists(file)) return [];
        string output;
        try
        {
            output = await RunAsync(token, ["config", .. where, "-z", "--list"]);
        }
        // Without a global config at all, Git reports the missing file as a failure.
        catch (GitException ex) when (ex.Detail?.Contains("No such file", StringComparison.Ordinal) == true)
        {
            return [];
        }
        // Each entry is the key, a line break and the value, ended by a zero byte.
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.IndexOf('\n') is var at and >= 0 ? (entry[..at], (string?)entry[(at + 1)..]) : (entry, null))
            .ToList();
    }

    private Task<string> RunAsync(CancellationToken token, params string[] arguments) => RunAsync(token, arguments, 0);

    private Task<string> RunAsync(CancellationToken token, string[] arguments, int alsoAllowed) =>
        Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable))
                throw new FileNotFoundException("Git executable unavailable.");
            // Run beside Git itself, which is never inside a repository whose config could apply.
            var start = GitProcess.Prepare(Executable, Path.GetDirectoryName(Executable)!, arguments);
            start.StandardOutputEncoding = Encoding.UTF8;
            if (_globalFile != null)
            {
                start.Environment["GIT_CONFIG_GLOBAL"] = _globalFile;
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            }
            using var process = Process.Start(start) ?? throw new IOException("Cannot start Git.");
            process.StandardInput.Close();
            using var registration = token.Register(() => GitProcess.Stop(process));
            var errors = GitMessage.ReadAsync(process.StandardError.BaseStream);
            var output = await process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            await process.WaitForExitAsync(CancellationToken.None);
            var detail = await errors;
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 && process.ExitCode != alsoAllowed) throw new GitException("Git command failed.", detail);
            return output;
        }, token);
}
