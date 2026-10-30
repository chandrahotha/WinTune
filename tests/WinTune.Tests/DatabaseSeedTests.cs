using WinTune.Data;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// The database schema and the seeded data the UAT run depends on.
/// </summary>
public sealed class DatabaseSeedTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-db-{Guid.NewGuid():N}");

    public DatabaseSeedTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private string DbPath => Path.Combine(_root, "wintune.db");

    private static (Database Db, SeedReport Report) Seeded(string path)
    {
        var db = Database.Open(path);
        return (db, new SeedGenerator(db).Run());
    }

    // --- Schema -------------------------------------------------------------

    [Fact]
    public void OpeningCreatesTheDatabaseAndBringsTheSchemaToTheCurrentVersion()
    {
        using var db = Database.Open(DbPath);

        Assert.True(File.Exists(DbPath));
        Assert.Equal(Database.TargetSchemaVersion, db.SchemaVersion);
    }

    [Fact]
    public void OpeningAnAlreadyMigratedDatabaseChangesNothing()
    {
        using (var db = Database.Open(DbPath)) { }

        using var again = Database.Open(DbPath);
        Assert.Equal(Database.TargetSchemaVersion, again.SchemaVersion);
    }

    [Fact]
    public void TheOpenConnectionIsConfiguredSoConcurrentOpensCannotShareProviderState()
    {
        // Pinned, like the elevation allowlist, because each of these settings has a concurrency consequence and
        // none of them is obvious from the code that uses the connection afterwards.
        //
        // Shared cache puts table-level locks in play that busy_timeout does not wait on, and pooling hands the
        // same provider state to more than one thread. Both were implicated when concurrent first-opens threw
        // ArgumentOutOfRangeException inside Microsoft.Data.Sqlite's own statement preparation on a Windows
        // runner (BUG-045): the crash a user would see as "WinTune just doesn't start the second time".
        using var db = Database.Open(DbPath);
        var connectionString = db.Connection.ConnectionString;

        Assert.Contains("Cache=Private", connectionString, StringComparison.Ordinal);
        Assert.Contains("Pooling=False", connectionString, StringComparison.Ordinal);

        // The wait budget must exist before the journal-mode change, which is itself a write.
        Assert.Equal("5000", Pragma(db, "busy_timeout"));
        Assert.Equal("wal", Pragma(db, "journal_mode"));
    }

    [Fact]
    public async Task OpeningTheSameDatabaseConcurrentlyIsSafe()
    {
        // A user can double-launch WinTune, and a scheduled run can start while the cockpit is open. Both
        // processes then open and migrate the same file at the same moment. Migration has to be safe to run
        // twice concurrently rather than only sequentially: every DDL statement is IF NOT EXISTS, the version
        // pragma re-set is idempotent, and busy_timeout covers the writer lock. If this regresses, the second
        // instance crashes at startup on the user's machine.
        //
        // Repeated rather than run once, because this test exists to catch a race. A single pass through a race
        // proves only that the race was not won that time - which is exactly how BUG-045 sat green for two runs
        // and then failed a third.
        var path = DbPath;

        for (var round = 0; round < 6; round++)
        {
            var tasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() => Database.Open(path))).ToArray();
            var opened = await Task.WhenAll(tasks);
            try
            {
                foreach (var db in opened)
                    Assert.Equal(Database.TargetSchemaVersion, db.SchemaVersion);
            }
            finally
            {
                foreach (var db in opened) db.Dispose();
            }
        }
    }

    private static string Pragma(Database db, string name)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = $"PRAGMA {name};";
        return command.ExecuteScalar()?.ToString() ?? string.Empty;
    }

    [Fact]
    public void EveryExpectedTableExists()
    {
        using var db = Database.Open(DbPath);

        var expected = new[]
        {
            "machines", "operation_runs", "findings", "metric_samples", "baselines", "benchmarks",
            "fleet_snapshots", "incidents", "incident_operations", "attachments", "checklists",
            "checklist_items", "templates", "template_operations", "runbooks", "runbook_steps",
            "publishers", "packages", "approval_grants", "governance", "audit_entries", "jobs",
            "job_steps", "licenses", "support_bundles", "settings"
        };

        using var command = db.Connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
        var present = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) present.Add(reader.GetString(0));

        Assert.All(expected, t => Assert.Contains(t, present));
    }

    [Fact]
    public void ForeignKeysAreEnforced()
    {
        // SQLite defaults them OFF for backwards compatibility, which lets a finding outlive its run silently.
        using var db = Database.Open(DbPath);

        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() =>
        {
            using var command = db.Connection.CreateCommand();
            command.CommandText =
                "INSERT INTO findings(run_id, finding_id, severity, title, detail, at_utc) " +
                "VALUES(999999, 'x', 'Info', 't', 'd', '2026-01-01T00:00:00Z')";
            command.ExecuteNonQuery();
        });
    }

    [Fact]
    public void ADatabaseFromANewerBuildIsRefusedRatherThanMisread()
    {
        using (var db = Database.Open(DbPath))
        {
            using var command = db.Connection.CreateCommand();
            command.CommandText = $"PRAGMA user_version={Database.TargetSchemaVersion + 5};";
            command.ExecuteNonQuery();
        }

        var exception = Assert.Throws<InvalidOperationException>(() => Database.Open(DbPath));
        Assert.Contains("newer version", exception.Message);
    }

    [Fact]
    public void ATablesPrimaryKeyIsUnique()
    {
        using var db = Database.Open(DbPath);
        using var command = db.Connection.CreateCommand();
        command.CommandText = "INSERT INTO settings(key, value, updated_utc) VALUES('ui.theme','dark','2026-01-01T00:00:00Z')";
        command.ExecuteNonQuery();

        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() =>
        {
            using var again = db.Connection.CreateCommand();
            again.CommandText = "INSERT INTO settings(key, value, updated_utc) VALUES('ui.theme','light','2026-01-01T00:00:00Z')";
            again.ExecuteNonQuery();
        });
    }

    // --- Seed volume --------------------------------------------------------

    [Fact]
    public void TheSeedProducesMoreThanFiveHundredRows()
    {
        using var db = Database.Open(DbPath);
        var report = new SeedGenerator(db).Run();

        Assert.True(report.TotalRows >= 500,
            $"the seed produced {report.TotalRows} rows, which is below the 500 the UAT run is specified to use");
    }

    [Fact]
    public void EveryTableIsPopulated()
    {
        using var db = Database.Open(DbPath);
        new SeedGenerator(db).Run();

        foreach (var (table, expected) in new (string, int)[]
        {
            ("machines", 16), ("operation_runs", 240), ("findings", 100), ("metric_samples", 300),
            ("baselines", 12), ("benchmarks", 24), ("fleet_snapshots", 40), ("incidents", 18),
            ("checklists", 5), ("templates", 4), ("runbooks", 5), ("publishers", 4),
            ("packages", 16), ("approval_grants", 10), ("governance", 4), ("audit_entries", 120),
            ("jobs", 14), ("licenses", 6), ("support_bundles", 8), ("settings", 6)
        })
        {
            Assert.True(Count(db, table) >= expected,
                $"table {table} has {Count(db, table)} rows, expected at least {expected}");
        }
    }

    [Fact]
    public void SeedingIsDeterministic()
    {
        // A seeder using the clock makes every UAT run different and every investigation harder.
        using var dbA = Database.Open(Path.Combine(_root, "a.db"));
        using var dbB = Database.Open(Path.Combine(_root, "b.db"));
        var reportA = new SeedGenerator(dbA).Run();
        var reportB = new SeedGenerator(dbB).Run();

        Assert.Equal(reportA.RowCounts, reportB.RowCounts);

        using var command = dbA.Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM findings WHERE title = 'Volume is nearly full'";
        var inA = Convert.ToInt64(command.ExecuteScalar());

        using var commandB = dbB.Connection.CreateCommand();
        commandB.CommandText = "SELECT COUNT(*) FROM findings WHERE title = 'Volume is nearly full'";
        var inB = Convert.ToInt64(commandB.ExecuteScalar());

        Assert.Equal(inA, inB);
    }

    // --- The awkward rows ---------------------------------------------------

    [Fact]
    public void TheSeedIncludesLabelsThatWouldBreakUnescapedSql()
    {
        using var db = Database.Open(DbPath);
        new SeedGenerator(db).Run();

        using var command = db.Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM machines WHERE label LIKE '%''%' OR label LIKE '%\"%'";
        Assert.True(Convert.ToInt64(command.ExecuteScalar()) > 0,
            "no seeded machine label contains a quote, so quote handling is untested");
    }

    [Fact]
    public void TheSeedIncludesNonAsciiLabels()
    {
        using var db = Database.Open(DbPath);
        new SeedGenerator(db).Run();

        using var command = db.Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM machines WHERE label <> CAST(label AS BLOB)";
        Assert.True(Convert.ToInt64(command.ExecuteScalar()) > 0, "no non-ASCII machine label was seeded");
    }

    [Fact]
    public void TheSeedIncludesRunsWithNoFindingsAtAll()
    {
        // The ordinary case a tidy seeder omits, and the one that breaks progress arithmetic.
        using var db = Database.Open(DbPath);
        new SeedGenerator(db).Run();

        using var command = db.Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM operation_runs r WHERE NOT EXISTS (SELECT 1 FROM findings f WHERE f.run_id = r.id)";
        Assert.True(Convert.ToInt64(command.ExecuteScalar()) > 0);
    }

    [Fact]
    public void TheSeedIncludesAnEmptyChecklist()
    {
        // Code that divides by item count needs to meet zero.
        using var db = Database.Open(DbPath);
        new SeedGenerator(db).Run();

        using var command = db.Connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM checklists c WHERE NOT EXISTS (SELECT 1 FROM checklist_items i WHERE i.checklist_id = c.id)";
        Assert.True(Convert.ToInt64(command.ExecuteScalar()) > 0);
    }

    [Fact]
    public void TheSeedIncludesVeryLongText()
    {
        using var db = Database.Open(DbPath);
        new SeedGenerator(db).Run();

        using var command = db.Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM operation_runs WHERE LENGTH(summary) > 5000";
        Assert.True(Convert.ToInt64(command.ExecuteScalar()) > 0);
    }

    [Fact]
    public void TheSeedIncludesBothExpiredAndConsumedApprovals()
    {
        using var db = Database.Open(DbPath);
        new SeedGenerator(db).Run();

        using var command = db.Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM approval_grants WHERE consumed_utc IS NOT NULL";
        var consumed = Convert.ToInt64(command.ExecuteScalar());

        using var second = db.Connection.CreateCommand();
        second.CommandText = "SELECT COUNT(*) FROM approval_grants WHERE expires_utc < '2026-01-01T02:00:00.0000000Z'";
        var expired = Convert.ToInt64(second.ExecuteScalar());

        Assert.True(consumed > 0, "no consumed approval was seeded");
        Assert.True(expired > 0, "no expired approval was seeded");
    }

    [Fact]
    public void TheSeedKeepsRebootPendingRunsOutOfTheSuccessState()
    {
        // The same consistency the operation engine enforces at runtime must hold in the data too, or a report
        // built from the database can contradict one built live.
        using var db = Database.Open(DbPath);
        new SeedGenerator(db).Run();

        using var command = db.Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM operation_runs WHERE state = 'RequiresReboot' AND reboot_required = 0";
        Assert.Equal(0L, Convert.ToInt64(command.ExecuteScalar()));
    }

    [Fact]
    public void NoFindingOutlivesItsRun()
    {
        using var db = Database.Open(DbPath);
        new SeedGenerator(db).Run();

        using var command = db.Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM findings f LEFT JOIN operation_runs r ON r.id = f.run_id WHERE r.id IS NULL";
        Assert.Equal(0L, Convert.ToInt64(command.ExecuteScalar()));
    }

    [Fact]
    public void SeedingTwiceDoesNotDuplicateRows()
    {
        using var db = Database.Open(DbPath);
        var seeder = new SeedGenerator(db);
        var first = seeder.Run();

        // Seeding a populated database is refused rather than merged. A merge collides on unique keys part-way
        // through and leaves rows belonging to neither run.
        var exception = Assert.Throws<InvalidOperationException>(() => seeder.Run());
        Assert.Contains("already contains rows", exception.Message);

        // Nothing was written by the refused attempt.
        Assert.Equal(first.RowCounts["operation_runs"], Count(db, "operation_runs"));
        Assert.Equal(first.RowCounts["machines"], Count(db, "machines"));

        // Reset is explicit, and afterwards the same seed succeeds and produces the same shape.
        seeder.Reset();
        Assert.Equal(0, Count(db, "operation_runs"));

        var third = seeder.Run();
        Assert.Equal(first.RowCounts, third.RowCounts);
    }

    [Fact]
    public void ResetDeletesEvidenceChildrenBeforeTheirParents()
    {
        // The evidence tables are parented by evidence_documents. Reset walks the table list backwards to get
        // children first, so the evidence tables have to be listed parent-first. They were listed the other way
        // round, which meant Reset tried to delete a document whose chunks still referenced it - and the foreign
        // key correctly refused. Nothing caught this because the seeder creates no evidence rows.
        using var db = Database.Open(DbPath);
        var seeder = new SeedGenerator(db);
        seeder.Run();

        using (var insert = db.Connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO evidence_documents(source, version, sha256, byte_length, ingested_utc)
                VALUES('docs/X.md','1','abc',10,'2026-01-01T00:00:00Z');
                SELECT last_insert_rowid();
                """;
            var documentId = Convert.ToInt64(insert.ExecuteScalar());

            using var chunk = db.Connection.CreateCommand();
            chunk.CommandText = """
                INSERT INTO evidence_chunks(document_id, ordinal, heading, body, sha256, token_count, trust)
                VALUES($d,0,'H','body text','def',3,'FirstParty');
                SELECT last_insert_rowid();
                """;
            chunk.Parameters.AddWithValue("$d", documentId);
            var chunkId = Convert.ToInt64(chunk.ExecuteScalar());

            using var term = db.Connection.CreateCommand();
            term.CommandText = "INSERT INTO evidence_terms(term, chunk_id) VALUES('body', $c);";
            term.Parameters.AddWithValue("$c", chunkId);
            term.ExecuteNonQuery();
        }

        Assert.Equal(1, Count(db, "evidence_documents"));

        // Must not throw. With foreign keys on and the old ordering, this is where it failed.
        seeder.Reset();

        Assert.Equal(0, Count(db, "evidence_documents"));
        Assert.Equal(0, Count(db, "evidence_chunks"));
        Assert.Equal(0, Count(db, "evidence_terms"));
        Assert.Equal(0, Count(db, "evidence_retrievals"));
    }

    [Fact]
    public void TheSeederDoesNotFabricateEvidenceRows()
    {
        // The evidence corpus is the product's own documentation. A synthetic corpus would be quoted back to users
        // as though the product had documentation it does not have, so the seeder creates none.
        using var db = Database.Open(DbPath);
        new SeedGenerator(db).Run();

        Assert.Equal(0, Count(db, "evidence_documents"));
        Assert.Equal(0, Count(db, "evidence_chunks"));
        Assert.Equal(0, Count(db, "evidence_terms"));
    }

    private static int Count(Database db, string table)
    {
        using var command = db.Connection.CreateCommand();
        // Table names here come from a literal list in this test, never from input.
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt32(command.ExecuteScalar() ?? 0);
    }
}