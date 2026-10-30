using Microsoft.Win32;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class SystemHealthService
{
    /// <summary>The two keys Windows writes when something is waiting for a restart.</summary>
    private static readonly (string Key, string Label)[] PendingRestartKeys =
    [
        (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending", "component servicing"),
        (@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired", "Windows Update")
    ];

    private readonly JsonlLogger? _logger;

    /// <param name="logger">
    /// Optional, but supplied by the application: every probe here is best effort, and a probe that fails
    /// silently would make the snapshot and the health score look healthier than the machine really is.
    /// </param>
    /// <remarks>
    /// No PowerShell dependency. The pending-restart check used to shell out for two <c>Test-Path</c> calls, and
    /// that made the most-used diagnosis on the product depend on how fast a cold PowerShell happens to start on
    /// the machine asking for a report (see <c>BUG-046</c>).
    /// </remarks>
    public SystemHealthService(JsonlLogger? logger = null) => _logger = logger;

    public SystemSnapshot GetSnapshot()
    {
        var disks = new List<DiskSummary>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                disks.Add(new DiskSummary(drive.Name, drive.RootDirectory.FullName, drive.TotalSize, drive.AvailableFreeSpace, drive.DriveType.ToString(), drive.DriveFormat));
            }
            catch (Exception ex)
            {
                // A drive that silently disappears would make the health score look better than the machine is.
                _logger?.Warn("A fixed drive could not be read and was excluded from the snapshot", new { drive = drive.Name, error = ex.Message });
            }
        }
        var (total, available) = ReadMemoryStatus();
        var build = ReadRegistryValue("CurrentBuild") ?? Environment.OSVersion.Version.Build.ToString();
        var edition = DescribeEdition(ReadRegistryValue("ProductName"), build);
        return new SystemSnapshot("Microsoft Windows", build, AdminChecker.IsAdministrator(), TimeSpan.FromMilliseconds(Environment.TickCount64), disks, total, available, Environment.MachineName, Environment.UserName, Environment.Is64BitOperatingSystem ? "x64" : "x86", edition, OperatingSystem.IsWindows());
    }

    // Windows 11 keeps reporting the legacy "Windows 10 ..." product name in the registry, so the build number decides the family.
    internal static string DescribeEdition(string? productName, string? build)
    {
        if (string.IsNullOrWhiteSpace(productName)) return "Windows";
        if (productName.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase) && int.TryParse(build, out var buildNumber) && buildNumber >= 22000)
            return string.Concat("Windows 11", productName["Windows 10".Length..]);
        return productName;
    }

    public int CalculateHealth(SystemSnapshot s)
    {
        var score = 100;
        var system = s.Disks.FirstOrDefault(d => string.Equals(d.Root, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase));
        if (system is not null)
        {
            if (system.UsedPercent >= 95) score -= 20; else if (system.UsedPercent >= 90) score -= 12; else if (system.UsedPercent >= 80) score -= 5;
        }
        if (s.MemoryUsedPercent >= 95) score -= 15; else if (s.MemoryUsedPercent >= 85) score -= 7;
        if (s.Uptime.TotalDays >= 21) score -= 5;
        return Math.Clamp(score, 0, 100);
    }

    public Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var snapshot = GetSnapshot();
        ctx.Log(DiagnosticSeverity.Info, $"{snapshot.WindowsEdition}; build {snapshot.Build}; {snapshot.Architecture}; administrator: {snapshot.IsAdministrator}");
        ctx.Log(DiagnosticSeverity.Info, $"Machine {snapshot.MachineName}; uptime {snapshot.Uptime.Days}d {snapshot.Uptime.Hours}h; memory used {snapshot.MemoryUsedPercent:0.0}%");
        foreach (var disk in snapshot.Disks)
        {
            var sev = disk.UsedPercent >= 95 ? DiagnosticSeverity.Error : disk.UsedPercent >= 90 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Success;
            ctx.Log(sev, $"{disk.Root} {disk.DriveType}: {disk.UsedPercent:0.0}% used, {CleanupService.FormatBytes(disk.FreeBytes)} free");
            if (sev is DiagnosticSeverity.Warning or DiagnosticSeverity.Error) ctx.Find(sev, $"Drive {disk.Root} needs attention", $"{disk.UsedPercent:0.0}% full.", "Use storage analysis to locate reclaimable space.");
        }

        // Windows publishes a pending restart as two machine-wide registry keys. This used to ask PowerShell for
        // their existence with a 15-second budget, which made the most-used diagnosis in the product depend on how
        // fast a cold PowerShell start happens to be on the machine asking for a report - and on a loaded runner
        // that budget expired before a single command ran, turning an optional probe into a failed operation
        // (BUG-046). Reading the keys is microseconds, needs no elevation, and has no process to time out.
        var (restartPending, restartSource) = ReadPendingRestart();
        if (restartPending)
            ctx.Log(DiagnosticSeverity.Warning, $"Windows reports a pending restart ({restartSource}).");
        else if (restartSource is not null)
            ctx.Log(DiagnosticSeverity.Info, "No pending Windows restart was reported.");
        else
            ctx.Log(DiagnosticSeverity.Info, "Could not query the pending-restart state.");

        return Task.FromResult(ctx.Complete(
            ctx.Findings.Any(f => f.Severity == DiagnosticSeverity.Error) ? OperationResultKind.UserActionRequired : OperationResultKind.Information,
            "System health diagnosis completed."));
    }

    /// <summary>
    /// Reads the two keys that mean "a restart is pending", naming which one said so.
    /// </summary>
    /// <remarks>
    /// The return distinguishes "nothing is pending" from "I could not tell", because those two mean different
    /// things to whoever reads the report and used to be reported identically. The labels come from the keys, so a
    /// restart pending for servicing is not described as a Windows Update restart.
    /// </remarks>
    private (bool Pending, string? Source) ReadPendingRestart()
    {
        var found = new List<string>();

        foreach (var (key, label) in PendingRestartKeys)
        {
            try
            {
                using var opened = Registry.LocalMachine.OpenSubKey(key);
                if (opened is not null) found.Add(label);
            }
            catch (Exception ex)
            {
                _logger?.Warn("A pending-restart registry key could not be read", new { key, error = ex.Message });
                return (false, null);
            }
        }

        return (found.Count > 0, found.Count > 0 ? string.Join(" and ", found) : "none reported");
    }

    private string? ReadRegistryValue(string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return key?.GetValue(name)?.ToString();
        }
        catch (Exception ex)
        {
            // Not fatal: the build number and the edition label both have documented fallbacks, but the
            // fallback is recorded so the report can explain why the version text looks generic.
            _logger?.Warn("A Windows version registry value could not be read; a fallback was used", new { name, error = ex.Message });
            return null;
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private sealed class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        public uint dwMemoryLoad; public ulong ullTotalPhys; public ulong ullAvailPhys; public ulong ullTotalPageFile; public ulong ullAvailPageFile; public ulong ullTotalVirtual; public ulong ullAvailVirtual; public ulong ullAvailExtendedVirtual;
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx([System.Runtime.InteropServices.In] MEMORYSTATUSEX lpBuffer);
    private (long Total, long Available) ReadMemoryStatus()
    {
        if (!OperatingSystem.IsWindows()) return (0, 0);
        try
        {
            var status = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(status)) return ((long)status.ullTotalPhys, (long)status.ullAvailPhys);
            // Reporting 0% used would be a false "healthy", so a failed probe is recorded.
            _logger?.Warn("GlobalMemoryStatusEx did not succeed; the snapshot reports no memory figures");
        }
        catch (Exception ex)
        {
            _logger?.Warn("Physical memory could not be read; the snapshot reports no memory figures", new { error = ex.Message });
        }
        return (0, 0);
    }
}
