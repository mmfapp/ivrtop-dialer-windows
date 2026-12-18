using Microsoft.Data.Sqlite;

namespace IVRTOP.Dialer.Infrastructure.Data;

/// <summary>
/// SQLite access. One connection per unit of work (Microsoft.Data.Sqlite pools them), WAL journaling
/// for concurrent readers, schema migrations keyed by PRAGMA user_version.
/// NO secrets are ever stored here - passwords live in the DPAPI store.
/// </summary>
public sealed class Database
{
    private readonly string _connectionString;

    public Database(string path)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();
    }

    public async Task<SqliteConnection> OpenAsync(CancellationToken ct = default)
    {
        var c = new SqliteConnection(_connectionString);
        await c.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 3000;";
        await cmd.ExecuteNonQueryAsync(ct);
        return c;
    }

    public async Task MigrateAsync()
    {
        await using var c = await OpenAsync();
        await Exec(c, "PRAGMA journal_mode = WAL;");
        var version = Convert.ToInt32(await Scalar(c, "PRAGMA user_version;"), System.Globalization.CultureInfo.InvariantCulture);
        for (var v = version; v < Migrations.Length; v++)
        {
            await using var tx = c.BeginTransaction();
            await using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = Migrations[v] + $"\nPRAGMA user_version = {v + 1};";
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        }
    }

    private static async Task Exec(SqliteConnection c, string sql)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<object?> Scalar(SqliteConnection c, string sql)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }

    private static readonly string[] Migrations =
    [
        // v1
        """
        CREATE TABLE accounts (
            id TEXT PRIMARY KEY,
            json TEXT NOT NULL,
            sort INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE contacts (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            first_name TEXT NOT NULL DEFAULT '',
            last_name TEXT NOT NULL DEFAULT '',
            company TEXT, job_title TEXT, email TEXT, sip_uri TEXT, notes TEXT, photo_path TEXT,
            is_favorite INTEGER NOT NULL DEFAULT 0,
            favorite_order INTEGER NOT NULL DEFAULT 0,
            groups_json TEXT NOT NULL DEFAULT '[]',
            tags_json TEXT NOT NULL DEFAULT '[]',
            t9 TEXT NOT NULL DEFAULT '',
            external_id TEXT, source TEXT NOT NULL DEFAULT 'local',
            updated_at TEXT NOT NULL
        );
        CREATE INDEX ix_contacts_fav ON contacts(is_favorite, favorite_order);
        CREATE UNIQUE INDEX ux_contacts_external ON contacts(source, external_id) WHERE external_id IS NOT NULL;

        CREATE TABLE contact_phones (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            contact_id INTEGER NOT NULL REFERENCES contacts(id) ON DELETE CASCADE,
            number TEXT NOT NULL,
            normalized TEXT NOT NULL,
            label INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX ix_phones_norm ON contact_phones(normalized);

        CREATE TABLE call_history (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            sip_call_id TEXT, pbx_unique_id TEXT,
            account_id TEXT NOT NULL,
            direction INTEGER NOT NULL,
            outcome INTEGER NOT NULL,
            remote_number TEXT NOT NULL,
            remote_normalized TEXT NOT NULL,
            remote_name TEXT,
            contact_id INTEGER,
            started_at TEXT NOT NULL,
            answered_at TEXT, ended_at TEXT,
            sip_status INTEGER NOT NULL DEFAULT 0,
            end_reason TEXT,
            seen INTEGER NOT NULL DEFAULT 0,
            source TEXT NOT NULL DEFAULT 'local'
        );
        CREATE INDEX ix_history_started ON call_history(started_at DESC);
        CREATE INDEX ix_history_remote ON call_history(remote_normalized);
        CREATE UNIQUE INDEX ux_history_sipcallid ON call_history(sip_call_id) WHERE sip_call_id IS NOT NULL;
        CREATE UNIQUE INDEX ux_history_pbxid ON call_history(pbx_unique_id) WHERE pbx_unique_id IS NOT NULL;

        CREATE TABLE block_rules (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            kind INTEGER NOT NULL,
            pattern TEXT NOT NULL,
            note TEXT,
            is_allow INTEGER NOT NULL DEFAULT 0,
            scope TEXT NOT NULL DEFAULT 'local',
            created_at TEXT NOT NULL
        );

        CREATE TABLE blocked_calls (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            number TEXT NOT NULL,
            account_id TEXT NOT NULL,
            at TEXT NOT NULL
        );

        CREATE TABLE local_api_clients (
            client_id TEXT PRIMARY KEY,
            display_name TEXT NOT NULL,
            token_hash TEXT NOT NULL,
            allow_autodial INTEGER NOT NULL DEFAULT 0,
            allow_events INTEGER NOT NULL DEFAULT 1,
            approved_at TEXT NOT NULL,
            last_seen_at TEXT
        );
        """,
    ];
}
