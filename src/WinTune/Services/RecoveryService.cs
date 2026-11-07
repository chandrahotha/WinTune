using System.Globalization;
using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One recovery capability, and whether this machine has it.</summary>
public sealed record RecoveryCapability(string Name, string State, bool Available, string Detail, string Remedy)
{
    /// <summary>
    /// True when the capability is missing in a way that would matter if the machine failed now.
    /// </summary>
    /// <remarks>
    /// A disabled capability is not the same as a healthy one: Windows RE boots fine with the recovery agent
    /// off, and the machine still works until the day it does not. Reporting "available" for a disabled agent
    /// would be a claim about the wrong thing.
    /// </remarks>
    public bool IsGap => !Available;
}

/// <summary>How this machine would fare a recovery right now.</summary>
public sealed record RecoveryReadinessReport(
    IReadOnlyList<RecoveryCapability> Capabilities,
    bool RestorePointServiceRunning,
    bool LastRestorePointKnown,
    DateTimeOffset? LastRestorePoint,
    int RestorePointCount,
    bool RestorePointCountReadable,
    bool ReagentDisabled,
    bool PendingReboot,
    bool SystemRestoreConfigured)
{
    public int GapCount => Capabilities.Count(c => c.IsGap);

    public string Summary => GapCount == 0
        ? $"Recovery looks ready: {Capabilities.Count} capability/capabilities present, {RestorePointCount} restore point(s) available."
        : $"{GapCount} of {Capabilities.Count} recovery capability/capabilities have a gap. "
          + (LastRestorePoint is { } rp ? $"Most recent restore point {rp.ToLocalTime():yyyy-MM-dd}." : "No restore point date is known.");
}

/// <summary>What a repair would need before it runs, and what it needs after.</summary>
public sealed record DependencyLink(string FromOperationId, string ToOperationId, string Reason)
{
    public string Statement => $"{FromOperationId} requires {ToOperationId}: {Reason}";
}

/// <summary>One recorded action, so it can be reversed or understood after the fact.</summary>
public sealed record JournalEntry(
    DateTimeOffset At,
    string OperationId,
    string Action,
    string Detail,
    bool Reversible,
    string? ReverseInstruction);

/// <summary>What a repair did, in the order it did it.</summary>
public sealed record RepairJournal(string RunId, IReadOnlyList<JournalEntry> Entries)
{
    public int ReversibleCount => Entries.Count(e => e.Reversible);
    public int IrreversibleCount => Entries.Count(e => !e.Reversible);

    public string Summary => Entries.Count == 0
        ? "Nothing was recorded, because nothing had been changed."
        : $"{Entries.Count} action(s) recorded: {ReversibleCount} reversible, {IrreversibleCount} not.";
}

/// <summary>
/// Recovery readiness, repair dependency chains and a rollback journal.
/// </summary>
/// <remarks>
/// <para>
/// <b>WinTune never changes recovery configuration.</b> It reports what is enabled and what is missing. Turning
/// the Windows Recovery Environment off is a deliberate decision an owner or an administrator made, and a
/// maintenance tool re-enabling it would be overriding that decision from a background task. Safe Mode is
/// reported and explained; WinTune will not write a boot configuration change.
/// </para>
/// <para>
/// The journal exists because repairs compose. When four steps have run and the third one is what broke
/// something, "what did WinTune change" has to be answerable without reconstructing it from memory. Every
/// state-changing step records what it did and whether that can be undone, and an action recorded as
/// irreversible is stated as such rather than optimistically described as "rolled back".
/// </para>
/// </remarks>
public sealed class RecoveryService
{
    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;
    private readonly string _journalFile;

    public RecoveryService(PowerShellRunner ps, string appDataRoot, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
        _journalFile = Path.Combine(appDataRoot, "repair-journal.jsonl");
    }

    public string JournalFile => _journalFile;

    // --- Readiness ---------------------------------------------------------

