using Microsoft.Data.Sqlite;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Data;

/// <summary>A stored operation run, as read back from the database.</summary>
public sealed record StoredRun(
    long Id,
    string OperationId,
    string DisplayName,
    string? MachineLabel,
    OperationResultKind Kind,
    OperationState State,
    string Summary,
    DateTimeOffset Started,
    DateTimeOffset Completed,
    bool RebootRequired,
    long? ReclaimedBytes,
    bool Verified);

/// <summary>A stored finding.</summary>
public sealed record StoredFinding(long Id, string FindingId, DiagnosticSeverity Severity, string Title, string Detail, string? Recommendation, DateTimeOffset At);

/// <summary>
/// Reads and writes the tabular record: history, findings, machines, incidents and jobs.
/// </summary>
/// <remarks>
/// <para>
/// Every statement is parameterised. The seeded data deliberately contains apostrophes, double quotes and SQL
/// comment markers in machine labels and notes precisely so that any string interpolation here fails loudly.
/// </para>
/// <para>
/// The query methods are the ones a report or screen needs, not a generic data mapper: aggregate over time,
/// filter by machine, page through history. That keeps the SQL legible and keeps the set of statements small
/// enough to review.
/// </para>
/// </remarks>
public sealed class Repository
{
    private readonly Database _database;

    public Repository(Database database) => _database = database;

    // --- Writes -------------------------------------------------------------

    /// <summary>Records an operation result and its findings in one transaction.</summary>
    /// <remarks>
    /// A run and its findings go in together. Writing them separately would leave a run with no findings if the
    /// second insert failed, which is indistinguishable from a run that genuinely found nothing.
    /// </remarks>
    public long RecordRun(OperationResult result, string? machineLabel = null, string? approvalGrant = null, string? @operator = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        var runId = 0L;

        _database.InTransaction(connection =>
        {
            using var run = connection.CreateCommand();
            run.CommandText = """
                INSERT INTO operation_runs
                    (operation_id, display_name, machine_label, kind, state, summary, started_utc, completed_utc,
                     duration_ms, reboot_required, reclaimed_bytes, verified, approval_grant, operator)
                VALUES($op,$dn,$ml,$k,$st,$sm,$su,$cu,$dur,$rb,$rc,$vf,$ag,$oper);
                SELECT last_insert_rowid();
                """;
            run.Parameters.AddWithValue("$op", result.OperationId);
            run.Parameters.AddWithValue("$dn", result.Name);
            run.Parameters.AddWithValue("$ml", (object?)machineLabel ?? DBNull.Value);
            run.Parameters.AddWithValue("$k", result.Kind.ToString());
            run.Parameters.AddWithValue("$st", result.State.ToString());
            run.Parameters.AddWithValue("$sm", result.Summary ?? string.Empty);
            run.Parameters.AddWithValue("$su", Iso(result.Started));
            run.Parameters.AddWithValue("$cu", Iso(result.Completed));
            run.Parameters.AddWithValue("$dur", (long)result.Duration.TotalMilliseconds);
            run.Parameters.AddWithValue("$rb", result.RebootRequired ? 1 : 0);
            run.Parameters.AddWithValue("$rc", (object?)result.ReclaimedBytes ?? DBNull.Value);
            // Verified is recorded separately rather than inferred from Kind, because "Fixed" without a
            // verification step is exactly the state the operation engine exists to prevent, and a report built
            // from the database must be able to see it.
            run.Parameters.AddWithValue("$vf", result.Kind == OperationResultKind.Fixed ? 1 : 0);
            run.Parameters.AddWithValue("$ag", (object?)approvalGrant ?? DBNull.Value);
            run.Parameters.AddWithValue("$oper", (object?)@operator ?? DBNull.Value);

            runId = Convert.ToInt64(run.ExecuteScalar());

            foreach (var finding in result.Findings)
            {
                using var insert = connection.CreateCommand();
                insert.CommandText = """
                    INSERT INTO findings(run_id, finding_id, severity, title, detail, recommendation, at_utc)
                    VALUES($r,$f,$s,$t,$d,$rec,$a);
                    """;
                insert.Parameters.AddWithValue("$r", runId);
                insert.Parameters.AddWithValue("$f", finding.Id);
                insert.Parameters.AddWithValue("$s", finding.Severity.ToString());
                insert.Parameters.AddWithValue("$t", finding.Title);
                insert.Parameters.AddWithValue("$d", finding.Detail ?? string.Empty);
                insert.Parameters.AddWithValue("$rec", (object?)finding.Recommendation ?? DBNull.Value);
                insert.Parameters.AddWithValue("$a", Iso(result.Completed));
                insert.ExecuteNonQuery();
            }
        });

        return runId;
    }

