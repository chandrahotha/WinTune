using Microsoft.Data.Sqlite;
using WinTune.Infrastructure;

namespace WinTune.Data;

/// <summary>
/// Opens the local database and brings its schema up to date.
/// </summary>
/// <remarks>
/// <para>
/// Local only. One file under the application data root, no server, no service, no account. Nothing in this
/// product requires connectivity, and adding a database does not change that.
/// </para>
/// <para>
/// <b>Migrations are numbered and recorded.</b> <c>user_version</c> holds the schema level, so a build knows
/// exactly which migrations have run and applies only the missing ones. Each migration is idempotent in effect:
/// re-running an already-applied migration is impossible because the recorded level has moved past it.
/// </para>
/// <para>
/// <b>Foreign keys are on.</b> SQLite defaults them off for backwards compatibility, which means a finding can
/// outlive the run it belongs to and nothing complains. Enabling them turns silent orphans into loud errors.
/// </para>
/// <para>
/// <b>Writes are transactional.</b> A partially applied batch is rolled back rather than left half-imported,
/// which matters most during the initial import of a user's existing history. What this class does
/// <b>not</b> do is verify the file's integrity on open: there is no <c>PRAGMA integrity_check</c> here.
/// SQLite's own durability claims hold (WAL with <c>synchronous=NORMAL</c> survives process death, not power
/// loss), and a corrupt file surfaces as a query error at the call sites that already report one, rather than
/// as a checked-and-laundered result. Diagnosing and reporting a corrupt file is a deliberate design decision
/// that has not been made yet, so no code here claims to have made it.
/// </para>
/// </remarks>
public sealed class Database : IDisposable
{
    private readonly SqliteConnection _connection;

    private Database(SqliteConnection connection, string path)
    {
        _connection = connection;
        Path = path;
    }

    public string Path { get; }

    public SqliteConnection Connection => _connection;

    /// <summary>The schema level this build expects.</summary>
    public const int TargetSchemaVersion = 2;

