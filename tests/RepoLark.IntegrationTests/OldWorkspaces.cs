using System.Text.Json;
using Microsoft.Data.Sqlite;
using RepoLark.Core;

namespace RepoLark.IntegrationTests;

// Workspaces as each earlier RepoLark saved them, from its own literal text. The data is made up.
internal static class OldWorkspaces
{
    // The first version of the database, in commit 51124e9. No release had this one or the next: they were steps on the
    // way to version 3, which that commit writes, and it upgrades from both.
    private const string Version1 = """
        CREATE TABLE worktrees(position INTEGER PRIMARY KEY, path TEXT UNIQUE NOT NULL,
            pinned INTEGER NOT NULL, last_used TEXT NOT NULL, from_folder INTEGER NOT NULL,
            root TEXT, git_dir TEXT, common_dir TEXT);
        CREATE TABLE paths(kind TEXT, position INTEGER, path TEXT NOT NULL, PRIMARY KEY(kind,position));
        CREATE TABLE preferences(id INTEGER PRIMARY KEY CHECK(id=1), value TEXT NOT NULL);
        CREATE TABLE summaries(path TEXT PRIMARY KEY, checked_at INTEGER NOT NULL);
        PRAGMA user_version=1;
        """;

    // 51124e9.
    private const string Version2 = """
        CREATE TABLE drafts(root TEXT, git_dir TEXT, common_dir TEXT, created INTEGER,
            revision TEXT NOT NULL, summary TEXT, description TEXT, kind TEXT NOT NULL,
            PRIMARY KEY(root,git_dir,common_dir,created));
        PRAGMA user_version=2;
        """;

    // 51124e9, released in 1.4.0.
    private const string Version3 = "ALTER TABLE worktrees ADD COLUMN grp TEXT; PRAGMA user_version=3;";

    // 1f00472.
    private const string Version4 = """
        CREATE TABLE IF NOT EXISTS fetches(common_dir TEXT, created INTEGER, remote TEXT, fetched_at INTEGER NOT NULL,
            PRIMARY KEY(common_dir,created,remote));
        PRAGMA user_version=4;
        """;

    private const string Version5 = "ALTER TABLE worktrees ADD COLUMN display_name TEXT; PRAGMA user_version=5;";

    public const int Current = 5;

    // More than fits in SQLite's smallest cache.
    private const int Others = 40;

