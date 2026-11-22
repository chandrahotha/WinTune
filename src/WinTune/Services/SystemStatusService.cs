using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Machine status as a bounded band, with the evidence that produced it.
/// </summary>
/// <remarks>
/// This replaces the numeric "80/100" health score that earlier builds displayed. A single number invented by
/// weighting three thresholds tells a user nothing they can act on and implies a precision that does not
/// exist: on a machine with a full system drive, an 80/100 reading reads as "mostly fine" and buries the one
/// fact that matters. A band plus the underlying evidence is both honest and more useful, and it is what the
/// product principles require.
/// </remarks>
public enum SystemStatusBand
{
    /// <summary>Not enough information to judge. Never presented as a health claim.</summary>
    Unknown = 0,

    /// <summary>Nothing actionable was found.</summary>
    Healthy = 1,

    /// <summary>Something worth looking at, but not urgent.</summary>
    Attention = 2,

    /// <summary>A concrete problem that will affect the machine.</summary>
    Warning = 3,

    /// <summary>A problem that is actively degrading the machine.</summary>
    Critical = 4
}

/// <summary>One measured fact behind a <see cref="SystemStatusBand"/>.</summary>
public sealed record StatusEvidence(
    string Category,
    string Observed,
    DiagnosticSeverity Severity,
    string Detail);

/// <summary>
/// A machine's status and the reasons for it.
/// </summary>
/// <remarks>
/// The band is the worst severity found, never an average. Averaging is how a critical disk problem gets
/// diluted by three healthy subsystems, and it is the arithmetic behind most "health score" nonsense.
/// </remarks>
public sealed record SystemStatusReport(
    SystemStatusBand Band,
    IReadOnlyList<StatusEvidence> Evidence)
{
    public bool HasEvidence => Evidence.Count > 0;

    public string BandLabel => Band switch
    {
        SystemStatusBand.Healthy => "Healthy",
        SystemStatusBand.Attention => "Attention",
        SystemStatusBand.Warning => "Warning",
        SystemStatusBand.Critical => "Critical",
        _ => "Not assessed"
    };

    /// <summary>
    /// A one-line explanation naming the worst thing found, rather than a score with no referent.
    /// </summary>
    public string Summary
    {
        get
        {
            if (Band == SystemStatusBand.Unknown) return "No assessment has run yet.";
            if (Evidence.Count == 0) return "No actionable problems were found.";
            var worst = Evidence
                .Where(e => e.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error)
                .OrderByDescending(e => e.Severity)
                .ThenByDescending(e => e.Category, StringComparer.Ordinal)
                .FirstOrDefault();
            var count = Evidence.Count(e => e.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error);
            var lead = worst is null
                ? "No actionable problems were found."
                : $"{worst.Category}: {worst.Observed}.";
            return count > 1 ? $"{lead} {count} issue(s) in total." : lead;
        }
    }

    public static SystemStatusReport FromEvidence(IReadOnlyList<StatusEvidence> evidence)
    {
        var band = SystemStatusBand.Unknown;
        foreach (var item in evidence)
        {
            SystemStatusBand candidate;
            switch (item.Severity)
            {
                case DiagnosticSeverity.Error: candidate = SystemStatusBand.Critical; break;
                case DiagnosticSeverity.Warning: candidate = SystemStatusBand.Warning; break;
                default: continue;
            }
            if (candidate > band) band = candidate;
        }
        // A machine with no problems is Healthy, not Unknown: an empty evidence set is a real result.
        if (band == SystemStatusBand.Unknown && evidence.Any(e => e.Severity == DiagnosticSeverity.Info))
            band = SystemStatusBand.Healthy;
        return new SystemStatusReport(band, evidence);
    }
}

/// <summary>
/// Builds a <see cref="SystemStatusReport"/> from live Windows state.
/// </summary>
/// <remarks>
/// Thresholds are chosen to match what actually degrades a machine, and each one names the observed value so
/// the user can check the claim. A metric that cannot be read is recorded as <see cref="DiagnosticSeverity.Info"/>
/// with the reason, so a missing measurement never turns into a silent pass.
/// </remarks>
public sealed class SystemStatusService
{
    /// <summary>System drive at or above this is treated as a problem, not a trend.</summary>
    internal const double DiskWarningPercent = 90;

    /// <summary>At or above this, the machine is actively out of space.</summary>
    internal const double DiskCriticalPercent = 95;

    internal const double MemoryWarningPercent = 90;
    internal const double MemoryCriticalPercent = 95;
    internal const int UptimeWarningDays = 21;

    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public SystemStatusService(PowerShellRunner ps, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
    }

