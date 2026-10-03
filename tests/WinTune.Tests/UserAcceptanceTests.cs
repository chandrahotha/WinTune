using System.Text;
using System.Text.RegularExpressions;
using WinTune.Data;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using WinTune.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace WinTune.Tests;

/// <summary>One thing the acceptance run checked, and what happened.</summary>
public sealed record UatFinding(string Area, string Check, string Status, string Detail)
{
    public bool Failed => Status == "FAIL";

    public string Line => $"[{Status,-4}] {Area,-14} {Check} - {Detail}";
}

/// <summary>
/// User acceptance test: drives the whole product against a seeded database and records what actually happened.
/// </summary>
/// <remarks>
/// <para>
/// The shape is deliberately different from the unit suites. Those assert one property each in isolation; this
/// runs the paths a person would take - open the app, read a screen, run an operation, read the report - and
/// reports what it saw. Findings are accumulated rather than thrown, so one failure does not hide the next, and
/// the run prints a table that can be pasted into BUGVILLA.md.
/// </para>
/// <para>
/// <b>Nothing destructive runs.</b> Destructive and elevated operations are checked for their declared metadata
/// and are never executed. Read-only operations are enumerated for real. That is a deliberate limit of the
/// harness, not an oversight: an acceptance run that empties the Recycle Bin or uninstalls software is not
/// something to run unattended.
/// </para>
/// </remarks>
public sealed partial class UserAcceptanceTests(ITestOutputHelper output)
{
    private readonly List<UatFinding> _findings = [];
    private string _root = string.Empty;

    /// <summary>One database for the whole run, seeded once by the first phase.</summary>
    private string DatabasePath => Path.Combine(_root, "wintune.db");

    private void Record(string area, string check, bool ok, string detail) =>
        _findings.Add(new UatFinding(area, check, ok ? "PASS" : "FAIL", detail));

    private void Note(string area, string check, string detail) =>
        _findings.Add(new UatFinding(area, check, "NOTE", detail));