    /// <summary>Reports whether this machine would be recoverable today.</summary>
    public async Task<OperationResult> DiagnoseReadinessAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadReadinessAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        foreach (var capability in report.Capabilities)
        {
            ctx.Log(capability.Available ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning,
                $"{capability.Name}: {capability.State}");
        }

        foreach (var gap in report.Capabilities.Where(c => c.IsGap))
        {
            ctx.Find(DiagnosticSeverity.Warning, $"Recovery gap: {gap.Name}", gap.Detail, gap.Remedy);
        }

        if (report.LastRestorePoint is { } rp && (DateTimeOffset.Now - rp).TotalDays > 7)
        {
            ctx.Find(DiagnosticSeverity.Warning, "The most recent restore point is old",
                $"The newest restore point is from {rp.ToLocalTime():yyyy-MM-dd}, {(DateTimeOffset.Now - rp).TotalDays:F0} day(s) ago. A restore would return the machine to that state, discarding everything since.",
                "Create a restore point before making a significant change. WinTune creates one before its own destructive operations where it can; the schedule is otherwise yours to set.");
        }

        return ctx.Complete(report.GapCount == 0 ? OperationResultKind.Information : OperationResultKind.UserActionRequired, report.Summary);
    }

    /// <summary>Reads the readiness report.</summary>
    public async Task<RecoveryReadinessReport> ReadReadinessAsync(CancellationToken ct = default)
    {
        var (restoreService, restoreServiceReadable) = await ReadRestoreServiceAsync(ct);
        var (pointCount, newest, pointsReadable) = await ReadRestorePointsAsync(ct);
        var agentDisabled = IsRecoveryAgentDisabled();
        var pendingReboot = UpdateHealthService.IsRebootPending();
        var configured = ReadString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore", "RPSessionInterval") is not null
                         || pointCount > 0;

        // Get-ComputerRestorePoint needs administrator rights. Without them the query returns nothing at all,
        // and treating "I was not allowed to look" as "there are none" would report a healthy recovery setup on a
        // machine that has never had a restore point. Unknown is reported as unknown.
        var pointState = pointsReadable
            ? pointCount > 0 ? $"{pointCount} present" : "None found"
            : "Unknown - needs administrator rights";
        var pointAvailable = pointsReadable && pointCount > 0;
        var pointDetail = pointsReadable
            ? pointCount > 0
                ? $"The newest is {newest?.ToLocalTime():yyyy-MM-dd}."
                : "No restore point was found on this machine."
            : "Reading restore points requires administrator rights, so this report cannot say whether any exist. It is not reporting that there are none.";
        var pointRemedy = pointsReadable
            ? "Create one from System Protection before making a significant change."
            : "Run WinTune elevated, or open System Protection, to read the restore points on this machine.";

        var capabilities = new List<RecoveryCapability>
        {
            new("System Restore",
                restoreServiceReadable
                    ? restoreService ? "Service running" : "Service not running"
                    : "Unknown - could not be read",
                restoreService,
                restoreServiceReadable
                    ? restoreService
                        ? "The System Restore service is running, so a restore point can be created."
                        : "The Volume Shadow Copy service is not running, so no restore point can be created and an existing one cannot be used."
                    : "WinTune could not read the Volume Shadow Copy service state, so it is not reporting that the service is stopped. Recovery availability is unknown here.",
                restoreServiceReadable
                    ? "WinTune does not start services on its own. Start Volume Shadow Copy in Services, or restart the machine."
                    : "Run this diagnosis again. If it still cannot be read, check the local audit log for the query failure."),
            new("Recovery Environment agent", agentDisabled ? "Disabled" : "Enabled", !agentDisabled,
                agentDisabled
                    ? "The Windows RE agent is disabled in this installation's boot configuration. The machine still boots, but Windows may not offer recovery options after a failed update."
                    : "The Windows RE agent is enabled.",
                agentDisabled
                    ? "This is usually deliberate - agent-disabled installations are a supported configuration. Re-enabling it is a decision for whoever administers the machine, not for a maintenance tool."
                    : "Nothing to do."),
            new("Restore points available", pointState, pointAvailable, pointDetail, pointRemedy),
            new("Restart state", pendingReboot ? "Restart pending" : "No restart pending", !pendingReboot,
                pendingReboot
                    ? "A restart is queued. Repairs that need a restart will not take effect until it is finished, and layering another change on top risks losing the first."
                    : "No restart is queued, so a repair that needs one can proceed and finish in one pass.",
                pendingReboot ? "Restart when convenient, then resume." : "Nothing to do."),
            new("System Restore configured", configured ? "Configured" : "Not configured", configured,
                configured
                    ? "System Restore has been configured on this machine."
                    : "System Restore has never been configured, so no restore point can be created until it is.",
                "Enable it in System Protection. WinTune will not enable recovery features on your behalf.")
        };

return new RecoveryReadinessReport(capabilities, restoreService, newest is not null, newest, pointCount,
            pointsReadable, agentDisabled, pendingReboot, configured);
    }

    /// <summary>
    /// Reads whether the Volume Shadow Copy service is running, reporting when the query itself failed.
    /// </summary>
    /// <remarks>
    /// A service query that cannot be read is not a stopped service. Reporting "not running" from a failed query
    /// would tell the user recovery is unavailable on a machine where WinTune simply could not look — the same
    /// false claim about a healthy machine that BUG-001 and BUG-021 already fixed twice elsewhere. The
    /// <c>readable</c> flag exists to carry that difference.
    /// </remarks>
    private async Task<(bool Running, bool Readable)> ReadRestoreServiceAsync(CancellationToken ct)
    {
        var result = await _ps.RunAsync(
            "Get-Service -Name VSS -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Status",
            false, ct, TimeSpan.FromSeconds(30));

        // Empty output is an answer: no service matched the name. A non-zero exit or a timeout is not.
        if (!result.Success) return (false, false);

        var text = result.StandardOutput.Trim();
        if (text.Length == 0) return (false, true);

        return (text.Equals("Running", StringComparison.OrdinalIgnoreCase), true);
    }

    /// <summary>
    /// Counts restore points and reads the newest date, reporting separately whether the count could be read at all.
    /// </summary>
    /// <remarks>
    /// Get-ComputerRestorePoint requires administrator rights. It does not fail loudly when it lacks them - it
    /// returns nothing - so a naive count reads a permission failure as "this machine has no restore points",
    /// which is a claim about a machine that may have several. The readable flag is what stops that.
    ///
    /// The newest date is taken from the SystemRestore event when it is readable. WMI's SystemRestore class exposes
    /// no per-point creation time on current Windows and needs elevation too, so when the event cannot be read the
    /// date stays null and the report says the date is unknown instead of inferring an age from the count.
    /// </remarks>
    private async Task<(int Count, DateTimeOffset? Newest, bool Readable)> ReadRestorePointsAsync(CancellationToken ct)
    {
        var count = await _ps.RunAsync(
            "$ErrorActionPreference='Stop'; try { (Get-ComputerRestorePoint | Measure-Object).Count } catch { 'DENIED'; exit 3 }",
            false, ct, TimeSpan.FromSeconds(45));

        var text = count.StandardOutput.Trim();
        var readable = count.Success && int.TryParse(text, out _);
        var parsedCount = readable ? int.Parse(text) : 0;

        DateTimeOffset? newest = null;
        if (readable)
        {
            var log = await _ps.RunAsync(
                "$ErrorActionPreference='Stop'; try { "
                + "$e = Get-WinEvent -FilterHashtable @{LogName='Application'; Id=12} -MaxEvents 400 -EA Stop "
                + "| Where-Object { $_.ProviderName -like '*SystemRestore*' } | Select-Object -First 1; "
                + "if ($e) { $e.TimeCreated.ToString('o') } } catch { 'UNREADABLE' }",
                false, ct, TimeSpan.FromSeconds(45));

            var value = log.StandardOutput.Trim();
            if (log.Success && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
            {
                newest = when;
            }
        }

        return (parsedCount, newest, readable);
    }

    /// <summary>
    /// True when the Windows RE agent is disabled in the boot configuration.
    /// </summary>
    /// <remarks>
    /// Read-only. Re-enabling it means editing the boot configuration, which WinTune does not do; the setting is
    /// reported so an owner can decide.
    /// </remarks>
    internal static bool IsRecoveryAgentDisabled()
    {
        var value = ReadString(@"SYSTEM\CurrentControlSet\Control\CrashControl", "BootstatusPolicy");
        // 0 means the agent is disabled; the key is absent when the default (enabled) applies.
        return value == "0";
    }

    private static string? ReadString(string keyPath, string valueName)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(keyPath);
            return key?.GetValue(valueName)?.ToString();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    // --- Dependency chains -------------------------------------------------

    /// <summary>
    /// The order destructive operations must run in, because one undoes or invalidates another.
    /// </summary>
    /// <remarks>
    /// Encoding these as data rather than as the order the UI happens to list them means a runbook author
    /// composing them in the wrong order gets told, instead of the two silently fighting. Only genuine
    /// dependencies are listed; ordering preferences are not, because calling a preference a dependency would make
    /// the rule advisory when it is not.
    /// </remarks>
    internal static IReadOnlyList<DependencyLink> DependencyChain { get; } =
    [
        new("repair-network", "reset-network",
            "Resetting the Winsock catalog and TCP/IP stack discards the DNS cache and DHCP lease a network repair just renewed."),
        new("repair-windows", "repair-windows-update",
            "Resetting the Windows Update store renames SoftwareDistribution and re-registers services, so it is done first and the component repair is left as the last step."),
        new("browser-cleanup", "recycle-bin",
            "Cleared browser files are moved to the Recycle Bin, so the space is not reclaimed until it is emptied.")
    ];

    // Deliberately absent: cleanup-deep -> repair-windows. It is tempting to declare it because both run DISM, but
    // cleanup-deep uses /StartComponentCleanup *without* /ResetBase, which keeps superseded component versions and
    // therefore keeps the ability to uninstall an update. There is no conflict to prevent, so declaring one would
    // make this rule advisory where it should be binding. Same reasoning keeps ordering preferences out of this
    // list: a preference is not a dependency, and dressing one up as a constraint just trains people to ignore it.

    /// <summary>
    /// Reports the declared ordering constraints. The catalog entry exposes this, because a catalog operation has
    /// no way to be handed a sequence of operation IDs, and passing an empty one would report "no conflicts" on
    /// every run - an operation whose answer is always yes answers nothing.
    /// </summary>
    public Task<OperationResult> DiagnoseChainAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ctx.Log(DiagnosticSeverity.Info, $"{DependencyChain.Count} ordering constraint(s) govern destructive operations.");

        foreach (var link in DependencyChain)
        {
            ctx.Log(DiagnosticSeverity.Info, link.Statement);
        }

        ctx.Find(DiagnosticSeverity.Info, "Runbooks and schedules are checked against these constraints",
            "A sequence that puts a dependent operation first is reported before it runs, so the two do not silently fight each other.",
            "No action needed. This is reference information.");

        return Task.FromResult(ctx.Complete(OperationResultKind.Information,
            $"{DependencyChain.Count} ordering constraint(s) declared."));
    }

    /// <summary>Links that appear in a proposed run whose order is wrong.</summary>
    internal static IReadOnlyList<DependencyLink> FindViolations(IReadOnlyList<string> operationIds)
    {
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < operationIds.Count; i++) index[operationIds[i]] = i;

        var violations = new List<DependencyLink>();
        foreach (var link in DependencyChain)
        {
            if (!index.TryGetValue(link.FromOperationId, out var from)) continue;
            if (!index.TryGetValue(link.ToOperationId, out var to)) continue;
            // The link says "From requires To", so From must come after To.
            if (from < to) violations.Add(link);
        }
        return violations;
    }

    /// <summary>Reports dependencies in a proposed sequence without running anything.</summary>
    public async Task<OperationResult> DiagnoseDependenciesAsync(OperationContext ctx, IReadOnlyList<string> operationIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(operationIds);
        await Task.CompletedTask;

        var violations = FindViolations(operationIds);
        foreach (var link in DependencyChain)
        {
            var present = operationIds.Contains(link.FromOperationId, StringComparer.OrdinalIgnoreCase)
                          && operationIds.Contains(link.ToOperationId, StringComparer.OrdinalIgnoreCase);
            if (present) ctx.Log(DiagnosticSeverity.Info, link.Statement);
        }

        if (violations.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Success, "No ordering conflicts in the selected sequence.");
            return ctx.Complete(OperationResultKind.Information, "No ordering conflicts.");
        }

        foreach (var violation in violations)
        {
            ctx.Find(DiagnosticSeverity.Warning, $"Ordering conflict: {violation.FromOperationId} before {violation.ToOperationId}",
                violation.Statement,
                $"Reorder so that {violation.ToOperationId} runs before {violation.FromOperationId}.");
        }
        return ctx.Complete(OperationResultKind.UserActionRequired, $"{violations.Count} ordering conflict(s).");
    }

    // --- Rollback journal --------------------------------------------------

    /// <summary>
    /// Records what a step did.
    /// </summary>
    /// <remarks>
    /// Append-only, one JSON object per line, written before the step reports success. If the process dies
    /// mid-repair the record of what it was attempting still exists, which is the only moment a journal is worth
    /// having.
    /// </remarks>
    public void Record(string runId, string operationId, string action, string detail, bool reversible, string? reverseInstruction)
    {
        var entry = new JournalEntry(DateTimeOffset.UtcNow, operationId, action, detail, reversible, reverseInstruction);
        try
        {
            var directory = Path.GetDirectoryName(_journalFile);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.AppendAllText(_journalFile, JsonSerializer.Serialize(entry) + Environment.NewLine);
            _logger.Info("Repair journal entry", new { runId, operationId, reversible });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A journal that cannot be written is worth knowing about: it means a later question about what
            // changed cannot be answered.
            _logger.Error("Repair journal entry could not be written", ex, new { runId, operationId });
        }
    }

    /// <summary>Reads the journal, newest last. A corrupt line is skipped rather than failing the read.</summary>
    public RepairJournal Read(string? runId = null)
    {
        var entries = new List<JournalEntry>();
        if (!File.Exists(_journalFile)) return new RepairJournal(runId ?? "none", entries);

        foreach (var line in File.ReadLines(_journalFile))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var entry = JsonSerializer.Deserialize<JournalEntry>(line);
                if (entry is not null) entries.Add(entry);
            }
            catch (JsonException)
            {
                // A truncated final line is expected if a run was killed mid-write.
            }
        }
        return new RepairJournal(runId ?? "none", entries);
    }

    /// <summary>Reports the journal without changing anything.</summary>
    public Task<OperationResult> DiagnoseJournalAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var journal = Read();

        ctx.Log(DiagnosticSeverity.Info, journal.Summary);
        foreach (var entry in journal.Entries)
        {
            ctx.Log(entry.Reversible ? DiagnosticSeverity.Info : DiagnosticSeverity.Warning,
                $"{entry.At.ToLocalTime():yyyy-MM-dd HH:mm} {entry.OperationId}: {entry.Action} - {(entry.Reversible ? "reversible" : "not reversible")}");
        }

        if (journal.IrreversibleCount > 0)
        {
            ctx.Find(DiagnosticSeverity.Info, $"{journal.IrreversibleCount} recorded action(s) cannot be reversed",
                string.Join("; ", journal.Entries.Where(e => !e.Reversible).Select(e => $"{e.OperationId}: {e.Action}")),
                "WinTune records this rather than describing every repair as reversible, because a claim of rollback support that does not exist is worse than none.");
        }

        return Task.FromResult(ctx.Complete(OperationResultKind.Information, journal.Summary));
    }
}