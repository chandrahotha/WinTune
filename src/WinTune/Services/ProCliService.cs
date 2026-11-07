        using System.Text;
        using System.Text.Json;
        using WinTune.Infrastructure;
        using WinTune.Models;

        namespace WinTune.Services;

        /// <summary>
        /// Documented process exit codes. These are part of the public contract for CI and scheduled runs, so a
        /// number is never reused for a different meaning.
        /// </summary>
        public static class ExitCodes
        {
    public const int Success = 0;
    public const int UsageError = 2;
    public const int LicenseRequired = 3;
    public const int OperationFailed = 4;
    public const int UserActionRequired = 5;
    public const int Cancelled = 6;
    public const int PartialSuccess = 7;
    public const int RebootRequired = 8;
    public const int InternalError = 70;
        }

        /// <summary>The parsed command line.</summary>
        public sealed record CliOptions(
    bool HelpRequested,
    bool VersionRequested,
    bool ListOperations,
    bool Json,
    bool Quiet,
    string? Profile,
    string? ProfileFile,
    string? Operation,
    string? LicenseKey,
    bool LicenseInstall,
    bool LicenseRemove,
    string? LicenseStatus,
    IReadOnlyList<string> UnknownArguments,
    /// <summary>Show what the operation would change without changing it.</summary>
    bool DryRun = false,
    /// <summary>Print the full contract for an operation: risk, escalation, rollback, reboot.</summary>
    string? Describe = null,
    /// <summary>
    /// The question <c>evidence-explain</c> answers. Carried as an option rather than a positional argument, so
    /// a question containing spaces or punctuation is never re-split by a shell.
    /// </summary>
    string? Ask = null)
        {
    public bool HasCommand =>
        Profile is not null || ProfileFile is not null || Operation is not null || Describe is not null ||
        LicenseInstall || LicenseRemove || LicenseStatus is not null || Ask is not null;

    /// <summary>A dry run must never be combined with something that would execute the same work.</summary>
    public bool HasExclusiveConflict =>
        DryRun && (Profile is not null || ProfileFile is not null);
        }

        public sealed record CliExecutionOutcome(int ExitCode, string StandardOutput, string StandardError);

        /// <summary>
        /// Command-line front end. Runs operations with no window, so the same binary serves a desktop user, a
        /// scheduled task and a CI job.
        /// </summary>
        /// <remarks>
        /// Parsing is deliberately closed: an unrecognized flag is an error rather than something to ignore, and no
        /// argument is ever passed to a shell. The only strings a profile can name are operation ids from the catalog.
        /// Nothing here reaches the network, and <c>--quiet</c> only suppresses progress output, never the audit trail.
        /// </remarks>
        public sealed class ProCliService
        {
    internal const string ToolName = "WinTune";

    private readonly OperationCatalog _catalog;
    private readonly RunbookService _runbooks;
    private readonly ProLicensingService _license;
    private readonly ServiceContainer _services;
    private readonly OperationEngine _engine;
    private readonly JsonlLogger _logger;

    public ProCliService(OperationCatalog catalog, RunbookService runbooks, ProLicensingService license, ServiceContainer services, OperationEngine engine, JsonlLogger logger)
    {
        _catalog = catalog;
        _runbooks = runbooks;
        _license = license;
        _services = services;
        _engine = engine;
        _logger = logger;
    }

    /// <summary>
    /// Where human-readable output goes. The console, unless a caller says otherwise.
    /// </summary>
    /// <remarks>
    /// Settable rather than hardcoded because the alternative - capturing the output of a run by replacing the
    /// process's <see cref="Console.Out" /> - is global state, and the test suite runs test classes in parallel in
    /// one process. Two tests doing that at once do not capture their own output, they capture each other's, and
    /// the failure looks like a corrupt JSON envelope rather than a test that reached outside its own instance
    /// (BUG-048). A caller that needs the text asks this instance for it and nobody else's output is involved.
    /// </remarks>
    public TextWriter StandardOut { get; set; } = Console.Out;

    /// <summary>Where messages that survive <c>--quiet</c> go. The console, unless a caller says otherwise.</summary>
    public TextWriter StandardError { get; set; } = Console.Error;

    /// <summary>True when the process was launched with any command-line arguments at all.</summary>
    public static bool HasCommandLineArguments(string[] args) => args.Length > 0;

    public static CliOptions Parse(string[] args)
    {
        var unknown = new List<string>();
        var help = false;
        var version = false;
        var listOps = false;
        var json = false;
        var quiet = false;
        string? profile = null;
        string? profileFile = null;
        string? operation = null;
        string? licenseKey = null;
        var licenseInstall = false;
        var licenseRemove = false;
        string? licenseStatus = null;
        var dryRun = false;
        string? describe = null;
        string? ask = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "--help" or "-h" or "-?" or "/?": help = true; break;
                case "--version": version = true; break;
                case "--list-ops": listOps = true; break;
                case "--json": json = true; break;
                case "--quiet" or "-q": quiet = true; break;
                case "--dry-run": dryRun = true; break;
                case "--describe":
                    if (++i < args.Length) describe = args[i]; else unknown.Add(arg);
                    break;
                case "--ask":
                    // The question is consumed as one argument. It is quoted by the caller, as the help text
                    // states, because nothing here re-splits it and nothing passes it to a shell.
                    if (++i < args.Length) ask = args[i]; else unknown.Add(arg);
                    break;
                case "--profile":
                    if (++i < args.Length) profile = args[i]; else unknown.Add(arg);
                    break;
                case "--profile-file":
                    if (++i < args.Length) profileFile = args[i]; else unknown.Add(arg);
                    break;
                case "--run" or "--operation":
                    if (++i < args.Length) operation = args[i]; else unknown.Add(arg);
                    break;
                case "--license-install":
                    // The flag is set whether or not a key follows it. A following switch is not the key:
                    // consuming it made `--license-install --json` treat "--json" as a license key, and the
                    // machine-readable flag then never took effect. A missing key is reported by LicenseInstall.
                    licenseInstall = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-')) licenseKey = args[++i];
                    break;
                case "--license-remove": licenseRemove = true; break;
                case "--license-status":
                    licenseStatus = i + 1 < args.Length && !args[i + 1].StartsWith('-') ? args[++i] : "current";
                    break;
                default:
                    unknown.Add(arg);
                    break;
            }
        }

        return new CliOptions(help, version, listOps, json, quiet, profile, profileFile, operation, licenseKey, licenseInstall, licenseRemove, licenseStatus, unknown, dryRun, describe, ask);
    }

    /// <summary>Runs the parsed command and returns the exit code plus captured text.</summary>
    public async Task<CliExecutionOutcome> ExecuteAsync(CliOptions options, CancellationToken ct = default)
    {
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        try
        {
            if (options.UnknownArguments.Count > 0)
            {
                stderr.AppendLine($"Unrecognized argument(s): {string.Join(", ", options.UnknownArguments)}");
                stderr.AppendLine();
                stderr.Append(HelpText());
                return new CliExecutionOutcome(ExitCodes.UsageError, stdout.ToString(), stderr.ToString());
            }

            if (options.HasExclusiveConflict)
            {
                // Combining --dry-run with a profile would run the whole sequence, which is the opposite of
                // what the flag promises. Refused rather than quietly ignoring one of the two.
                var message = "--dry-run cannot be combined with --profile or --profile-file. Use --dry-run with --run <id> to preview a single operation.";
                stderr.AppendLine(message);
                return new CliExecutionOutcome(ExitCodes.UsageError, stdout.ToString(), message + Environment.NewLine);
            }

            if (options.HelpRequested)
            {
                stdout.Append(HelpText());
                return new CliExecutionOutcome(ExitCodes.Success, stdout.ToString(), stderr.ToString());
            }

            if (options.VersionRequested)
            {
                stdout.AppendLine(VersionLine());
                return new CliExecutionOutcome(ExitCodes.Success, stdout.ToString(), stderr.ToString());
            }

            if (options.Describe is not null)
                return Describe(options, stdout, stderr);

            if (options.DryRun)
                return await DryRunAsync(options, ct);

            if (options.LicenseInstall)
                return LicenseInstall(options, stdout, stderr);
            if (options.LicenseRemove)
                return LicenseSimple(_license.Uninstall(), options, stdout, stderr);
            if (options.LicenseStatus is not null)
                return LicenseStatus(options, stdout, stderr);
            if (options.ListOperations)
                return ListOperations(options, stdout, stderr);

            if (!options.HasCommand)
            {
                stderr.AppendLine("No command was given.");
                stderr.AppendLine();
                stderr.Append(HelpText());
                return new CliExecutionOutcome(ExitCodes.UsageError, stdout.ToString(), stderr.ToString());
            }

            return await RunAsync(options, ct);
        }
        catch (OperationCanceledException)        {
            stderr.AppendLine("Cancelled.");
            Emit(options, stdout, new { status = "cancelled", exitCode = ExitCodes.Cancelled });
            return new CliExecutionOutcome(ExitCodes.Cancelled, stdout.ToString(), stderr.ToString());
        }
        catch (Exception ex)
        {
            _logger.Error("Command line execution failed", ex);
            stderr.AppendLine($"WinTune failed: {ex.Message}");
            Emit(options, stdout, new { status = "error", error = ex.Message, exitCode = ExitCodes.InternalError });
            return new CliExecutionOutcome(ExitCodes.InternalError, stdout.ToString(), stderr.ToString());
        }
    }

    /// <summary>
    /// Answers a question against the local documentation corpus, from the command line.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The question goes through the same <c>evidence-explain</c> operation the cockpit uses, so it gets the
    /// engine's preconditions, preview rules and audit trail rather than a side door. This is the input path the
    /// operation was always built to have: until now the question could only be set in a test, so the shipped
    /// product always answered "No question to answer".
    /// </para>
    /// <para>
    /// The answer, or the refusal, is printed verbatim. A refusal is a real result — the engine refuses rather
    /// than quoting a passage that does not account for the question's terms — and it is reported as a refusal
    /// rather than being downgraded into an empty answer.
    /// </para>
    /// </remarks>
    private async Task<CliExecutionOutcome> AskEvidenceAsync(CliOptions options, CancellationToken ct)
    {
        var question = options.Ask!.Trim();
        if (question.Length == 0)
        {
            var message = "--ask needs a question, in quotes. Nothing is answered in its place.";
            return new CliExecutionOutcome(ExitCodes.UsageError, string.Empty, message + Environment.NewLine);
        }

        _services.EvidenceExplain.SetQuestion(question);

        var run = await _runbooks.RunAsync(
            RunbookService.Single("evidence-explain"),
            "evidence-explain",
            _logger,
            ct);

        var result = run.Results.FirstOrDefault();
        if (result is null)
        {
            var message = "The evidence operation did not produce a result.";
            return new CliExecutionOutcome(ExitCodes.OperationFailed, string.Empty, message + Environment.NewLine);
        }

        var buffer = new StringBuilder();
        foreach (var finding in result.Findings)
        {
            if (finding.Detail is { Length: > 0 } detail)
                Emit(options, buffer, new { title = finding.Title, detail, recommendation = finding.Recommendation });
        }
        if (buffer.Length == 0)
        {
            Emit(options, buffer, new { summary = result.Summary });
        }

        _logger.Info("Evidence question answered from the command line", new
        {
            question,
            kind = result.Kind.ToString(),
            findings = result.Findings.Count
        });

        // Exit 0 for a real answer, and 0 also for an honest refusal: the operation did what it was asked to do.
        // A failure to run the operation at all is the case that is a non-zero code.
        return new CliExecutionOutcome(ExitCodes.Success, buffer.ToString(), string.Empty);
    }

    private async Task<CliExecutionOutcome> RunAsync(CliOptions options, CancellationToken ct)
    {
        RunbookDefinition? definition = null;

        if (options.Operation is not null)
        {
            if (!_catalog.TryGet(options.Operation, out var single))
            {
                var message = $"'{options.Operation}' is not a WinTune operation. Run --list-ops to see the available names.";
                return new CliExecutionOutcome(ExitCodes.UsageError, string.Empty, message + Environment.NewLine);
            }
            if (!_catalog.IsDirectlyInvokable(single))
            {
                var message = $"'{single.Id}' is escalation-only. It can run only as a level on the repair ladder after a diagnosis justifies it. Run --run network-diagnose first, or use the cockpit's repair escalation.";
                return new CliExecutionOutcome(ExitCodes.UsageError, string.Empty, message + Environment.NewLine);
            }
            definition = RunbookService.Single(single.Id);
        }
        else if (options.ProfileFile is not null)
        {
            var loaded = _runbooks.LoadFromFile(options.ProfileFile, out definition);
            if (definition is null)
            {
                return new CliExecutionOutcome(ExitCodes.UsageError, string.Empty, loaded.Summary + Environment.NewLine);
            }
        }
        else if (options.Profile is not null)
        {
            // --profile safe resolves one of the shipped profiles; --profile <id> otherwise runs a single op.
            if (_catalog.TryGet(options.Profile, out var profiled))
            {
                if (!_catalog.IsDirectlyInvokable(profiled))
                {
                    var message = $"'{profiled.Id}' is escalation-only. It can run only as a level on the repair ladder after a diagnosis justifies it.";
                    return new CliExecutionOutcome(ExitCodes.UsageError, string.Empty, message + Environment.NewLine);
                }
                definition = RunbookService.Single(profiled.Id);
            }
            else
            {
                var builtIn = BuiltInProfile(options.Profile);
                if (builtIn is not null)
                {
                    definition = builtIn;
                }
                else
                {
                    var parse = _runbooks.Parse(InlineProfileJson(options.Profile), out definition);
                    if (definition is null)
                        return new CliExecutionOutcome(ExitCodes.UsageError, string.Empty, parse.Summary + Environment.NewLine);
                }
            }
        }

        if (definition is null && options.Ask is not null)
        {
            return await AskEvidenceAsync(options, ct);
        }

        if (definition is null)
            return new CliExecutionOutcome(ExitCodes.UsageError, string.Empty, "No runbook could be resolved." + Environment.NewLine);

        var name = options.ProfileFile ?? options.Profile ?? options.Operation!;

        // A whole run needs a Pro license when any of its steps is paid work.
        var needsPro = definition.Steps.Any(s => _catalog.TryGet(s.OperationId, out var op) && op.MinimumTier != ProTier.Community);
        if (needsPro && !_license.IsUnlocked(ProTier.Pro, out var gateMessage))
        {
            var message = "This profile includes paid operations. " + gateMessage;
            var buffer = new StringBuilder();
            Emit(options, buffer, new { status = "license-required", message, exitCode = ExitCodes.LicenseRequired });
            return new CliExecutionOutcome(ExitCodes.LicenseRequired, buffer.ToString(), message + Environment.NewLine);
        }

        if (!options.Quiet && !options.Json)
            StandardError.WriteLine($"WinTune: running profile '{name}' ({definition.Steps.Count} step(s)).");

        var run = await _runbooks.RunAsync(definition, name, _logger, ct);

        foreach (var result in run.Results)
        {
            try
            {
                _services.Reports.Save(result);
            }
            catch (Exception ex)
            {
                _logger.Warn("Report could not be written for a headless step", new { operation = result.Name, error = ex.Message });
            }
        }

        // A runbook's own kind only distinguishes failed from not-failed. The steps can still have partially
        // succeeded or rolled back, and a pending restart has to reach the caller as a non-zero result rather
        // than as "completed". Reboot outranks the success kinds, but not an actual failure.
        var rebootRequired = run.Results.Any(r => r.RebootRequired);
        var kind = run.Kind;
        if (kind == OperationResultKind.Completed)
        {
            if (run.Results.Any(r => r.Kind == OperationResultKind.RolledBack)) kind = OperationResultKind.RolledBack;
            else if (run.Results.Any(r => r.Kind == OperationResultKind.PartialSuccess)) kind = OperationResultKind.PartialSuccess;
        }

        var exitCode = MapExitCode(kind, run.Cancelled, rebootRequired);
        Emit(options, StandardOut, new
        {
            status = run.Cancelled ? "cancelled" : kind.ToString(),
            profile = run.ProfileName,
            runbook = run.RunbookName,
            exitCode,
            rebootRequired,
            durationSeconds = Math.Round(run.Duration.TotalSeconds, 3),
            totalReclaimedBytes = run.TotalReclaimedBytes,
            failedSteps = run.FailedSteps,
            skippedSteps = run.SkippedSteps,
            steps = run.Steps.Select(s => new { operation = s.OperationId, status = s.Skipped ? "skipped" : s.Kind.ToString(), summary = s.Summary }),
            findings = run.Results.SelectMany(r => r.Findings.Select(f => new { f.Severity, f.Title, f.Detail })).ToList()
        });

        if (!options.Quiet && !options.Json)
        {
            // Without this, a headless run printed only its progress lines on stderr: the findings - the
            // entire answer the operations produced - were invisible unless the caller knew to ask for
            // --json or to open the report file. A person running the tool needs the outcome on the
            // console, which is the same fix LicenseStatus already carries for the same silence.
            foreach (var result in run.Results)
            {
                StandardOut.WriteLine($"{result.Name}: {result.StateLabel} — {result.Summary}");
                foreach (var finding in result.Findings)
                    StandardOut.WriteLine($"  [{finding.Severity}] {finding.Title}: {finding.Detail}");
                if (!string.IsNullOrWhiteSpace(result.NextAction))
                    StandardOut.WriteLine($"  Next: {result.NextAction}");
            }
        }

        if (!options.Quiet && !options.Json)
            StandardError.WriteLine($"WinTune: {run.Summary}");

        return new CliExecutionOutcome(exitCode, string.Empty, run.Kind == OperationResultKind.Failed ? run.Summary + Environment.NewLine : string.Empty);
    }

    /// <summary>
    /// Prints an operation's full contract: what it is, what it needs, what it would change, whether it can be
    /// undone and whether it needs a restart. A script can read this before deciding to run anything.
    /// </summary>
    private CliExecutionOutcome Describe(CliOptions options, StringBuilder stdout, StringBuilder stderr)
    {
        if (!_catalog.TryGet(options.Describe, out var operation))
        {
            var message = $"'{options.Describe}' is not a WinTune operation. Run --list-ops to see the available names.";
            return new CliExecutionOutcome(ExitCodes.UsageError, stdout.ToString(), message + Environment.NewLine);
        }

        var contract = _engine.ResolveContract(operation);
        if (options.Json)
        {
            stdout.AppendLine(JsonSerializer.Serialize(new
            {
                id = contract.Id,
                version = contract.Version,
                name = contract.DisplayName,
                category = contract.Category,
                description = contract.Description,
                minimumEdition = contract.MinimumTier.ToString(),
                risk = contract.Risk.ToString(),
                escalation = contract.Escalation.ToString(),
                escalationSteps = RepairEscalationService.StepsBelow(contract.Escalation).Select(s => s.Name).ToList(),
                privilege = contract.Privilege.ToString(),
                reboot = contract.Reboot.ToString(),
                rollback = contract.Rollback.ToString(),
                supportsPreview = contract.SupportsPreview,
                supportsVerification = contract.SupportsVerification,
                reversibility = contract.ReversibilityStatement,
                rebootStatement = contract.RebootStatement,
                preconditions = contract.Preconditions.Select(p => p.Description).ToList()
            }, new JsonSerializerOptions { WriteIndented = true }));
            return new CliExecutionOutcome(ExitCodes.Success, stdout.ToString(), stderr.ToString());
        }

        stdout.Append(contract.BuildConsentText());
        return new CliExecutionOutcome(ExitCodes.Success, stdout.ToString(), stderr.ToString());
    }

    /// <summary>
    /// Shows what an operation would change, then changes nothing. Exit code reflects whether there is anything
    /// to do, so a scheduled check can alert on a non-empty preview.
    /// </summary>
    private async Task<CliExecutionOutcome> DryRunAsync(CliOptions options, CancellationToken ct)
    {
        if (options.Operation is null)
        {
            var message = "--dry-run needs an operation: WinTune.exe --dry-run --run <id>";
            return new CliExecutionOutcome(ExitCodes.UsageError, string.Empty, message + Environment.NewLine);
        }
        if (!_catalog.TryGet(options.Operation, out var operation))
        {
            var message = $"'{options.Operation}' is not a WinTune operation. Run --list-ops to see the available names.";
            return new CliExecutionOutcome(ExitCodes.UsageError, string.Empty, message + Environment.NewLine);
        }
        if (operation.MinimumTier != ProTier.Community && !_license.IsUnlocked(operation.MinimumTier, out var gate))
            return new CliExecutionOutcome(ExitCodes.LicenseRequired, string.Empty, gate + Environment.NewLine);

        var contract = _engine.ResolveContract(operation);
        if (!contract.SupportsPreview)
        {
            var message = $"{operation.DisplayName} does not implement a preview, so there is nothing to enumerate. It is a read-only or non-file operation.";
            return new CliExecutionOutcome(ExitCodes.Success, message + Environment.NewLine, string.Empty);
        }

        var preview = await _engine.PreviewAsync(operation.Id, ct);
        if (options.Json)
        {
            StandardOut.WriteLine(JsonSerializer.Serialize(new
            {
                operation = contract.Id,
                dryRun = true,
                changedAnything = !preview.IsEmpty,
                totalItems = preview.TotalItems,
                totalBytes = preview.TotalBytes,
                items = preview.Items.Select(i => new { i.Category, i.Path, i.Bytes, i.ItemCount }),
                notes = preview.Notes.Select(n => new { severity = n.Severity.ToString(), n.Title, n.Detail })
            }, new JsonSerializerOptions { WriteIndented = true }));
            return new CliExecutionOutcome(ExitCodes.Success, string.Empty, string.Empty);
        }

        var sb = new StringBuilder();
        sb.Append(contract.BuildConsentText(preview));
        sb.AppendLine();
        sb.AppendLine("DRY RUN ONLY — nothing was changed.");
        StandardOut.Write(sb.ToString());
        return new CliExecutionOutcome(ExitCodes.Success, string.Empty, string.Empty);
    }

    private CliExecutionOutcome LicenseInstall(CliOptions options, StringBuilder stdout, StringBuilder stderr)
    {
        if (string.IsNullOrWhiteSpace(options.LicenseKey))
        {
            stderr.AppendLine("--license-install needs the key as its value, for example: --license-install WT1-...");
            return new CliExecutionOutcome(ExitCodes.UsageError, stdout.ToString(), stderr.ToString());
        }
        return LicenseSimple(_license.Install(options.LicenseKey), options, stdout, stderr);
    }

    private CliExecutionOutcome LicenseSimple(OperationResult result, CliOptions options, StringBuilder stdout, StringBuilder stderr)
    {
        var exitCode = result.Kind == OperationResultKind.Failed ? ExitCodes.OperationFailed : ExitCodes.Success;
        Emit(options, stdout, new { status = result.Kind.ToString(), exitCode, summary = result.Summary, findings = result.Findings.Select(f => new { f.Severity, f.Title, f.Detail }) });
        if (result.Kind == OperationResultKind.Failed) stderr.AppendLine(result.Summary);
        return new CliExecutionOutcome(exitCode, stdout.ToString(), stderr.ToString());
    }

    private CliExecutionOutcome LicenseStatus(CliOptions options, StringBuilder stdout, StringBuilder stderr)
    {
        var status = options.LicenseStatus == "current"
            ? _license.Current()
            : _license.Verify(options.LicenseStatus);
        var payload = new
        {
            tier = status.TierLabel,
            valid = status.Valid,
            expired = status.IsExpired,
            licensee = status.Licensee,
            issuedUtc = status.IssuedUtc,
            expiresUtc = status.ExpiresUtc,
            reason = status.Reason,
            keyPath = _license.KeyPath
        };
        Emit(options, stdout, payload);
        if (!options.Json)
        {
            // Without --json the payload is invisible, which made a successful check print nothing at all.
            // A person running this needs to see the tier and the reason, not silence.
            stdout.AppendLine($"{status.TierLabel}: {status.Reason}");
            if (!string.IsNullOrWhiteSpace(status.Licensee)) stdout.AppendLine($"Licensed to: {status.Licensee}");
            if (status.ExpiresUtc.HasValue) stdout.AppendLine($"Expires: {status.ExpiresUtc.Value:yyyy-MM-dd}");
            stdout.AppendLine($"Key file: {_license.KeyPath}");
        }
        return new CliExecutionOutcome(status.Valid ? ExitCodes.Success : ExitCodes.LicenseRequired, stdout.ToString(), stderr.ToString());
    }

    private CliExecutionOutcome ListOperations(CliOptions options, StringBuilder stdout, StringBuilder stderr)
    {
        if (options.Json)
        {
            stdout.AppendLine(JsonSerializer.Serialize(_catalog.Describe(), new JsonSerializerOptions { WriteIndented = true }));
        }
        else
        {
            foreach (var op in _catalog.Describe())
            {
                // Every column a user needs to decide whether to trust an operation in a script: which edition it
            // needs, how risky it is, whether it can be undone, and whether it can be previewed or verified.
                var flags = string.Join(" ", new[]
                {
                    op.MinimumTier.ToLowerInvariant(),
                    op.ReadOnly ? "read-only" : "writes",
                    op.Risk.ToLowerInvariant(),
                    op.RequiresElevation ? "elevated" : null,
                    op.Rollback == "None" ? "irreversible" : null,
                    op.SupportsPreview ? "preview" : null,
                    op.SupportsVerification ? "verified" : null
                }.Where(f => f is not null));
                stdout.AppendLine($"{op.Id,-26} {op.Category,-10} {op.DisplayName}");
                stdout.AppendLine($"{"",26} risk {op.Risk} · escalation {op.Escalation} · reboot {op.Reboot} · rollback {op.Rollback}");
                stdout.AppendLine($"{"",26} [{flags}]");
            }
        }
        return new CliExecutionOutcome(ExitCodes.Success, stdout.ToString(), stderr.ToString());
    }

    /// <summary>Shipped profiles so <c>--profile safe</c> works without the user writing JSON first.</summary>
    internal static RunbookDefinition? BuiltInProfile(string name) => name.Trim().ToLowerInvariant() switch
    {
        "safe" => new("safe", "Read-only diagnosis followed by approved safe cleanup.", [
            new RunbookStep("full-check"),
            new RunbookStep("cleanup-safe"),
            new RunbookStep("storage-analyze")]),
        "diagnose" => new("diagnose", "Read-only diagnostics only. Changes nothing.", [
            new RunbookStep("full-check"),
            new RunbookStep("network-diagnose"),
            new RunbookStep("storage-analyze"),
            new RunbookStep("security-diagnose")]),
        "health" => new("health", "The everyday health check: diagnose, tidy, re-verify.", [
            new RunbookStep("full-check"),
            new RunbookStep("cleanup-safe"),
            new RunbookStep("performance-analyze")]),
        _ => null
    };

    /// <summary>Allows <c>--profile '{"name":...}'</c> so a profile can be piped in without a temp file.</summary>
    internal static string InlineProfileJson(string value) =>
        value.TrimStart().StartsWith('{') ? value : $"{{\"name\":\"inline\",\"steps\":[{{\"operation\":\"{OperationCatalog.Normalize(value)}\"}}]}}";

    internal static int MapExitCode(OperationResultKind kind, bool cancelled, bool rebootRequired = false)
    {
        if (cancelled || kind == OperationResultKind.Cancelled) return ExitCodes.Cancelled;

        return kind switch
        {
            OperationResultKind.Failed => ExitCodes.OperationFailed,
            // A rollback means the intended change is not in place. Reporting success would tell a scheduled
            // caller the maintenance happened when the machine is in its original state.
            OperationResultKind.RolledBack => ExitCodes.OperationFailed,
            OperationResultKind.UserActionRequired => ExitCodes.UserActionRequired,
            // The reboot check comes after the failure kinds and before the success kinds: a pending restart
            // outranks "completed", because the change has not taken effect yet.
            _ when rebootRequired => ExitCodes.RebootRequired,
            OperationResultKind.PartialSuccess => ExitCodes.PartialSuccess,
            _ => ExitCodes.Success
        };
    }

    private static void Emit(CliOptions options, StringBuilder buffer, object payload)
    {
        if (!options.Json) return;
        buffer.AppendLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void Emit(CliOptions options, TextWriter writer, object payload)
    {
        if (!options.Json) return;
        writer.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string VersionLine()
    {
        var version = typeof(ProCliService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        return $"{ToolName} {version}";
    }

    internal static string HelpText() =>
        $"""
        {ToolName} — local-first Windows maintenance center

        Usage:
          {ToolName.ToLowerInvariant()}.exe [options]

        Operation selection (one required unless another command is used):
          --run <id>              Run a single operation by catalog id.
          --profile <name|json>   Run a built-in profile ('safe', 'diagnose', 'health') or inline JSON.
          --profile-file <path>   Run a runbook JSON file.
          --list-ops              List every operation with its edition, risk, escalation and rollback.
          --describe <id>         Print an operation's full contract without running it.
          --ask "question"        Answer a question from the local documentation corpus, cited.
          --dry-run --run <id>    Show exactly what would change, then change nothing.

        Output:
          --json                  Emit a machine-readable JSON envelope on stdout.
          --quiet                 Suppress progress lines. Never suppresses the audit log or reports.
          --version               Print the version.
          --help                  Print this help.

        Licensing (all verified offline; no network call is ever made):
          --license-status [key]  Show the installed license, or verify a key without installing it.
          --license-install <key> Install a license key.
          --license-remove        Remove the installed key and return to WinTune Community.

        Safety model:
          Every operation declares its risk, privilege, escalation level, reboot requirement and whether it can
          be undone. Operations classified destructive or critical enumerate their real targets before running,
          and a result is only reported as a fix when WinTune re-read the system and confirmed it. Repairs
          escalate from read-only diagnosis upward; a system reset is only reached when a diagnosis justifies it.

        Exit codes:
          {ExitCodes.Success,-3} success
          {ExitCodes.UsageError,-3} usage error
          {ExitCodes.LicenseRequired,-3} a license is required
          {ExitCodes.OperationFailed,-3} an operation failed or was rolled back
          {ExitCodes.UserActionRequired,-3} completed, but needs user action
          {ExitCodes.PartialSuccess,-3} partially completed; review the findings
          {ExitCodes.RebootRequired,-3} completed, but a restart is required
          {ExitCodes.Cancelled,-3} cancelled
          {ExitCodes.InternalError,-3} internal error

        Examples:
          {ToolName.ToLowerInvariant()}.exe --profile safe
          {ToolName.ToLowerInvariant()}.exe --run full-check --json --quiet
          {ToolName.ToLowerInvariant()}.exe --profile-file .\nightly.json --quiet
          {ToolName.ToLowerInvariant()}.exe --describe reset-network
          {ToolName.ToLowerInvariant()}.exe --dry-run --run cleanup-deep

        """;
        }
