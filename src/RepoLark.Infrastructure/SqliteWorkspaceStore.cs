using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// OpenAsync materializes startup state off the dispatcher. Load then only reads memory.
public sealed partial class SqliteWorkspaceStore : IWorkspaceStore, ISettingsStore
{
    private readonly string _connection;
    private readonly Lock _order = new();
    private Task _tail = Task.CompletedTask;
    private WorkspaceState _workspace = new();
    private AppSettings _settings = new();

    public static string DefaultPath => Path.ChangeExtension(JsonWorkspaceStore.DefaultPath, ".db");

    private SqliteWorkspaceStore(string path) => _connection = new SqliteConnectionStringBuilder
    {
        DataSource = path, Pooling = false, DefaultTimeout = 2
    }.ToString();

    public WorkspaceState Load() => _workspace;
    AppSettings ISettingsStore.Load() => _settings;

    public static Task<SqliteWorkspaceStore> OpenAsync(string path, CancellationToken token = default) =>
        OpenAsync(path, null, token);

    internal static Task<SqliteWorkspaceStore> OpenAsync(string path, Action? beforeCommit, CancellationToken token) =>
        Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var directory = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var store = new SqliteWorkspaceStore(path);
            store.Transaction(tx =>
            {
                var version = tx.Query("PRAGMA user_version", r => r.GetInt32(0)).Single();
                if (version == 0)
                {
                    var legacy = Path.Combine(directory.FullName, "workspace.json");
                    var settings = Path.Combine(directory.FullName, "settings.json");
                    var state = File.Exists(legacy) ? JsonWorkspaceStore.Parse(File.ReadAllBytes(legacy)) : new();
                    var preferences = File.Exists(settings) ? settings : legacy;
                    var values = File.Exists(preferences) ? Parse(File.ReadAllText(preferences)) : new AppSettings();
                    tx.Execute("""
                        CREATE TABLE worktrees(position INTEGER PRIMARY KEY, path TEXT UNIQUE NOT NULL,
                            pinned INTEGER NOT NULL, last_used TEXT NOT NULL, from_folder INTEGER NOT NULL,
                            root TEXT, git_dir TEXT, common_dir TEXT);
                        CREATE TABLE paths(kind TEXT, position INTEGER, path TEXT NOT NULL, PRIMARY KEY(kind,position));
                        CREATE TABLE preferences(id INTEGER PRIMARY KEY CHECK(id=1), value TEXT NOT NULL);
                        CREATE TABLE summaries(path TEXT PRIMARY KEY, checked_at INTEGER NOT NULL);
                        PRAGMA user_version=1;
                        """);
                    version = 1;
                    Upgrade(tx);
                    Write(tx, state);
                    Write(tx, values);
                    beforeCommit?.Invoke();
                }
                else if (version < 3) Upgrade(tx);
                else if (version is not (3 or 4)) throw new IOException("This workspace needs a different RepoLark version.");
                if (version < 2)
                    tx.Execute("""
                        CREATE TABLE drafts(root TEXT, git_dir TEXT, common_dir TEXT, created INTEGER,
                            revision TEXT NOT NULL, summary TEXT, description TEXT, kind TEXT NOT NULL,
                            PRIMARY KEY(root,git_dir,common_dir,created));
                        """);
                if (version < 4) tx.Execute(CreateFetches);
                store._workspace = ReadChecks(tx, Read(tx));
                store.FetchTimes = ReadFetches(tx);
                store._settings = Parse(tx.Query("SELECT value FROM preferences WHERE id=1", r => r.GetString(0)).Single());
                token.ThrowIfCancellationRequested();
            });
            return store;
        }, token);

    private static void Upgrade(Session tx) =>
        tx.Execute("ALTER TABLE worktrees ADD COLUMN grp TEXT; PRAGMA user_version=3;");

    // The check times are a disposable cache, so a damaged one never blocks startup.
    private static WorkspaceState ReadChecks(Session tx, WorkspaceState state)
    {
        try
        {
            var checks = tx.Query("SELECT path,checked_at FROM summaries",
                r => (Path: r.GetString(0), At: DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(1))))
                .ToDictionary(row => row.Path, row => row.At);
            return state with
            {
                Repositories = state.Repositories
                    .Select(r => checks.TryGetValue(r.Path, out var at) ? r with { CheckedAt = at } : r).ToArray()
            };
        }
        catch (Exception ex) when (ex is SqliteException or InvalidCastException or InvalidOperationException
            or FormatException or ArgumentException)
        {
            return state;
        }
    }

    private static AppSettings Parse(string text) => JsonSettingsStore.Parse(
        JsonNode.Parse(text, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject
            ?? throw new JsonException());

    private static void Write(Session tx, AppSettings settings)
    {
        var values = new JsonObject();
        JsonSettingsStore.ApplyLocal(values, settings);
        tx.Execute("INSERT OR REPLACE INTO preferences VALUES(1,$0)", values.ToJsonString());
    }

    private static void Write(Session tx, WorkspaceState state)
    {
        tx.Execute("DELETE FROM paths; DELETE FROM worktrees;");
        var position = 0;
        foreach (var entry in state.Repositories.DistinctBy(r => r.Path))
            tx.Execute("INSERT INTO worktrees VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)",
                position++, entry.Path, entry.Pinned, entry.LastUsed.ToString("O", CultureInfo.InvariantCulture),
                entry.FromFolder, entry.Target?.WorkTree, entry.Target?.GitDirectory, entry.Target?.CommonDirectory,
                entry.Group);
        void Paths(string kind, IReadOnlyList<string> paths)
        {
            for (var i = 0; i < paths.Count; i++)
                tx.Execute("INSERT INTO paths VALUES($0,$1,$2)", kind, i, paths[i]);
        }
        Paths("tab", state.OpenTabs);
        Paths("active", state.ActiveTab == null ? [] : [state.ActiveTab]);
        Paths("folder", state.Folders);
        Paths("excluded", state.Excluded);
    }

    private static WorkspaceState Read(Session tx)
    {
        var repos = tx.Query("SELECT * FROM worktrees ORDER BY position", r =>
            new SavedRepository(r.GetString(1), r.GetBoolean(2),
                DateTimeOffset.ParseExact(r.GetString(3), "O", CultureInfo.InvariantCulture), r.GetBoolean(4),
                r.IsDBNull(5) ? null : new(r.GetString(5), r.GetString(6), r.GetString(7)),
                r.IsDBNull(8) ? null : r.GetString(8)));
        string[] Paths(string kind) => tx.Query("SELECT path FROM paths WHERE kind=$0 ORDER BY position",
            r => r.GetString(0), kind).ToArray();
        var state = new WorkspaceState
        {
            Repositories = repos, OpenTabs = Paths("tab"), ActiveTab = Paths("active").SingleOrDefault(),
            Folders = Paths("folder"), Excluded = Paths("excluded")
        };
        if (repos.Select(r => r.Path).Concat(state.Folders).Concat(state.Excluded).Concat(state.OpenTabs)
            .Any(path => !Path.IsPathFullyQualified(path) || path.Contains('\0')))
            throw new IOException("Workspace contains an invalid path.");
        return state;
    }

    public Task SaveAsync(WorkspaceState state) => Enqueue(tx => Write(tx, state), () => _workspace = state);
    public Task SaveAsync(AppSettings settings) => Enqueue(tx => Write(tx, settings), () => _settings = settings);

    public Task RecordChecksAsync(IEnumerable<string> paths)
    {
        var checkedPaths = paths.ToArray();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return Enqueue(tx =>
        {
            tx.Execute("DELETE FROM summaries WHERE path NOT IN (SELECT path FROM worktrees)");
            foreach (var path in checkedPaths)
                tx.Execute("INSERT OR REPLACE INTO summaries SELECT path,$1 FROM worktrees WHERE path=$0", path, now);
        });
    }

    public Task ClearSummariesAsync() => Enqueue(tx => tx.Execute("""
        DROP TABLE IF EXISTS summaries;
        CREATE TABLE summaries(path TEXT PRIMARY KEY, checked_at INTEGER NOT NULL);
        """));

    // Keep writes in request order even when several saves arrive during the same dispatcher turn.
    private Task Enqueue(Action<Session> write, Action? committed = null)
    {
        lock (_order)
        {
            var previous = _tail;
            return _tail = Task.Run(async () =>
            {
                await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                Transaction(write);
                committed?.Invoke();
            });
        }
    }

    public Task FlushAsync() { lock (_order) return _tail; }

    private void Transaction(Action<Session> work)
    {
        try
        {
            using var db = new SqliteConnection(_connection);
            db.Open();
            using var transaction = db.BeginTransaction();
            work(new Session(db, transaction));
            transaction.Commit();
        }
        catch (Exception ex) when (ex is SqliteException or JsonException or FormatException or InvalidOperationException
            or InvalidCastException or ArgumentException or OverflowException)
        {
            throw new IOException("Cannot open or save the workspace. Check for a lock or damaged data.", ex);
        }
    }

    private sealed class Session(SqliteConnection db, SqliteTransaction transaction)
    {
        private SqliteCommand Command(string sql, object?[] args)
        {
            var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            for (var i = 0; i < args.Length; i++)
                command.Parameters.AddWithValue("$" + i, args[i] ?? DBNull.Value);
            return command;
        }

        public void Execute(string sql, params object?[] args)
        {
            using var command = Command(sql, args);
            command.ExecuteNonQuery();
        }

        public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params object?[] args)
        {
            using var command = Command(sql, args);
            using var rows = command.ExecuteReader();
            var values = new List<T>();
            while (rows.Read()) values.Add(map(rows));
            return values;
        }
    }
}