    /// <summary>Opens (creating if needed) the database at <paramref name="path"/> and migrates it.</summary>
    /// <remarks>
    /// Private cache, no pooling, and a bounded retry on the open. All three exist for one reason: a second
    /// WinTune process, or a scheduled run starting while the cockpit is open, must not crash at startup.
    /// </remarks>
    public static Database Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        // No shared cache and no pooling, because neither buys anything here: WinTune holds one long-lived
        // connection per process. Both, on the other hand, put state that multiple threads touch inside the
        // managed provider, and concurrent opens of the same file have been observed in CI to throw
        // ArgumentOutOfRangeException from SqliteConnection.Open's own statement preparation
        // (DatabaseSeedTests.OpeningTheSameDatabaseConcurrentlyIsSafe, runs 39750762518 and 41127511351).
        //
        // It also weakens the one mechanism that does arbitrate concurrency here. busy_timeout waits on
        // file-level locks; shared cache introduces table-level locks that busy_timeout does not cover at all.
        // With a private cache, the timeout below is exactly the budget the comment claims it to be.
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            ForeignKeys = true,
            Pooling = false
        }.ToString();

        var connection = OpenWithRetry(connectionString, path);

        // The busy timeout comes FIRST: it is the wait budget every later statement runs under, including the
        // journal-mode change below, which is itself a write and therefore the statement most likely to meet
        // another process doing the same thing at the same moment.
        Execute(connection, "PRAGMA busy_timeout=5000;");
        // WAL survives a crash mid-write without losing committed rows, and NORMAL synchronous is the standard
        // pairing: durable against process death, which is the failure that actually happens, rather than
        // paying an fsync per commit for protection against power loss that also loses the OS cache.
        Execute(connection, "PRAGMA journal_mode=WAL;");
        Execute(connection, "PRAGMA synchronous=NORMAL;");
        Execute(connection, "PRAGMA foreign_keys=ON;");

        var database = new Database(connection, path);
        database.Migrate();
        return database;
    }

    /// <summary>
    /// Opens the connection, retrying a bounded number of times when another process is mid-migration.
    /// </summary>
    /// <remarks>
    /// A double launch is something users do, not a hypothetical, and the window in which two processes create
    /// the file and set the journal mode is where a transient failure is expected. The retry is bounded and the
    /// last exception is rethrown with the path in it, so a database that is genuinely broken still fails loudly
    /// instead of being hidden by a loop.
    /// </remarks>
    private static SqliteConnection OpenWithRetry(string connectionString, string path)
    {
        const int attempts = 4;

        for (var attempt = 1; ; attempt++)
        {
            var connection = new SqliteConnection(connectionString);
            try
            {
                connection.Open();
                return connection;
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException or ArgumentOutOfRangeException)
            {
                connection.Dispose();
                if (attempt >= attempts)
                {
                    throw new InvalidOperationException(
                        $"WinTune could not open its local database at '{path}' after {attempts} attempts. "
                        + "Close any other WinTune window and try again.", ex);
                }

                Thread.Sleep(25 * attempt);
            }
        }
    }

    /// <summary>Opens a database that must already exist and be current. Used by tests that seed deliberately.</summary>
    public static Database OpenExisting(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true
        }.ToString());
        connection.Open();
        Execute(connection, "PRAGMA foreign_keys=ON;");
        Execute(connection, "PRAGMA busy_timeout=5000;");
        return new Database(connection, path);
    }

    public int SchemaVersion => ReadUserVersion();

    private int ReadUserVersion()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar() ?? 0);
    }

    /// <summary>Applies any migration this database has not yet seen.</summary>
    public void Migrate()
    {
        var from = ReadUserVersion();
        if (from > TargetSchemaVersion)
        {
            // Refusing rather than proceeding. A newer schema may have columns this build would drop or
            // misinterpret, and quietly "working" against it corrupts data rather than failing visibly.
            throw new InvalidOperationException(
                $"This database is at schema version {from}, but this build only understands {TargetSchemaVersion}. "
                + "It was probably created by a newer version of WinTune.");
        }

        if (from == TargetSchemaVersion) return;

        using var transaction = _connection.BeginTransaction();
        foreach (var (version, script) in Migrations)
        {
            if (version <= from) continue;
            Execute(_connection, script, transaction);
            Execute(_connection, $"PRAGMA user_version={version};", transaction);
        }
        transaction.Commit();
    }

    /// <summary>
    /// Ordered migrations. Never edit or renumber one that has shipped - add a new one.
    /// </summary>
    private static IReadOnlyList<(int Version, string Script)> Migrations { get; } =
    [
        (1, SchemaV1),
        (2, SchemaV2Evidence)
    ];

    /// <summary>
    /// The evidence corpus. Migration 2 rather than part of version 1, because version 1 had already shipped
    /// and editing it would leave an existing database without these tables.
    /// </summary>
    private const string SchemaV2Evidence = """
        CREATE TABLE IF NOT EXISTS evidence_documents (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            source        TEXT    NOT NULL,
            version       TEXT    NOT NULL,
            sha256        TEXT    NOT NULL,
            byte_length   INTEGER NOT NULL DEFAULT 0,
            ingested_utc  TEXT    NOT NULL,
            UNIQUE(source, version)
        );

        -- Every chunk keeps its own hash, so a later reader can prove the text has not changed since
        -- ingestion. A row whose hash no longer matches its text is a tampered or corrupted corpus, and that is
        -- detectable rather than merely suspected.
        CREATE TABLE IF NOT EXISTS evidence_chunks (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            document_id   INTEGER NOT NULL REFERENCES evidence_documents(id) ON DELETE CASCADE,
            ordinal       INTEGER NOT NULL,
            heading       TEXT    NOT NULL DEFAULT '',
            body          TEXT    NOT NULL,
            sha256        TEXT    NOT NULL,
            token_count   INTEGER NOT NULL DEFAULT 0,

            -- Provenance of the passage, not of the product. Our own documentation and something a third party
            -- told us are not the same kind of evidence, and a reader deciding how much weight to give it needs
            -- to know which one it is. Stored rather than derived, because re-reading a passage as ours every
            -- time would quietly promote imported text to first-party.
            trust         TEXT    NOT NULL DEFAULT 'FirstParty'
        );
        CREATE INDEX IF NOT EXISTS ix_chunks_document ON evidence_chunks(document_id);

        -- A plain inverted index. The corpus is a few hundred passages, so a table lookup is both faster and far
        -- easier to audit than a vector store, and it needs no model dependency to be useful at all.
        CREATE TABLE IF NOT EXISTS evidence_terms (
            term      TEXT NOT NULL,
            chunk_id  INTEGER NOT NULL REFERENCES evidence_chunks(id) ON DELETE CASCADE,
            PRIMARY KEY(term, chunk_id)
        );
        CREATE INDEX IF NOT EXISTS ix_terms_term ON evidence_terms(term);

        -- Every retrieval is recorded so that what was offered, and whether it was used, can be checked
        -- afterwards. A retrieval that is not written down cannot be audited, which is the entire point of
        -- keeping an audit trail.
        CREATE TABLE IF NOT EXISTS evidence_retrievals (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            at_utc        TEXT    NOT NULL,
            query         TEXT    NOT NULL,
            query_sha256  TEXT    NOT NULL,
            verdict       TEXT    NOT NULL,
            operation_id  TEXT    NULL,
            chunk_ids     TEXT    NOT NULL DEFAULT '',
            top_score     REAL    NOT NULL DEFAULT 0,
            explainer     TEXT    NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS ix_retrievals_at ON evidence_retrievals(at_utc);
        """;

    private const string SchemaV1 = """
        CREATE TABLE IF NOT EXISTS machines (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            label         TEXT    NOT NULL UNIQUE,
            client        TEXT    NULL,
            notes         TEXT    NOT NULL DEFAULT '',
            recorded_utc  TEXT    NOT NULL,
            retired_utc   TEXT    NULL
        );

        CREATE TABLE IF NOT EXISTS operation_runs (
            id               INTEGER PRIMARY KEY AUTOINCREMENT,
            operation_id     TEXT    NOT NULL,
            display_name     TEXT    NOT NULL,
            -- Deliberately NOT a foreign key. History must record the label a run actually happened under even
            -- when no machine record exists for it, which is the normal state after a machine entry is removed or
            -- when history is imported from elsewhere. A foreign key here would make that history unstorable.
            machine_label    TEXT    NULL,
            kind             TEXT    NOT NULL,
            state            TEXT    NOT NULL,
            summary          TEXT    NOT NULL DEFAULT '',
            started_utc      TEXT    NOT NULL,
            completed_utc    TEXT    NOT NULL,
            duration_ms      INTEGER NOT NULL DEFAULT 0,
            reboot_required  INTEGER NOT NULL DEFAULT 0,
            reclaimed_bytes  INTEGER NULL,
            verified         INTEGER NOT NULL DEFAULT 0,
            approval_grant   TEXT    NULL,
            operator         TEXT    NULL
        );
        CREATE INDEX IF NOT EXISTS ix_runs_operation ON operation_runs(operation_id);
        CREATE INDEX IF NOT EXISTS ix_runs_started   ON operation_runs(started_utc);
        CREATE INDEX IF NOT EXISTS ix_runs_machine   ON operation_runs(machine_label);

        CREATE TABLE IF NOT EXISTS findings (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            run_id          INTEGER NOT NULL REFERENCES operation_runs(id) ON DELETE CASCADE,
            finding_id      TEXT    NOT NULL,
            severity        TEXT    NOT NULL,
            title           TEXT    NOT NULL,
            detail          TEXT    NOT NULL DEFAULT '',
            recommendation  TEXT    NULL,
            at_utc          TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_findings_run ON findings(run_id);
        CREATE INDEX IF NOT EXISTS ix_findings_sev ON findings(severity);

        CREATE TABLE IF NOT EXISTS metric_samples (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            run_id      INTEGER NULL REFERENCES operation_runs(id) ON DELETE CASCADE,
            metric      TEXT    NOT NULL,
            value       REAL    NOT NULL,
            unit        TEXT    NOT NULL DEFAULT '',
            at_utc      TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_metrics_name ON metric_samples(metric, at_utc);

        CREATE TABLE IF NOT EXISTS baselines (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            name         TEXT    NOT NULL UNIQUE,
            machine_label TEXT   NULL,
            captured_utc TEXT    NOT NULL,
            payload      TEXT    NOT NULL
        );

        CREATE TABLE IF NOT EXISTS benchmarks (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            name          TEXT    NOT NULL,
            machine_label TEXT    NULL,
            captured_utc  TEXT    NOT NULL,
            payload       TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_benchmarks_name ON benchmarks(name, captured_utc);

        CREATE TABLE IF NOT EXISTS fleet_snapshots (
            id               INTEGER PRIMARY KEY AUTOINCREMENT,
            machine_label    TEXT    NOT NULL,
            client           TEXT    NULL,
            captured_utc     TEXT    NOT NULL,
            operation_count  INTEGER NOT NULL DEFAULT 0,
            finding_count    INTEGER NOT NULL DEFAULT 0,
            reclaimed_bytes  INTEGER NOT NULL DEFAULT 0,
            payload          TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_snapshots_machine ON fleet_snapshots(machine_label);

        CREATE TABLE IF NOT EXISTS incidents (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            reference       TEXT    NOT NULL UNIQUE,
            title           TEXT    NOT NULL DEFAULT '',
            machine_label   TEXT    NULL,
            opened_utc      TEXT    NOT NULL,
            closed_utc      TEXT    NULL,
            notes           TEXT    NOT NULL DEFAULT ''
        );

        CREATE TABLE IF NOT EXISTS incident_operations (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            incident_id  INTEGER NOT NULL REFERENCES incidents(id) ON DELETE CASCADE,
            operation_id TEXT    NOT NULL,
            position     INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_incident_ops ON incident_operations(incident_id);

        CREATE TABLE IF NOT EXISTS attachments (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            incident_id  INTEGER NOT NULL REFERENCES incidents(id) ON DELETE CASCADE,
            name         TEXT    NOT NULL,
            stored_path  TEXT    NOT NULL,
            bytes        INTEGER NOT NULL DEFAULT 0,
            sha256       TEXT    NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS ix_attachments_incident ON attachments(incident_id);

        CREATE TABLE IF NOT EXISTS checklists (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            name         TEXT    NOT NULL UNIQUE,
            description  TEXT    NOT NULL DEFAULT '',
            created_utc  TEXT    NOT NULL
        );

        CREATE TABLE IF NOT EXISTS checklist_items (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            checklist_id  INTEGER NOT NULL REFERENCES checklists(id) ON DELETE CASCADE,
            operation_id  TEXT    NOT NULL,
            position      INTEGER NOT NULL DEFAULT 0,
            note          TEXT    NOT NULL DEFAULT '',
            required      INTEGER NOT NULL DEFAULT 1,
            done          INTEGER NOT NULL DEFAULT 0,
            outcome       TEXT    NULL,
            completed_utc TEXT    NULL
        );
        CREATE INDEX IF NOT EXISTS ix_checklist_items ON checklist_items(checklist_id);

        CREATE TABLE IF NOT EXISTS templates (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            name         TEXT    NOT NULL UNIQUE,
            description  TEXT    NOT NULL DEFAULT '',
            created_utc  TEXT    NOT NULL
        );

        CREATE TABLE IF NOT EXISTS template_operations (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            template_id  INTEGER NOT NULL REFERENCES templates(id) ON DELETE CASCADE,
            operation_id TEXT    NOT NULL,
            position     INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_template_ops ON template_operations(template_id);

        CREATE TABLE IF NOT EXISTS runbooks (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            name         TEXT    NOT NULL UNIQUE,
            description  TEXT    NOT NULL DEFAULT '',
            created_utc  TEXT    NOT NULL
        );

        CREATE TABLE IF NOT EXISTS runbook_steps (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            runbook_id    INTEGER NOT NULL REFERENCES runbooks(id) ON DELETE CASCADE,
            operation_id  TEXT    NOT NULL,
            position      INTEGER NOT NULL DEFAULT 0,
            stop_on_fail  INTEGER NOT NULL DEFAULT 1,
            label         TEXT    NULL
        );
        CREATE INDEX IF NOT EXISTS ix_runbook_steps ON runbook_steps(runbook_id);

        CREATE TABLE IF NOT EXISTS publishers (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            publisher_id  TEXT    NOT NULL UNIQUE,
            public_key    TEXT    NOT NULL,
            trusted_utc   TEXT    NOT NULL,
            revoked       INTEGER NOT NULL DEFAULT 0,
            revoked_reason TEXT   NULL
        );

        CREATE TABLE IF NOT EXISTS packages (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            package_id    TEXT    NOT NULL,
            -- Not a foreign key either: a package from a publisher this machine has never heard of is
            -- precisely the UnknownPublisher case, so refusing to record one would hide the very thing the
            -- verification step exists to report.
            publisher_id  TEXT    NULL,
            algorithm     TEXT    NOT NULL,
            signed_utc    TEXT    NOT NULL,
            expires_utc   TEXT    NULL,
            verdict       TEXT    NOT NULL,
            stored_path   TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_packages_verdict ON packages(verdict);

        CREATE TABLE IF NOT EXISTS approval_grants (
            id             INTEGER PRIMARY KEY AUTOINCREMENT,
            grant_id       TEXT    NOT NULL UNIQUE,
            operation_id   TEXT    NOT NULL,
            fingerprint    TEXT    NOT NULL,
            granted_by     TEXT    NOT NULL,
            granted_utc    TEXT    NOT NULL,
            expires_utc    TEXT    NOT NULL,
            consumed_utc   TEXT    NULL
        );
        CREATE INDEX IF NOT EXISTS ix_grants_op ON approval_grants(operation_id);

        CREATE TABLE IF NOT EXISTS governance (
            id                 INTEGER PRIMARY KEY AUTOINCREMENT,
            operation_id       TEXT    NOT NULL UNIQUE,
            approved           INTEGER NOT NULL DEFAULT 0,
            excluded           INTEGER NOT NULL DEFAULT 0,
            restrict_to_approved INTEGER NOT NULL DEFAULT 0,
            updated_utc        TEXT    NOT NULL
        );

        CREATE TABLE IF NOT EXISTS audit_entries (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            at_utc      TEXT    NOT NULL,
            actor       TEXT    NOT NULL DEFAULT '',
            category    TEXT    NOT NULL,
            action      TEXT    NOT NULL,
            subject     TEXT    NOT NULL DEFAULT '',
            outcome     TEXT    NOT NULL,
            detail      TEXT    NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS ix_audit_at ON audit_entries(at_utc);
        CREATE INDEX IF NOT EXISTS ix_audit_category ON audit_entries(category);

        CREATE TABLE IF NOT EXISTS jobs (
            id             INTEGER PRIMARY KEY AUTOINCREMENT,
            run_id         TEXT    NOT NULL UNIQUE,
            machine_label  TEXT    NULL,
            state          TEXT    NOT NULL,
            created_utc    TEXT    NOT NULL,
            updated_utc    TEXT    NOT NULL,
            note           TEXT    NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS ix_jobs_state ON jobs(state);

        CREATE TABLE IF NOT EXISTS job_steps (
            id             INTEGER PRIMARY KEY AUTOINCREMENT,
            job_id         INTEGER NOT NULL REFERENCES jobs(id) ON DELETE CASCADE,
            operation_id   TEXT    NOT NULL,
            wave           INTEGER NOT NULL DEFAULT 0,
            position       INTEGER NOT NULL DEFAULT 0,
            state          TEXT    NOT NULL DEFAULT 'pending',
            summary        TEXT    NOT NULL DEFAULT '',
            started_utc    TEXT    NULL,
            completed_utc  TEXT    NULL
        );
        CREATE INDEX IF NOT EXISTS ix_job_steps ON job_steps(job_id);

        CREATE TABLE IF NOT EXISTS licenses (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            fingerprint  TEXT    NOT NULL UNIQUE,
            tier         TEXT    NOT NULL,
            subject      TEXT    NULL,
            installed_utc TEXT   NOT NULL,
            last_seen_utc TEXT   NULL
        );

        CREATE TABLE IF NOT EXISTS support_bundles (
            id             INTEGER PRIMARY KEY AUTOINCREMENT,
            path           TEXT    NOT NULL,
            generated_utc  TEXT    NOT NULL,
            included_count INTEGER NOT NULL DEFAULT 0,
            skipped_count  INTEGER NOT NULL DEFAULT 0,
            included_bytes INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE IF NOT EXISTS settings (
            key    TEXT PRIMARY KEY,
            value  TEXT NOT NULL,
            updated_utc TEXT NOT NULL
        );
        """;

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (transaction is not null) command.Transaction = transaction;
        command.ExecuteNonQuery();
    }

    /// <summary>Runs an action inside a transaction, rolling back on failure.</summary>
    public void InTransaction(Action<SqliteConnection> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        using var transaction = _connection.BeginTransaction();
        try
        {
            action(_connection);
            transaction.Commit();
        }
        catch
        {
            // Roll back rather than leaving half a batch applied. This matters most during the first import of a
            // user's existing history, where a partial import is both plausible and hard to notice.
            transaction.Rollback();
            throw;
        }
    }

    public void Dispose() => _connection.Dispose();
}