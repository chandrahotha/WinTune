using System.Diagnostics;
using Microsoft.Win32;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class StartupService
{
    private readonly PowerShellRunner _ps;

    public StartupService(PowerShellRunner ps) => _ps = ps;

    /// <summary>Entries observed by the most recent <see cref="AnalyzeAsync"/> run; empty before the first run.</summary>
    public IReadOnlyList<StartupItem> LastInventory { get; private set; } = [];

    /// <summary>Immediately scans HKCU, HKLM, WOW6432Node and Startup folders.</summary>
    public IReadOnlyList<StartupItem> ReadQuickInventory()
    {
        var items = new List<StartupItem>();
        ReadRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU", items, null);
        ReadRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", "HKCU RunOnce", items, null);
        ReadRunKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "HKLM", items, null);
        ReadRunKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", "HKLM RunOnce", items, null);
        ReadRunKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "HKLM (32-bit)", items, null);
        ReadRunKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce", "HKLM RunOnce (32-bit)", items, null);
        ReadStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "User Startup", items, null);
        ReadStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Common Startup", items, null);

        var distinct = items.DistinctBy(i => $"{i.Name}|{i.Location}", StringComparer.OrdinalIgnoreCase).ToArray();
        LastInventory = distinct;
        return LastInventory;
    }

    public async Task<OperationResult> AnalyzeAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var items = new List<StartupItem>();
        ReadRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU", items, ctx);
        ReadRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", "HKCU RunOnce", items, ctx);
        ReadRunKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "HKLM", items, ctx);
        ReadRunKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", "HKLM RunOnce", items, ctx);
        ReadRunKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "HKLM (32-bit)", items, ctx);
        ReadRunKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce", "HKLM RunOnce (32-bit)", items, ctx);
        ReadStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "User Startup", items, ctx);
        ReadStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Common Startup", items, ctx);

        var distinct = items.DistinctBy(i => $"{i.Name}|{i.Location}", StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var item in distinct)
        {
            ctx.Log(DiagnosticSeverity.Info, $"Startup: {item.Name} ({item.Publisher}) | Impact: {item.Impact} | Location: {item.Location}");
        }
        LastInventory = distinct;
        ctx.Log(DiagnosticSeverity.Info, $"Startup programs inventoried: {distinct.Length}. WinTune does not automatically disable startup items without explicit user review.");

        var (scheduled, scheduledReadable) = await GetScheduledStartupCountAsync(ct, ctx);
        if (scheduledReadable)
            ctx.Log(DiagnosticSeverity.Info, $"Scheduled-task startup triggers query returned ~{scheduled} items.");
        else
            ctx.Log(DiagnosticSeverity.Warning, "The scheduled-task startup count could not be read, so it is not being reported as zero. Run this review again or check the local audit log.");
        return ctx.Complete(OperationResultKind.Information, $"Startup review completed. {distinct.Length} startup entries observed.");
    }

    private static void ReadRunKey(RegistryKey root, string subKey, string location, ICollection<StartupItem> items, OperationContext? ctx = null)
    {
        try
        {
            using var key = root.OpenSubKey(subKey);
            if (key is null) return;
            foreach (var name in key.GetValueNames())
            {
                var command = key.GetValue(name)?.ToString() ?? string.Empty;
                var (publisher, impact) = AnalyzeBinary(command, name);
                items.Add(new StartupItem(name, command, location, publisher, impact, true, true));
            }
        }
        catch (Exception ex) { ctx?.Log(DiagnosticSeverity.Warning, $"Could not read startup registry key {location}\\{subKey}: {ex.Message}"); }
    }

    private static void ReadStartupFolder(string path, string location, ICollection<StartupItem> items, OperationContext? ctx = null)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            foreach (var file in Directory.GetFiles(path))
            {
                var name = Path.GetFileName(file);
                var (publisher, impact) = AnalyzeBinary(file, name);
                items.Add(new StartupItem(name, file, location, publisher, impact, true, true));
            }
        }
        catch (Exception ex) { ctx?.Log(DiagnosticSeverity.Warning, $"Could not read startup folder {location}: {ex.Message}"); }
    }

    private static (string Publisher, string Impact) AnalyzeBinary(string command, string name)
    {
        var publisher = "Third-Party Application";
        var impact = "Medium";

        try
        {
            var exe = ExtractExecutablePath(command);
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
            {
                var vi = FileVersionInfo.GetVersionInfo(exe);
                if (!string.IsNullOrWhiteSpace(vi.CompanyName)) publisher = vi.CompanyName.Trim();
                else if (!string.IsNullOrWhiteSpace(vi.FileDescription)) publisher = vi.FileDescription.Trim();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("AnalyzeBinary failed to inspect {0}: {1}", command, ex.Message);
        }

        // Publisher heuristics fallback
        var lowerCmd = command.ToLowerInvariant();
        var lowerName = name.ToLowerInvariant();
        if (lowerCmd.Contains("microsoft") || lowerCmd.Contains("windows") || lowerCmd.Contains("onedrive") || lowerName.Contains("onedrive"))
        {
            if (publisher == "Third-Party Application") publisher = "Microsoft Corporation";
            impact = lowerCmd.Contains("securityhealth") ? "Low" : "Medium";
        }
        else if (lowerCmd.Contains("docker") || lowerName.Contains("docker"))
        {
            if (publisher == "Third-Party Application") publisher = "Docker Inc.";
            impact = "High";
        }
        else if (lowerCmd.Contains("vmware") || lowerName.Contains("vmware"))
        {
            if (publisher == "Third-Party Application") publisher = "VMware, Inc.";
            impact = "Low";
        }
        else if (lowerCmd.Contains("clickup") || lowerName.Contains("clickup"))
        {
            if (publisher == "Third-Party Application") publisher = "ClickUp";
            impact = "High";
        }
        else if (lowerCmd.Contains("slack") || lowerCmd.Contains("discord") || lowerCmd.Contains("teams") || lowerCmd.Contains("spotify"))
        {
            impact = "High";
        }
        else if (lowerCmd.Contains("tray") || lowerCmd.Contains("helper") || lowerCmd.Contains("update"))
        {
            impact = "Low";
        }

        return (publisher, impact);
    }

    private static string ExtractExecutablePath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return string.Empty;
        var trimmed = command.Trim();
        if (trimmed.StartsWith("\""))
        {
            var closeQuote = trimmed.IndexOf('"', 1);
            if (closeQuote > 1) return trimmed[1..closeQuote];
        }
        var exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0) return trimmed[..(exeIdx + 4)].Trim('"', ' ');
        var spaceIdx = trimmed.IndexOf(' ');
        return spaceIdx > 0 ? trimmed[..spaceIdx] : trimmed;
    }

    private async Task<(int Count, bool Readable)> GetScheduledStartupCountAsync(CancellationToken ct, OperationContext? ctx = null)
    {
        try
        {
            var result = await _ps.RunAsync("Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskPath -like '\\Microsoft\\Windows\\*' } | Measure-Object | Select-Object -ExpandProperty Count", false, ct, TimeSpan.FromSeconds(30));
            // A failed or unparsable count is not a count of zero: reporting "~0 items" from a query that never
            // returned would be a claim about the machine drawn from a number about the query.
            if (!result.Success) return (0, false);
            return (int.TryParse(result.StandardOutput.Trim(), out var count) ? count : 0, true);
        }
        catch (Exception ex)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"Scheduled startup count query failed: {ex.GetType().Name} - {ex.Message}");
            return (0, false);
        }
    }
}
