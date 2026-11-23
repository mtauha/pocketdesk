using Microsoft.Data.Sqlite;

namespace Connector.Core.Storage;

/// <summary>SQLite database for allowlist, pins, passkeys, sessions and audit log. Schema is versioned via PRAGMA user_version.</summary>
public sealed class Database
{
    private static readonly string[] Migrations =
    [
        // v1: audit log
        """
        CREATE TABLE audit_log (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            ts              TEXT NOT NULL,
            action          TEXT NOT NULL,
            target          TEXT NULL,
            result          TEXT NOT NULL,
            session_id      TEXT NULL,
            tailscale_login TEXT NULL,
            tailscale_node  TEXT NULL
        );
        CREATE INDEX ix_audit_log_ts ON audit_log (ts);
        """,
        // v2: key/value settings (trust identity, etc.)
        """
        CREATE TABLE settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        """,
        // v3: passkeys and sessions (only a SHA-256 of each session token is stored)
        """
        CREATE TABLE passkeys (
            credential_id TEXT PRIMARY KEY,
            public_key    BLOB NOT NULL,
            user_handle   BLOB NOT NULL,
            sign_count    INTEGER NOT NULL,
            device        TEXT NULL,
            created       TEXT NOT NULL,
            last_used     TEXT NULL
        );
        CREATE TABLE sessions (
            id            TEXT PRIMARY KEY,
            token_hash    TEXT NOT NULL UNIQUE,
            credential_id TEXT NOT NULL,
            created       TEXT NOT NULL,
            last_activity TEXT NOT NULL,
            revoked       INTEGER NOT NULL DEFAULT 0
        );
        """,
        // v4: allowlist (deny by default). Capabilities live in settings as cap.<name>.
        """
        CREATE TABLE allowed_apps (
            id             TEXT PRIMARY KEY,
            name           TEXT NOT NULL,
            kind           TEXT NOT NULL CHECK (kind IN ('packaged', 'unpackaged')),
            package_family TEXT NULL,
            aumid          TEXT NULL,
            exe_path       TEXT NULL,
            publisher      TEXT NULL,
            exe_sha256     TEXT NULL,
            title_pattern  TEXT NULL,
            sensitive      INTEGER NOT NULL DEFAULT 0,
            created        TEXT NOT NULL
        );
        CREATE TABLE allowed_folders (
            id      TEXT PRIMARY KEY,
            path    TEXT NOT NULL UNIQUE COLLATE NOCASE,
            mode    TEXT NOT NULL CHECK (mode IN ('read', 'read-write')),
            created TEXT NOT NULL
        );
        """,
        // v5: schedules (SPEC › schedules). Trigger and action are JSON.
        """
        CREATE TABLE schedules (
            id          TEXT PRIMARY KEY,
            label       TEXT NOT NULL,
            trigger     TEXT NOT NULL,
            action      TEXT NOT NULL,
            enabled     INTEGER NOT NULL,
            created     TEXT NOT NULL,
            next_run    TEXT NULL,
            last_run    TEXT NULL,
            last_result TEXT NULL,
            runs        INTEGER NOT NULL DEFAULT 0
        );
        """,
        // v6: saved workflows (SPEC › workflows, r7). Steps are JSON.
        """
        CREATE TABLE workflows (
            id      TEXT PRIMARY KEY,
            name    TEXT NOT NULL,
            steps   TEXT NOT NULL,
            created TEXT NOT NULL,
            updated TEXT NOT NULL
        );
        """,
        // v7: per-schedule options (SPEC › schedule-options, r8). retry_from = the occurrence being retried.
        """
        ALTER TABLE schedules ADD COLUMN wake INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE schedules ADD COLUMN retry INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE schedules ADD COLUMN retry_from TEXT NULL;
        """,
        // v8: skipping days (SPEC › schedule-skip, r10). Runs before skip_until don't happen.
        """
        ALTER TABLE schedules ADD COLUMN skip_until TEXT NULL;
        """,
    ];

    private readonly string _connectionString;

    public Database(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
    }

    public static int SchemaVersion => Migrations.Length;

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    /// <summary>Applies any migrations not yet applied. Safe to call on every start.</summary>
    public void Migrate()
    {
        using var connection = Open();
        using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            wal.ExecuteNonQuery();
        }

        var current = GetUserVersion(connection);
        for (var version = current; version < Migrations.Length; version++)
        {
            using var tx = connection.BeginTransaction();
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = Migrations[version] + $"\nPRAGMA user_version = {version + 1};";
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
    }

    internal static int GetUserVersion(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