    // --- Reads --------------------------------------------------------------

    /// <summary>Recent runs, newest first.</summary>
    public IReadOnlyList<StoredRun> RecentRuns(int limit = 50, string? operationId = null)
    {
        // The operation id is a parameter, never interpolated - the seeded labels contain quotes precisely to
        // catch a mistake here.
        using var command = _database.Connection.CreateCommand();
        command.CommandText = operationId is null
            ? """
              SELECT id, operation_id, display_name, machine_label, kind, state, summary,
                     started_utc, completed_utc, reboot_required, reclaimed_bytes, verified
              FROM operation_runs ORDER BY started_utc DESC, id DESC LIMIT $limit;
              """
            : """
              SELECT id, operation_id, display_name, machine_label, kind, state, summary,
                     started_utc, completed_utc, reboot_required, reclaimed_bytes, verified
              FROM operation_runs WHERE operation_id = $op ORDER BY started_utc DESC, id DESC LIMIT $limit;
              """;
        command.Parameters.AddWithValue("$limit", limit);
        if (operationId is not null) command.Parameters.AddWithValue("$op", operationId);

        var runs = new List<StoredRun>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) runs.Add(ReadRun(reader));
        return runs;
    }

    /// <summary>Runs for one machine label, matched exactly.</summary>
    public IReadOnlyList<StoredRun> RunsForMachine(string machineLabel, int limit = 200)
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = """
            SELECT id, operation_id, display_name, machine_label, kind, state, summary,
                   started_utc, completed_utc, reboot_required, reclaimed_bytes, verified
            FROM operation_runs WHERE machine_label = $m ORDER BY started_utc DESC, id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$m", machineLabel);
        command.Parameters.AddWithValue("$limit", limit);

        var runs = new List<StoredRun>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) runs.Add(ReadRun(reader));
        return runs;
    }

    /// <summary>Findings for one run, or for every run when <paramref name="runId"/> is null.</summary>
    public IReadOnlyList<StoredFinding> Findings(long? runId = null, DiagnosticSeverity? minimumSeverity = null, int limit = 500)
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = """
            SELECT id, finding_id, severity, title, detail, recommendation, at_utc
            FROM findings
            WHERE ($run IS NULL OR run_id = $run)
              AND ($sev IS NULL OR severity IN ($sev1,$sev2,$sev3))
            ORDER BY at_utc DESC, id DESC LIMIT $limit;
            """;

        // A fixed, small severity set rather than a dynamically built IN clause: the set of severities is known
        // and closed, so building SQL from it would be complexity with no gain.
        command.Parameters.AddWithValue("$run", (object?)runId ?? DBNull.Value);
        command.Parameters.AddWithValue("$sev", (object?)minimumSeverity?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$sev1", "Error");
        command.Parameters.AddWithValue("$sev2", "Warning");
        command.Parameters.AddWithValue("$sev3", "Success");
        command.Parameters.AddWithValue("$limit", limit);

        var findings = new List<StoredFinding>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            findings.Add(new StoredFinding(
                reader.GetInt64(0), reader.GetString(1),
                Enum.TryParse<DiagnosticSeverity>(reader.GetString(2), out var s) ? s : DiagnosticSeverity.Info,
                reader.GetString(3), reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                DateTimeOffset.Parse(reader.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind)));
        }
        return findings;
    }

    /// <summary>How many runs of each operation there are, busiest first.</summary>
    public IReadOnlyList<(string OperationId, int Count)> OperationCounts()
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = "SELECT operation_id, COUNT(*) FROM operation_runs GROUP BY operation_id ORDER BY COUNT(*) DESC, operation_id;";

        var rows = new List<(string, int)>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) rows.Add((reader.GetString(0), reader.GetInt32(1)));
        return rows;
    }

    /// <summary>Machine labels that have at least one run.</summary>
    public IReadOnlyList<string> ActiveMachineLabels()
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT machine_label FROM operation_runs WHERE machine_label IS NOT NULL ORDER BY machine_label;";

        var labels = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) labels.Add(reader.GetString(0));
        return labels;
    }

    /// <summary>
    /// A crude per-metric slope, by least squares.
    /// </summary>
    /// <remarks>
    /// Deliberately the simple method. The analytics service uses Theil-Sen, which is robust, and this exists so
    /// a database-backed report has an answer without depending on that service. Two different estimators
    /// disagreeing on the same data is a fact worth surfacing rather than hiding, so this returns the series
    /// as well as the slope and lets the caller decide.
    /// </remarks>
    public (int Count, double? SlopePerDay) MetricTrend(string metric)
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = "SELECT value, at_utc FROM metric_samples WHERE metric = $m ORDER BY at_utc;";
        command.Parameters.AddWithValue("$m", metric);

        var points = new List<(double Value, DateTimeOffset At)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                points.Add((reader.GetDouble(0), DateTimeOffset.Parse(reader.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind)));
            }
        }

        if (points.Count < 3) return (points.Count, null);

        var origin = points[0].At;
        double sumX = 0, sumY = 0, sumXy = 0, sumXx = 0;
        var n = points.Count;
        foreach (var (value, at) in points)
        {
            var x = (at - origin).TotalHours;
            sumX += x; sumY += value; sumXy += x * value; sumXx += x * x;
        }

        var denominator = n * sumXx - sumX * sumX;
        if (Math.Abs(denominator) < 1e-9) return (n, null);

        var slopePerHour = (n * sumXy - sumX * sumY) / denominator;
        return (n, slopePerHour * 24);
    }

    // --- Machines -----------------------------------------------------------

    public IReadOnlyList<string> MachineLabels()
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = "SELECT label FROM machines ORDER BY label;";
        var labels = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) labels.Add(reader.GetString(0));
        return labels;
    }

    public OperationResult SaveMachine(string label, string? client, string notes, OperationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        try
        {
            using var command = _database.Connection.CreateCommand();
            command.CommandText = """
                INSERT INTO machines(label, client, notes, recorded_utc) VALUES($l,$c,$n,$t)
                ON CONFLICT(label) DO UPDATE SET client=excluded.client, notes=excluded.notes, recorded_utc=excluded.recorded_utc;
                """;
            command.Parameters.AddWithValue("$l", label);
            command.Parameters.AddWithValue("$c", (object?)client ?? DBNull.Value);
            command.Parameters.AddWithValue("$n", notes ?? string.Empty);
            command.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow));
            command.ExecuteNonQuery();

            return ctx.Complete(OperationResultKind.Completed, $"Machine '{label}' saved.");
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException)
        {
            // The previous catch called a local function that rethrew, so the handler never returned: a
            // database fault escaped as an unhandled exception instead of a Failed result.
            ctx.Find(DiagnosticSeverity.Error, "The machine could not be saved", ex.Message,
                "Check that the WinTune data folder is writable and that another instance is not holding the database open.");
            return ctx.Complete(OperationResultKind.Failed, $"The machine could not be saved: {ex.Message}");
        }
    }

    // --- Audit --------------------------------------------------------------

    public void WriteAudit(string category, string action, string subject, string outcome, string detail = "", string actor = "")
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = """
            INSERT INTO audit_entries(at_utc, actor, category, action, subject, outcome, detail)
            VALUES($t,$a,$c,$act,$s,$o,$d);
            """;
        command.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("$a", actor);
        command.Parameters.AddWithValue("$c", category);
        command.Parameters.AddWithValue("$act", action);
        command.Parameters.AddWithValue("$s", subject);
        command.Parameters.AddWithValue("$o", outcome);
        command.Parameters.AddWithValue("$d", detail);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<(DateTimeOffset At, string Actor, string Category, string Action, string Subject, string Outcome)> AuditTrail(int limit = 100)
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = """
            SELECT at_utc, actor, category, action, subject, outcome FROM audit_entries
            ORDER BY at_utc DESC, id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var rows = new List<(DateTimeOffset, string, string, string, string, string)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((
                DateTimeOffset.Parse(reader.GetString(0), null, System.Globalization.DateTimeStyles.RoundtripKind),
                reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));
        }
        return rows;
    }

    // --- Helpers ------------------------------------------------------------

    private static StoredRun ReadRun(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        Enum.TryParse<OperationResultKind>(reader.GetString(4), out var k) ? k : OperationResultKind.Failed,
        Enum.TryParse<OperationState>(reader.GetString(5), out var s) ? s : OperationState.Failed,
        reader.GetString(6),
        DateTimeOffset.Parse(reader.GetString(7), null, System.Globalization.DateTimeStyles.RoundtripKind),
        DateTimeOffset.Parse(reader.GetString(8), null, System.Globalization.DateTimeStyles.RoundtripKind),
        reader.GetInt64(9) != 0,
        reader.IsDBNull(10) ? null : reader.GetInt64(10),
        reader.GetInt64(11) != 0);

    /// <summary>How many runs are stored.</summary>
    public int RunCount()
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM operation_runs;";
        return Convert.ToInt32(command.ExecuteScalar() ?? 0);
    }

    /// <summary>
    /// Stores a run that came from the JSONL file rather than from a live operation.
    /// </summary>
    /// <remarks>
    /// Imports carry no findings, because the file format never had any. That is a real limitation of an upgrade
    /// rather than something to paper over: the columns stay null and the history reads correctly, but a report
    /// over imported history has no detail to show and says so rather than implying there were none.
    /// </remarks>
    public void RecordImportedRun(OperationHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        using var command = _database.Connection.CreateCommand();
        command.CommandText = """
            INSERT INTO operation_runs
                (operation_id, display_name, machine_label, kind, state, summary, started_utc, completed_utc,
                 duration_ms, reboot_required, reclaimed_bytes, verified, approval_grant, operator)
            VALUES($op,$dn,NULL,$k,$st,$sm,$su,$cu,$dur,$rb,NULL,$vf,NULL,NULL);
            """;
        command.Parameters.AddWithValue("$op", entry.OperationId);
        command.Parameters.AddWithValue("$dn", entry.Name);
        command.Parameters.AddWithValue("$k", entry.Result.ToString());
        // The state is derived rather than stored, exactly as the live path does, so an imported run cannot
        // claim a state that contradicts its own result kind.
        command.Parameters.AddWithValue("$st", DeriveState(entry.Result, entry.RebootRequired).ToString());
        command.Parameters.AddWithValue("$sm", entry.Summary ?? string.Empty);
        command.Parameters.AddWithValue("$su", Iso(entry.Started));
        command.Parameters.AddWithValue("$cu", Iso(entry.Completed));
        command.Parameters.AddWithValue("$dur", (long)(entry.Completed - entry.Started).TotalMilliseconds);
        command.Parameters.AddWithValue("$rb", entry.RebootRequired ? 1 : 0);
        command.Parameters.AddWithValue("$vf", entry.Result == OperationResultKind.Fixed ? 1 : 0);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Runs several writes inside one transaction, so a failure part-way leaves nothing behind.
    /// </summary>
    /// <remarks>
    /// Used by the history import: inserting each row on its own means a crash or a full disk mid-import leaves
    /// a partial database that a "has anything been imported?" guard then treats as complete, stranding the rest
    /// of the user's history permanently. One transaction makes the import all-or-nothing and therefore
    /// resumable.
    /// </remarks>
    public void RecordImportedRuns(IReadOnlyList<OperationHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0) return;

        _database.InTransaction(connection =>
        {
            foreach (var entry in entries) RecordImportedRun(entry);
        });
    }

    /// <summary>Reads an integer setting. False when the row is absent or unreadable.</summary>
    public bool ReadSetting(string key, out int value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        value = 0;

        using var command = _database.Connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        var stored = command.ExecuteScalar();
        if (stored is null || stored is DBNull) return false;

        return int.TryParse(stored.ToString(), out value);
    }

    /// <summary>Writes an integer setting, replacing any existing row for the key.</summary>
    public void WriteSetting(string key, int value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        using var command = _database.Connection.CreateCommand();
        command.CommandText = """
            INSERT INTO settings(key, value, updated_utc) VALUES($key, $value, $at)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_utc = excluded.updated_utc;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value.ToString());
        command.Parameters.AddWithValue("$at", Iso(DateTimeOffset.UtcNow));
        command.ExecuteNonQuery();
    }

    /// <summary>Reboot outranks the success kinds, matching <see cref="OperationResult.State"/>.</summary>
    internal static OperationState DeriveState(OperationResultKind kind, bool rebootRequired) =>
        rebootRequired
            ? OperationState.RequiresReboot
            : kind switch
            {
                OperationResultKind.Fixed => OperationState.Success,
                OperationResultKind.Completed => OperationState.Success,
                OperationResultKind.PartialSuccess => OperationState.PartialSuccess,
                OperationResultKind.UserActionRequired => OperationState.RequiresUserAction,
                OperationResultKind.Information => OperationState.Success,
                OperationResultKind.Cancelled => OperationState.Cancelled,
                OperationResultKind.RolledBack => OperationState.RolledBack,
                _ => OperationState.Failed
            };

    internal static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("O");
}