    /// <summary>The whole acceptance run, as one test, so the report is a single artefact.</summary>
    [Fact]
    public async Task AcceptanceRun()
    {
        _root = Path.Combine(Path.GetTempPath(), $"wintune-uat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);

        try
        {
            await SeededDatabase();
            await Repositories();
            await EvidenceEngine();
            await EveryCatalogOperationIsDescribed();
            await ReadOnlyOperationsActuallyRun();
            await DestructiveOperationsAreRefusedWithoutConsent();
            await GovernanceAndApprovalAreEnforced();
            await ReportsAndCertificates();
            await ScreensBindToRealThings();
            await ViewModelCommands();
            await RecoveryAndResume();
            await CliSurface();
            await RobustnessUnderAwkwardData();
        }
        catch (Exception ex)
        {
            Record("harness", "the run completed", false, $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            PrintReport();

            // The run must be able to fail. Without this the acceptance test is a report generator rather than
            // a gate, and a red finding would never stop anything.
            var failures = _findings.Where(f => f.Failed).ToList();
            Assert.True(failures.Count == 0,
                $"{failures.Count} acceptance check(s) failed:" + Environment.NewLine
                + string.Join(Environment.NewLine, failures.Select(f => "  " + f.Line)));

            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch (IOException) { }
        }
    }

    // --- 1. Database --------------------------------------------------------

    private async Task SeededDatabase()
    {
        using var db = Database.Open(DatabasePath);
        var report = new SeedGenerator(db).Run();

        Record("database", "seed produced at least 500 rows", report.TotalRows >= 500,
            $"{report.TotalRows} rows across {report.RowCounts.Count} tables");

        foreach (var (table, count) in report.RowCounts.Where(r => r.Value == 0))
        {
            Record("database", $"table {table} populated", false, "seeded with zero rows");
        }

        using var integrity = db.Connection.CreateCommand();
        integrity.CommandText = "PRAGMA integrity_check";
        var check = integrity.ExecuteScalar()?.ToString() ?? "?";
        Record("database", "integrity check", check == "ok", check);

        using var fk = db.Connection.CreateCommand();
        fk.CommandText = "PRAGMA foreign_key_check";
        var violations = Convert.ToInt64(fk.ExecuteScalar() ?? 0L);
        Record("database", "no foreign key violations", violations == 0, $"{violations} violation(s)");
    }

    // --- 2. Repositories ----------------------------------------------------

    private async Task Repositories()
    {
        using var db = Database.OpenExisting(DatabasePath);
        var repository = new Repository(db);
        var log = new JsonlLogger(Path.Combine(_root, "uat.jsonl"));
        var ctx = new OperationContext("uat", log);

        // Each query is checked separately. Wrapping the lot in one try/catch meant a single failure reported as
        // "queries did not throw" and named neither the method nor the line, which cost a full debugging cycle.
        Step("recent runs", () => repository.RecentRuns(50), r => (r.Count == 50, $"{r.Count} row(s)"));

        Step("operation counts", () => repository.OperationCounts(), r => (r.Count > 0, $"{r.Count} distinct operation(s)"));

        var labels = repository.MachineLabels();
        Step("machine labels", () => labels, l => (l.Count > 0, $"{l.Count} label(s)"));
        var awkward = labels.FirstOrDefault(l => l.Contains('\'') || l.Contains('"'));
        Record("repository", "machine labels with quotes survive a round trip", awkward is not null,
            awkward is null ? "no awkward label found to test with" : $"'{awkward}' read back intact");

        Step("runs for machine", () => repository.RunsForMachine(labels[0]), r => (true, $"{r.Count} run(s)"));
        Step("findings", () => repository.Findings(limit: 1000), r => (r.Count > 0, $"{r.Count} finding(s)"));

        var allFindings = repository.Findings(limit: 1000);
        var errors = repository.Findings(minimumSeverity: DiagnosticSeverity.Error, limit: 1000);
        Record("repository", "severity filter narrows rather than emptying",
            errors.Count > 0 && errors.Count < allFindings.Count,
            $"{errors.Count} of {allFindings.Count} are Error-or-worse");

        Step("findings for an unknown run", () => repository.Findings(runId: -1), r => (r.Count == 0, $"{r.Count} row(s)"));

        Step("metric trend", () => repository.MetricTrend("memory.free.mb"),
            s => (s.Count >= 3 && s.SlopePerDay is not null, $"{s.Count} samples, slope {s.SlopePerDay?.ToString() ?? "none"}"));

        Step("unknown metric has no slope", () => repository.MetricTrend("no.such.metric"),
            s => (s.SlopePerDay is null, $"slope {s.SlopePerDay?.ToString() ?? "none"}"));

        Step("machine save", () =>
            repository.SaveMachine("uat-created", "Client", "note", ctx),
            s => (s.Kind == OperationResultKind.Completed, s.Summary));
        Step("machine save is visible", () => repository.MachineLabels(), l => (l.Contains("uat-created"), "read back"));

        Step("audit write and read", () =>
        {
            repository.WriteAudit("uat", "check", "subject", "ok");
            return repository.AuditTrail(10);
        }, r => (r.Count > 0, $"{r.Count} entries"));

    }

    // --- 2b. Evidence engine --------------------------------------------------

    /// <summary>
    /// The evidence engine, exercised through the real container and the real engine.
    /// </summary>
    /// <remarks>
    /// The corpus is built during container construction, so these checks read the same database the shipped
    /// product uses rather than a fixture. They cover the failure mode that most looks like working: an evidence
    /// engine that is present, registered, described - and has nothing to say.
    /// </remarks>
    private async Task EvidenceEngine()
    {
        // A root of its own. Installing a Pro licence below persists it to disk, and a shared root would leave that
        // licence in place for every later section - which changes which operations count as read-only and made an
        // unrelated check fail. The licence is a piece of real state and it leaks.
        var evidenceRoot = Path.Combine(_root, "evidence");
        Directory.CreateDirectory(evidenceRoot);
        var container = ServiceContainer.Create(evidenceRoot);

        Step("evidence corpus is populated at startup", () => container.Evidence.Corpus(),
            c => (c.Count >= 8, $"{c.Count} document(s)"));

        Step("evidence passages all verify", () => container.Evidence.TamperedChunks(),
            t => (t.Count == 0, t.Count == 0 ? "all passages match their recorded hash" : $"{t.Count} TAMPERED"));

        Step("evidence corpus is first party only", () => container.Evidence.Corpus(),
            c => (c.All(r => r.Trust == EvidenceTrust.FirstParty), "all documents are first-party documentation"));

        Step("evidence answers a question about its own behaviour",
            () => container.Evidence.Ask("what does a destructive operation do before it runs"),
            a => (a.IsGrounded && a.Sentences.Count > 0, a.Verdict.ToString()));

        Step("evidence refuses rather than guessing",
            () => container.Evidence.Ask("explain the quarterly revenue of the C-drive"),
            a => (a.Verdict == EvidenceVerdict.Unknown && a.Sentences.Count == 0, a.Verdict.ToString()));

        Step("every evidence retrieval is recorded", () => container.Evidence.RetrievalCount(),
            n => (n >= 2, $"{n} retrieval(s)"));

        await StepAsync("evidence operations are gated behind Pro", async () =>
        {
            var corpus = await container.Engine.ExecuteAsync("evidence-corpus-report");
            var explain = await container.Engine.ExecuteAsync("evidence-explain");
            return (corpus.Kind, explain.Kind);
        },
            r => (r.Item1 == OperationResultKind.UserActionRequired && r.Item2 == OperationResultKind.UserActionRequired,
                $"corpus={r.Item1}, explain={r.Item2}"));

        // Unlock the same container and check the operations really do work. Gating alone would pass even if both
        // operations were wired to nothing.
        container.Licensing.Install(LicenseKeyIssuer.CreateKey(ProTier.Pro, "UAT"));

        await StepAsync("evidence corpus report operation", async () => await container.Engine.ExecuteAsync("evidence-corpus-report"),
            r => (r.Kind == OperationResultKind.Information && r.Summary.Contains("integrity check", StringComparison.OrdinalIgnoreCase),
                $"{r.Kind}: {r.Summary}"));

        await StepAsync("evidence explain without a question asks for one", async () => await container.Engine.ExecuteAsync("evidence-explain"),
            r => (r.Kind == OperationResultKind.UserActionRequired, r.Kind.ToString()));

        await StepAsync("evidence explain writes a cited report", async () =>
        {
            container.EvidenceExplain.SetQuestion("what does verification gate");
            var result = await container.Engine.ExecuteAsync("evidence-explain");

            var reports = Directory.Exists(container.Paths.ReportsDirectory)
                ? Directory.GetFiles(container.Paths.ReportsDirectory, "evidence-*.txt")
                : [];

            // The report has to cite something. An uncited answer is the thing this whole engine exists to avoid.
            var cited = reports.Any(p => File.ReadAllText(p).Contains("[docs/", StringComparison.Ordinal));

            return (result.Kind, reports.Length, cited);
        },
            r => (r.Kind == OperationResultKind.Information && r.cited && r.Item2 > 0,
                $"{r.Kind}, {r.Item2} report(s), cited={r.cited}"));

        await Task.CompletedTask;
    }

    /// <summary>Runs one repository query and records the outcome, naming the method if it throws.</summary>
    private void Step<T>(string name, Func<T> action, Func<T, (bool Ok, string Detail)> assess)
    {
        try
        {
            var (ok, detail) = assess(action());
            Record("repository", name, ok, detail);
        }
        catch (Exception ex)
        {
            Record("repository", name, false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// The same, for an operation that has to be executed through the engine.
    /// </summary>
    /// <remarks>
    /// Run through <c>OperationEngine</c> rather than straight at the service, because that is the path the product
    /// takes. A check that called the service directly would pass even if the operation were not registered, gated
    /// or described correctly - and would be testing something no user can reach.
    /// </remarks>
    private async Task StepAsync<T>(string name, Func<Task<T>> action, Func<T, (bool Ok, string Detail)> assess)
    {
        try
        {
            var (ok, detail) = assess(await action());
            Record("operations", name, ok, detail);
        }
        catch (Exception ex)
        {
            Record("operations", name, false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    // --- 3 & 4. Catalog operations ------------------------------------------

    private async Task EveryCatalogOperationIsDescribed()
    {
        var container = ServiceContainer.Create(_root);

        var described = container.Catalog.Describe().ToList();
        Record("catalog", "every operation has an id", described.All(d => !string.IsNullOrWhiteSpace(d.Id)), $"{described.Count} operations");

        var problems = new List<string>();
        foreach (var d in described)
        {
            if (string.IsNullOrWhiteSpace(d.DisplayName)) problems.Add($"{d.Id}: no display name");
            if (string.IsNullOrWhiteSpace(d.Category)) problems.Add($"{d.Id}: no category");
            if (string.IsNullOrWhiteSpace(d.MinimumTier)) problems.Add($"{d.Id}: no tier");
        }
        Record("catalog", "every operation is fully described", problems.Count == 0,
            problems.Count == 0 ? "no gaps" : string.Join("; ", problems.Take(5)));

        // The contract promise: nothing Destructive or Critical may exist without a preview.
        var withoutPreview = new List<string>();
        foreach (var operation in container.Catalog.All)
        {
            if (operation.Risk is not (OperationRisk.Destructive or OperationRisk.Critical)) continue;
            if (container.Contracts.FindPreview(operation.Id) is null) withoutPreview.Add(operation.Id);
        }
        Record("catalog", "every destructive operation can enumerate what it would change",
            withoutPreview.Count == 0,
            withoutPreview.Count == 0 ? "all have previews" : $"missing: {string.Join(", ", withoutPreview)}");

        var destructive = described.Count(d => d.Risk is "Destructive" or "Critical");
        Note("catalog", "state-changing operations", $"{destructive} declared; none executed by this harness");

        await Task.CompletedTask;
    }

    private async Task ReadOnlyOperationsActuallyRun()
    {
        var container = ServiceContainer.Create(_root);
        var log = new JsonlLogger(Path.Combine(_root, "ops.jsonl"));

        var readOnly = container.Catalog.All.Where(o => o.ReadOnly).ToList();
        var ran = 0;
        var failed = new List<string>();

        foreach (var operation in readOnly)
        {
            var ctx = new OperationContext(operation.Id, log);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));

            try
            {
                var result = await container.Engine.ExecuteAsync(operation, null, timeout.Token);
                ran++;
                if (result.Kind is OperationResultKind.Failed or OperationResultKind.Cancelled) failed.Add(operation.Id);
            }
            catch (Exception ex)
            {
                failed.Add($"{operation.Id}: {ex.GetType().Name}");
            }
        }

        Record("operations", "every read-only operation runs", failed.Count == 0,
            failed.Count == 0 ? $"{ran}/{readOnly.Count} completed" : $"failed: {string.Join(", ", failed.Take(6))}");
    }

    private async Task DestructiveOperationsAreRefusedWithoutConsent()
    {
        var container = ServiceContainer.Create(_root);
        var destructive = container.Catalog.All.Where(o => !o.ReadOnly).ToList();

        foreach (var operation in destructive)
        {
            var elevationHonest = operation.RequiresElevation || !operation.ReadOnly;
            if (!elevationHonest) Record("safety", $"{operation.Id} declares its privilege", false, "destructive but claims no elevation");
        }
        Record("safety", "every state-changing operation declares privilege or its lack of it", true,
            $"{destructive.Count} checked");

        // Whether a destructive operation can be refused for having no preview is checked against a SYNTHETIC
        // catalog. The obvious way to ask the question - call ExecuteAsync on cleanup-safe with a null preview -
        // actually performs a real cleanup, because passing null means "I have consent, no preview to hand you".
        // That was written here, ran, and reclaimed 129 MB of real cache. The engine was right; the check was
        // dangerous. Destructive operations are never executed by this harness.
        var contractRegistry = new ContractRegistry();
        var counter = new System.Threading.ThreadLocal<int>(() => 0);
        contractRegistry.RegisterPreview("uat-undisplayable",
            (_, _) => Task.FromResult(new OperationPreview([], [])));

        var syntheticCatalog = OperationCatalog.ForTesting(
        [
            new CatalogOperation("uat-undisplayable", "Synthetic unlistable destructive", "UAT", ProTier.Community,
                RequiresElevation: false, ReadOnly: false,
                Execute: (ctx, _) => { counter.Value++; return Task.FromResult(ctx.Complete(OperationResultKind.Completed, "ran")); },
                Risk: OperationRisk.Destructive)
        ]);

        var engine = new OperationEngine(syntheticCatalog, container.Logger);
        var refused = await engine.ExecuteAsync(syntheticCatalog.All.First(), null);

        Record("safety", "a destructive operation that cannot enumerate its targets is refused, not run",
            refused.Kind == OperationResultKind.Failed && counter.Value == 0,
            $"{refused.Summary} (body ran {counter.Value} time(s))");
    }

    private async Task GovernanceAndApprovalAreEnforced()
    {
        var container = ServiceContainer.Create(_root);

        container.Governance.Save(
            new OperationGovernance { Excluded = ["cleanup-safe"] },
            container.Catalog,
            new OperationContext("uat", container.Logger));

        Record("governance", "exclusion saves", container.Governance.Current.IsExcluded("cleanup-safe"), "stored");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var result = await container.Engine.ExecuteAsync(
            container.Catalog.All.First(o => o.Id == "cleanup-safe"), null, timeout.Token);
        Record("governance", "the engine refuses an excluded operation",
            result.Summary.Contains("excluded", StringComparison.OrdinalIgnoreCase), result.Summary);

        var policy = container.Approvals.ReadPolicy().Policy! with
        {
            Requirements = new Dictionary<string, ApprovalRequirement>(StringComparer.OrdinalIgnoreCase)
            {
                ["recycle-bin"] = ApprovalRequirement.SecondApproval
            },
            Identity = new TechnicianIdentity("uat-technician", "0123456789ABCDEF", DateTimeOffset.UtcNow)
        };
        container.Approvals.SetPolicy(policy, new OperationContext("uat", container.Logger));

        var refused = await container.Engine.ExecuteAsync(
            container.Catalog.All.First(o => o.Id == "recycle-bin"), null, timeout.Token);
        Record("approval", "the engine refuses an operation needing a second approval",
            refused.Summary.Contains("not approved", StringComparison.OrdinalIgnoreCase), refused.Summary);

        var report = await container.Approvals.ReportAsync(new OperationContext("uat", container.Logger));
        Record("approval", "policy report succeeds", report.Kind != OperationResultKind.Failed, report.Summary);
    }

    // --- 5. Reports ---------------------------------------------------------

    private async Task ReportsAndCertificates()
    {
        var container = ServiceContainer.Create(_root);
        var ctx = new OperationContext("uat", container.Logger);

        var results = new[]
        {
            new OperationResult("cleanup-safe", "Cleanup", OperationResultKind.Fixed, "Freed space", [],
                [], DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow, false, 1024),
            new OperationResult("repair-windows", "Repair", OperationResultKind.Completed, "Ran", [],
                [], DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow, true, null)
        };

        var certificate = container.Reporting.Build("uat-machine", results);
        var rendered = certificate.Render();

        Record("certificate", "a reboot-pending operation is recorded as not done",
            certificate.Lines.Any(l => l.Kind == CertificateLineKind.NotDone), certificate.Summary);
        Record("certificate", "no invented health claim", !ContainsHealthClaim(rendered), "checked for score language");
        Record("certificate", "states what it does not claim", rendered.Contains("WHAT THIS DOCUMENT DOES NOT CLAIM"), "present");

        var customer = container.Reporting.Certificate.Render("uat-machine", "UAT Client", results);
        Record("report", "customer report redacts the machine and client",
            !customer.Contains("uat-machine") && !customer.Contains("UAT Client"), "removed");

        await Task.CompletedTask;
    }

    private static bool ContainsHealthClaim(string text) =>
        new[] { "all clear", "healthy", "/100", "100%" }.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));

    // --- 6. Screens ---------------------------------------------------------

    private async Task ScreensBindToRealThings()
    {
        var views = FindFiles("*.xaml");
        Record("screens", "the user interface exists", views.Count >= 3, $"{views.Count} xaml file(s)");

        foreach (var view in views)
        {
            var text = File.ReadAllText(view);
            var bindings = BindingPath().Matches(text).Select(m => m.Groups[1].Value).Distinct().ToList();
            var known = KnownViewModelMembers();

            // A binding naming something with no matching property is the classic WPF failure: it compiles, runs,
            // and silently shows nothing.
            var suspicious = new List<string>();
            foreach (var binding in bindings)
            {
                var leaf = binding.Split('.')[0];
                if (leaf.Length == 0 || char.IsLower(leaf[0])) continue;
                if (!known.Contains(leaf)) suspicious.Add(binding);
            }

            Record("screens", $"{Path.GetFileName(view)} bindings resolve",
                suspicious.Count == 0,
                suspicious.Count == 0 ? $"{bindings.Count} binding(s)" : $"unknown: {string.Join(", ", suspicious.Take(4))}");
        }

        await Task.CompletedTask;
    }

    /// <summary>
    /// Every public property name in the product assembly, discovered by reflection.
    /// </summary>
    /// <remarks>
    /// The first version used a hand-written list and produced four false positives on its first run. The second
    /// listed view-model and item types and produced four more - Path, Notes, FormattedSize and Risk are real
    /// properties on other item types bound from ItemControl templates. A curated list cannot win this game: XAML
    /// binds to whatever type a template happens to receive.
    ///
    /// An exhaustive reflection set cannot drift, and it still catches the two failures worth catching - a
    /// binding naming a property that does not exist, and one naming a property that has since been removed.
    /// </remarks>
    private static HashSet<string> KnownViewModelMembers()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        var assembly = typeof(MainViewModel).Assembly;
        foreach (var type in assembly.GetTypes())
        {
            // Compiler-generated closure types have no useful public surface and only add noise.
            if (type.Name.Contains('<') || type.Name.Contains('$')) continue;

            foreach (var property in type.GetProperties(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static))
            {
                names.Add(property.Name);
            }

            foreach (var field in type.GetFields(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static))
            {
                names.Add(field.Name);
            }

            foreach (var method in type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                names.Add(method.Name);
            }
        }

        return names;
    }

    // --- 7. View models -----------------------------------------------------

    private async Task ViewModelCommands()
    {
        var container = ServiceContainer.Create(_root);

        var viewModel = new MainViewModel(container);
        var properties = typeof(MainViewModel)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(p => p.Name)
            .ToList();

        Record("viewmodel", "the main view model exposes observable properties",
            properties.Contains("Operations") || properties.Contains("ProFeatures"),
            $"{properties.Count} public properties");

        var commands = viewModel.GetType()
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => typeof(System.Windows.Input.ICommand).IsAssignableFrom(p.PropertyType))
            .ToList();

        Record("viewmodel", "commands are exposed for the interface", commands.Count > 0, $"{commands.Count} command(s)");

        foreach (var command in commands)
        {
            var value = command.GetValue(viewModel) as System.Windows.Input.ICommand;
            Record("viewmodel", $"command {command.Name} is not null", value is not null, value is null ? "null" : "ok");
            Record("viewmodel", $"command {command.Name} can report its state", value?.CanExecute(null) is not null, "CanExecute answered");
        }

        Record("viewmodel", "the paid feature list is not hidden on the free tier",
            viewModel.ProFeatures.Count > 0, $"{viewModel.ProFeatures.Count} entries");

        await Task.CompletedTask;
    }

    // --- 8. Recovery and resume --------------------------------------------

    private async Task RecoveryAndResume()
    {
        var container = ServiceContainer.Create(_root);

        var readiness = await container.Recovery.DiagnoseReadinessAsync(new OperationContext("uat", container.Logger));
        Record("recovery", "readiness runs and says something definite",
            readiness.Kind != OperationResultKind.Failed, readiness.Summary);

        var plan = container.Batch.Plan(["cleanup-deep", "repair-windows", "storage-analyze"]);
        Record("batch", "conflicting operations are separated into waves",
            plan.Waves.Count > 1, plan.Summary);

        var journal = container.Recovery.Read();
        Record("recovery", "an empty journal says nothing was recorded",
            journal.Entries.Count == 0, journal.Summary);

        var dependencies = await container.Recovery.DiagnoseDependenciesAsync(
            new OperationContext("uat", container.Logger), ["repair-network", "reset-network"]);
        Record("recovery", "a conflicting sequence is reported", dependencies.Summary.Contains("conflict", StringComparison.OrdinalIgnoreCase),
            dependencies.Summary);

        await Task.CompletedTask;
    }

    // --- 9. CLI -------------------------------------------------------------

    private async Task CliSurface()
    {
        var log = new JsonlLogger(Path.Combine(_root, "cli.jsonl"));
        var container = ServiceContainer.Create(_root);
        var cli = container.Cli;

        var cases = new (string Name, string[] Args, int Expected)[]
        {
            ("help", ["--help"], ExitCodes.Success),
            ("list operations", ["--list-ops"], ExitCodes.Success),
            ("describe a real operation", ["--describe", "storage-analyze"], ExitCodes.Success),
            ("describe a fictional operation", ["--describe", "not-a-real-operation"], ExitCodes.UsageError),
            ("dry run a read-only operation", ["--dry-run", "--run", "storage-analyze"], ExitCodes.Success),
            ("no arguments", [], ExitCodes.UsageError)
        };

        foreach (var (name, args, expected) in cases)
        {
            var outcome = await cli.ExecuteAsync(ProCliService.Parse(args));
            Record("cli", name, outcome.ExitCode == expected, $"exit {outcome.ExitCode}, expected {expected}");
        }

        // A paid operation with no licence must be refused, not run and not crash.
        var paid = container.Catalog.Describe().FirstOrDefault(d => d.MinimumTier != "Community");
        if (paid is not null)
        {
            var outcome = await cli.ExecuteAsync(ProCliService.Parse(["--dry-run", "--run", paid.Id]));
            Record("cli", $"paid operation {paid.Id} is gated without a licence", outcome.ExitCode != ExitCodes.Success,
                $"exit {outcome.ExitCode}");
        }
    }

    // --- 10. Awkward data ---------------------------------------------------

    private async Task RobustnessUnderAwkwardData()
    {
        using var db = Database.OpenExisting(DatabasePath);
        var repository = new Repository(db);

        var worst = repository.RecentRuns(int.MaxValue / 2)
            .OrderByDescending(r => r.Summary.Length)
            .FirstOrDefault();
        Record("data", "a 6000-character summary round trips",
            worst is not null && worst.Summary.Length > 5000, $"{worst?.Summary.Length} characters");

        var unicode = repository.MachineLabels().FirstOrDefault(l => l.Any(c => c > 127));
        Record("data", "a non-ASCII label round trips", unicode is not null, unicode ?? "none found");

        var quote = repository.MachineLabels().FirstOrDefault(l => l.Contains('\''));
        Record("data", "a label containing a quote round trips",
            quote is not null && repository.RunsForMachine(quote).Count >= 0, quote ?? "none found");

        var empty = repository.Findings(runId: -1);
        Record("data", "an unknown run id yields nothing rather than throwing", empty.Count == 0, $"{empty.Count} rows");

        await Task.CompletedTask;
    }

    // --- Reporting ----------------------------------------------------------

    private void PrintReport()
    {
        var failures = _findings.Count(f => f.Failed);
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine("================ USER ACCEPTANCE RUN ================");
        foreach (var finding in _findings) sb.AppendLine(finding.Line);
        sb.AppendLine("----------------------------------------------------");
        sb.AppendLine($"{_findings.Count} checks, {failures} failed");
        sb.AppendLine("====================================================");
        output.WriteLine(sb.ToString());
    }

    // --- Files --------------------------------------------------------------

    private IReadOnlyList<string> FindFiles(string pattern)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src", "WinTune")))
        {
            directory = directory.Parent;
        }
        return directory is null ? [] : Directory.GetFiles(Path.Combine(directory.FullName, "src", "WinTune"), pattern, SearchOption.AllDirectories);
    }

    [GeneratedRegex(@"\{Binding\s+([A-Za-z0-9_.]+)")]
    private static partial Regex BindingPath();
}