    public SystemStatusReport Assess(SystemSnapshot snapshot, IReadOnlyList<DiagnosticFinding>? findings = null)
    {
        var evidence = new List<StatusEvidence>();

        // --- System drive -------------------------------------------------
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        var system = snapshot.Disks.FirstOrDefault(d =>
            string.Equals(d.Root, systemRoot, StringComparison.OrdinalIgnoreCase));
        if (system is null)
        {
            evidence.Add(new StatusEvidence("System drive", "not reported", DiagnosticSeverity.Warning,
                $"No fixed volume matched the Windows installation path '{systemRoot}', so disk pressure could not be assessed."));
        }
        else if (system.UsedPercent >= DiskCriticalPercent)
        {
            evidence.Add(new StatusEvidence("System drive", $"{system.UsedPercent:0.0}% used", DiagnosticSeverity.Error,
                $"{CleanupService.FormatBytes(system.FreeBytes)} free on {system.Root}. Windows needs working space for updates, paging and temporary files."));
        }
        else if (system.UsedPercent >= DiskWarningPercent)
        {
            evidence.Add(new StatusEvidence("System drive", $"{system.UsedPercent:0.0}% used", DiagnosticSeverity.Warning,
                $"{CleanupService.FormatBytes(system.FreeBytes)} free on {system.Root}."));
        }
        else
        {
            evidence.Add(new StatusEvidence("System drive", $"{system.UsedPercent:0.0}% used", DiagnosticSeverity.Info,
                $"{CleanupService.FormatBytes(system.FreeBytes)} free on {system.Root}."));
        }

        // --- Memory -------------------------------------------------------
        if (snapshot.TotalMemoryBytes <= 0)
        {
            evidence.Add(new StatusEvidence("Memory", "not reported", DiagnosticSeverity.Warning,
                "Physical memory size was not readable, so memory pressure could not be assessed."));
        }
        else if (snapshot.MemoryUsedPercent >= MemoryCriticalPercent)
        {
            evidence.Add(new StatusEvidence("Memory", $"{snapshot.MemoryUsedPercent:0.0}% used", DiagnosticSeverity.Error,
                $"{CleanupService.FormatBytes(snapshot.TotalMemoryBytes - snapshot.AvailableMemoryBytes)} of {CleanupService.FormatBytes(snapshot.TotalMemoryBytes)} in use. The system is paging heavily."));
        }
        else if (snapshot.MemoryUsedPercent >= MemoryWarningPercent)
        {
            evidence.Add(new StatusEvidence("Memory", $"{snapshot.MemoryUsedPercent:0.0}% used", DiagnosticSeverity.Warning,
                $"{CleanupService.FormatBytes(snapshot.TotalMemoryBytes - snapshot.AvailableMemoryBytes)} of {CleanupService.FormatBytes(snapshot.TotalMemoryBytes)} in use."));
        }
        else
        {
            evidence.Add(new StatusEvidence("Memory", $"{snapshot.MemoryUsedPercent:0.0}% used", DiagnosticSeverity.Info,
                $"{CleanupService.FormatBytes(snapshot.AvailableMemoryBytes)} available of {CleanupService.FormatBytes(snapshot.TotalMemoryBytes)}."));
        }

        // --- Uptime -------------------------------------------------------
        if (snapshot.Uptime.TotalDays >= UptimeWarningDays)
        {
            evidence.Add(new StatusEvidence("Uptime", $"{snapshot.Uptime.TotalDays:0} days", DiagnosticSeverity.Info,
                "A long uptime usually means pending updates and temporary state that a restart would clear."));
        }
        else
        {
            evidence.Add(new StatusEvidence("Uptime", $"{(int)snapshot.Uptime.TotalHours} hours", DiagnosticSeverity.Info,
                "The machine has been up since the last restart."));
        }

        // --- Findings from a prior diagnosis --------------------------------
        // A stored diagnosis is evidence too, and this is where a problem found by a subsystem the snapshot
        // does not cover still reaches the status band.
        if (findings is not null)
        {
            foreach (var finding in findings.Where(f => f.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error))
            {
                evidence.Add(new StatusEvidence(finding.Title, finding.Detail, finding.Severity,
                    finding.Recommendation ?? "Review this finding in the diagnostic results."));
            }
        }

        return SystemStatusReport.FromEvidence(evidence);
    }

    /// <summary>Records a pending-reboot state, which affects updates but is not itself a fault.</summary>
    /// <summary>Returns the report with a pending-restart note added, if Windows has one queued.</summary>
    public SystemStatusReport WithPendingReboot(SystemStatusReport report)
    {
        // The queued-restart state lives in the Windows registry; off Windows there is nothing to read, so the
        // report is returned unchanged rather than differing by platform through an exception path.
        if (!OperatingSystem.IsWindows()) return report;
        try
        {
            using var cbs = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            using var wu = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            if (cbs is null && wu is null) return report;
            var withReboot = report.Evidence.Append(new StatusEvidence(
                "Pending restart", "restart required", DiagnosticSeverity.Warning,
                "Windows has queued a restart to finalize component or update installation. Repairs may not report success until it is done.")).ToList();
            return new SystemStatusReport(report.Band, withReboot);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Failing to read the reboot flag must not change the status; the real evidence still stands.
            _logger.Warn("Pending-reboot state could not be read", new { error = ex.Message });
            return report;
        }
    }
}