    public static readonly CommitDraft Draft = new(Guid.Parse("7f0c2f1e-52c4-4b1e-9f0a-0d4c5e6f7a8b"), "Keep me", "Every line\nof it", "feat");
    public static readonly string[] Remotes = ["fork", "origin"];
    private static readonly DateTimeOffset Used = new(2025, 9, 1, 12, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly DateTimeOffset Checked = DateTimeOffset.FromUnixTimeSeconds(1_756_700_000);

    public static readonly AppSettings Settings = new()
    {
        Theme = ThemePreference.Dark, FilesAsTree = true, SidebarCollapsed = true, Startup = StartupView.AllRepositories,
        InterfaceSize = AppSettings.InterfaceSizes[^1], CodeTextSize = AppSettings.CodeTextSizes[^1], TabWidth = 2, WrapLines = false,
        ShowSpaces = true, HideSpacingChanges = true, KeepDiscardedDays = 30, AskBeforeDiscarding = true,
        CommitTitles = CommitTitles.Conventional, Hosts = new([new("git.example.invalid", HostType.GitLab)]),
        WhenDiverged = PullChoice.Rebase, AskToReplaceCommits = true, PruneOnFetch = false
    };

    // The names and the form that 51124e9 wrote.
    private static readonly string Preferences = $$"""
        {"Theme":"Dark","FilesAsTree":true,"SidebarCollapsed":true,"Startup":"AllRepositories",
        "InterfaceSize":{{Settings.InterfaceSize}},"CodeTextSize":{{Settings.CodeTextSize}},"TabWidth":2,"WrapLines":false,"ShowSpaces":true,
        "HideSpacingChanges":true,"PruneOnFetch":false,"WhenDiverged":"Rebase","KeepDiscardedDays":30,"AskBeforeDiscarding":true,
        "CommitTitles":"Conventional","Hosts":[{"Address":"git.example.invalid","Type":"GitLab"}],"AskToReplaceCommits":true,
        "Workflows":[],"NotNeeded":[],"GitPath":null,"CloneFolder":null}
        """;

    // What each version is to be read as. trusted is a repository on disk, and the rest are only names.
    public static WorkspaceState State(int version, string folder, RepositoryTarget trusted) => new()
    {
        Repositories =
        [
            new(trusted.WorkTree, true, Used, Target: trusted, Group: version >= 3 ? "Work" : null, CheckedAt: version > 0 ? Checked : null),
            new(Path.Combine(folder, "within"), false, Used, true),
            .. Enumerable.Range(0, Others).Select(i => new SavedRepository(Path.Combine(folder, $"other-{i}-{new string('x', 60)}"), false, Used))
        ],
        OpenTabs = [Path.Combine(folder, "within"), trusted.WorkTree], ActiveTab = trusted.WorkTree,
        Folders = [folder], Excluded = [Path.Combine(folder, "not this one")]
    };

    public static DraftKey Key(RepositoryTarget trusted) => new(trusted, 7);

    // Version 0 is the two files from before there was a database.
    public static void Write(int version, string folder, RepositoryTarget trusted)
    {
        if (version == 0) Files(folder, trusted);
        else Database(version, Path.Combine(folder, "workspace.db"), State(version, folder, trusted), trusted);
    }

    // workspace.json as of 1408322, beside settings.json, which 8c23175 split from it.
    private static void Files(string folder, RepositoryTarget trusted)
    {
        static string Text(string value) => JsonSerializer.Serialize(value);
        static string List(IEnumerable<string> items) => $"[{string.Join(", ", items)}]";
        var state = State(0, folder, trusted);
        var target = $$"""{ "WorkTree": {{Text(trusted.WorkTree)}}, "GitDirectory": {{Text(trusted.GitDirectory)}}, "CommonDirectory": {{Text(trusted.CommonDirectory)}} }""";
        var repositories = state.Repositories.Select(r =>
            $$"""{ "Path": {{Text(r.Path)}}, "Pinned": {{(r.Pinned ? "true" : "false")}}, "LastUsed": "2025-09-01T12:00:00+05:30", "FromFolder": {{(r.FromFolder ? "true" : "false")}}, "Target": {{(r.Target == null ? "null" : target)}} }""");
        File.WriteAllText(Path.Combine(folder, "workspace.json"), $$"""
            {
              "Repositories": {{List(repositories)}},
              "OpenTabs": {{List(state.OpenTabs.Select(Text))}},
              "ActiveTab": {{Text(state.ActiveTab!)}},
              "Folders": {{List(state.Folders.Select(Text))}},
              "Excluded": {{List(state.Excluded.Select(Text))}}
            }
            """);
        File.WriteAllText(Path.Combine(folder, "settings.json"), Preferences);
    }

    private static void Database(int version, string path, WorkspaceState state, RepositoryTarget trusted)
    {
        using var db = Open(path);
        using var transaction = db.BeginTransaction();
        void Run(string sql, params object?[] values)
        {
            using var command = db.CreateCommand();
            (command.Transaction, command.CommandText) = (transaction, sql);
            for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + i, values[i] ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
        foreach (var step in new[] { Version1, Version2, Version3, Version4, Version5 }.Take(version)) Run(step);
        foreach (var (r, i) in state.Repositories.Select((r, i) => (r, i)))
        {
            Run("INSERT INTO worktrees(position,path,pinned,last_used,from_folder,root,git_dir,common_dir) VALUES($0,$1,$2,$3,$4,$5,$6,$7)",
                i, r.Path, r.Pinned, r.LastUsed.ToString("O"), r.FromFolder, r.Target?.WorkTree, r.Target?.GitDirectory, r.Target?.CommonDirectory);
            if (version >= 3) Run("UPDATE worktrees SET grp=$0 WHERE position=$1", r.Group, i);
        }
        void Paths(string kind, IReadOnlyList<string> paths)
        {
            for (var i = 0; i < paths.Count; i++) Run("INSERT INTO paths VALUES($0,$1,$2)", kind, i, paths[i]);
        }
        Paths("tab", state.OpenTabs);
        Paths("active", [state.ActiveTab!]);
        Paths("folder", state.Folders);
        Paths("excluded", state.Excluded);
        Run("INSERT INTO preferences VALUES(1,$0)", Preferences);
        Run("INSERT INTO summaries VALUES($0,$1)", trusted.WorkTree, Checked.ToUnixTimeSeconds());
        if (version >= 2)
            Run("INSERT INTO drafts VALUES($0,$1,$2,7,$3,$4,$5,$6)", trusted.WorkTree, trusted.GitDirectory, trusted.CommonDirectory,
                Draft.Revision.ToString(), Draft.Summary, Draft.Description, Draft.Type);
        if (version >= 4)
            foreach (var remote in Remotes) Run("INSERT INTO fetches VALUES($0,7,$1,$2)", trusted.CommonDirectory, remote, Checked.ToUnixTimeSeconds());
        transaction.Commit();
    }

    public static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    public static void Run(this SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public static void Change(string path, string sql)
    {
        using var db = Open(path);
        db.Run(sql);
    }

    public static long Ask(string path, string sql)
    {
        using var db = Open(path);
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }
}
