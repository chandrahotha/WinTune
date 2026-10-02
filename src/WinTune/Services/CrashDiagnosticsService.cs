using System.Text.Json;
using System.Text.RegularExpressions;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One Windows bug check (BSOD) recorded by the kernel.</summary>
public sealed record BugCheckEvent(
    DateTimeOffset Timestamp,
    string? StopCode,
    string? StopName,
    string? DumpFile,
    bool DumpPresent,
    string? BucketId);

/// <summary>A machine's crash history, summarized.</summary>
public sealed record CrashSummary(
    IReadOnlyList<BugCheckEvent> BugChecks,
    int ApplicationCrashCount,
    int SystemCrashCount,
    int CriticalCount,
    DateTimeOffset? MostRecent,
    int DaysExamined)
{
    public bool HasCrashes => BugChecks.Count > 0 || CriticalCount > 0;
    public string Summary => BugChecks.Count == 0
        ? $"No bug checks recorded in the last {DaysExamined} day(s)."
        : $"{BugChecks.Count} bug check(s) recorded in the last {DaysExamined} day(s), most recent {MostRecent:yyyy-MM-dd}.";
}

/// <summary>One hardware error reported by the Windows Error Reporting hardware subsystem.</summary>
public sealed record HardwareErrorEvent(
    DateTimeOffset Timestamp,
    string Component,
    string? ErrorType,
    string? Detail,
    string? Machine);

/// <summary>A repeated hardware error pattern.</summary>
public sealed record HardwareErrorCluster(string Component, int Count, DateTimeOffset? First, DateTimeOffset? MostRecent);

/// <summary>Hardware error history and repeated-fault evidence.</summary>
public sealed record HardwareErrorSummary(
    IReadOnlyList<HardwareErrorEvent> Events,
    IReadOnlyList<HardwareErrorCluster> Clusters,
    int DaysExamined)
{
    public bool HasErrors => Events.Count > 0;
    public string Summary => Events.Count == 0
        ? $"No hardware errors reported in the last {DaysExamined} day(s)."
        : $"{Events.Count} hardware error event(s) across {Clusters.Count} component(s).";
}

/// <summary>
/// Crash and hardware-error diagnostics.
/// </summary>
/// <remarks>
/// Reads the Windows event log and the minidump directory. Everything here is read-only, and the distinction
/// that matters is between a recorded stop code — an actual kernel bug check — and an application crash, which
/// is a different problem entirely. Conflating them, as most crash reporters do, makes the count meaningless.
/// <para>
/// A recurring WHEA record is reported as repeated fault evidence, not as a prediction of hardware failure.
/// Windows exposes the raw attributes; interpreting them into a confidence figure would be a claim this product
/// cannot support.
/// </para>
/// </remarks>
public sealed class CrashDiagnosticsService
{
    internal const int DefaultDays = 30;
    internal const int MaxEvents = 200;

    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public CrashDiagnosticsService(PowerShellRunner ps, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
    }

    /// <summary>Reads bug checks, application crashes and system crashes from the event log.</summary>
    public async Task<OperationResult> DiagnoseCrashesAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var summary = await ReadCrashSummaryAsync(DefaultDays, ct);
        ctx.Log(DiagnosticSeverity.Info, summary.Summary);

        if (summary.BugChecks.Count == 0 && summary.CriticalCount == 0)
        {
            ctx.Log(DiagnosticSeverity.Success, "No crash evidence was found in the examined window.");
            return ctx.Complete(OperationResultKind.Information, summary.Summary);
        }

        foreach (var bug in summary.BugChecks.Take(20))
        {
            var code = string.IsNullOrWhiteSpace(bug.StopCode) ? "unknown stop code" : $"0x{bug.StopCode}";
            var name = string.IsNullOrWhiteSpace(bug.StopName) ? "" : $" ({bug.StopName})";
            var detail = $"A kernel bug check was recorded on {bug.Timestamp:yyyy-MM-dd HH:mm} with stop code {code}{name}. " +
                (bug.DumpPresent ? $"A memory dump is present at {bug.DumpFile}." : "No memory dump was found for this event.");
            ctx.Find(DiagnosticSeverity.Error, $"Bug check {code}", detail,
                bug.DumpPresent
                    ? "Open the dump in WinDbg or a debugger to identify the faulting driver."
                    : "Enable small memory dumps in System Properties → Startup and Recovery so the next crash leaves evidence.");
        }

        if (summary.ApplicationCrashCount > 0)
            ctx.Find(DiagnosticSeverity.Warning, $"{summary.ApplicationCrashCount} application crash event(s)",
                "Applications crashed during the examined window. This is usually an application fault, not a system fault.",
                "Check whether a specific application repeats; its own log and the Application event log will name it.");

        return ctx.Complete(
            summary.BugChecks.Count > 0 ? OperationResultKind.UserActionRequired : OperationResultKind.Information,
            summary.Summary);
    }

    /// <summary>
    /// Reads the crash history. Separated from the operation so the parsing can be asserted without Windows.
    /// </summary>
    public async Task<CrashSummary> ReadCrashSummaryAsync(int days, CancellationToken ct = default)
    {
        var script =
            "Get-WinEvent -FilterHashtable @{LogName='System'; Id=1001; StartTime=(Get-Date).AddDays(" + days + ")} -ErrorAction SilentlyContinue " +
            "| Select-Object -First " + MaxEvents + " TimeCreated,Message | ConvertTo-Json -Compress";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(45));

        var events = new List<BugCheckEvent>();
        var appCrashes = 0;
        var systemCrashes = 0;
        var critical = 0;

        if (result.Success)
        {
            foreach (var parsed in ParseBugCheckEvents(result.StandardOutput, DateTimeOffset.Now))
            {
                if (parsed.IsBugCheck)
                {
                    // The parser records that a path was written; this step confirms the dump is actually on
                    // disk. A parsed path with no file behind it means the dump never completed, which is the
                    // most useful thing to know about a crash that recorded no code.
                    var bug = parsed.BugCheck!;
                    events.Add(bug.DumpFile is not null && File.Exists(bug.DumpFile)
                        ? bug with { DumpPresent = true }
                        : bug with { DumpPresent = false, DumpFile = bug.DumpFile });
                }
                if (parsed.IsApplicationCrash) appCrashes++;
                if (parsed.IsSystemCrash) systemCrashes++;
            }
        }
        else
        {
            _logger.Warn("Bug check query failed", new { error = result.StandardError });
        }

        critical = await CountCriticalAsync(days, ct);
        DateTimeOffset? mostRecent = events.Count == 0 ? null : events.Max(e => e.Timestamp);
        return new CrashSummary(events, appCrashes, systemCrashes, critical, mostRecent, days);
    }

    private async Task<int> CountCriticalAsync(int days, CancellationToken ct)
    {
        var script =
            "(Get-WinEvent -FilterHashtable @{LogName='System'; Level=1; StartTime=(Get-Date).AddDays(" + days + ")} -ErrorAction SilentlyContinue " +
            "| Measure-Object).Count";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(45));
        return result.Success && int.TryParse(result.StandardOutput.Trim(), out var count) ? count : 0;
    }

    internal sealed record ParsedEvent(BugCheckEvent? BugCheck, bool IsBugCheck, bool IsApplicationCrash, bool IsSystemCrash);

    /// <summary>
    /// Parses Event ID 1001 messages, which Windows overloads: the same id covers bug checks, application
    /// crashes and unexpected shutdowns. Telling them apart is the whole value of reading the log rather than
    /// counting rows.
    /// </summary>
    /// <remarks>
    /// Returns a materialised list rather than yielding lazily, and every field is read inside the
    /// <see cref="JsonDocument"/>'s lifetime. A <see cref="JsonElement"/> is a view into its document: a
    /// <c>using</c> that closes at the end of a block, or a lazy iterator resumed after that block, hands back
    /// elements that throw <see cref="ObjectDisposedException"/> on first read. Parsing eagerly into
    /// self-contained records removes that trap.
    /// </remarks>
    internal static IReadOnlyList<ParsedEvent> ParseBugCheckEvents(string json, DateTimeOffset now)
    {
        var parsed = new List<ParsedEvent>();
        if (string.IsNullOrWhiteSpace(json)) return parsed;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in root.EnumerateArray())
                    AddBugCheckEvent(element, now, parsed);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                AddBugCheckEvent(root, now, parsed);
            }
        }
        catch (JsonException)
        {
            // A log that returns something unexpected is treated as "no evidence", never as a failure.
        }
        return parsed;
    }

    private static void AddBugCheckEvent(JsonElement element, DateTimeOffset now, List<ParsedEvent> parsed)
    {
        var timestamp = element.TryGetProperty("TimeCreated", out var t) && t.TryGetDateTimeOffset(out var when) ? when : now;
        var message = element.TryGetProperty("Message", out var m) ? m.GetString() ?? "" : "";
        if (message.Length == 0) return;

        var flat = message.Replace('\r', ' ').Replace('\n', ' ');

        // Bug check: "The computer has rebooted from a bugcheck. The bugcheck was: 0x9F (NAME) ..."
        if (flat.Contains("bugcheck", StringComparison.OrdinalIgnoreCase))
        {
            var dump = ExtractDumpPath(flat);
            parsed.Add(new ParsedEvent(
                new BugCheckEvent(timestamp, ExtractStopCode(flat), ExtractStopName(flat), dump, dump is not null, ExtractBucketId(flat)),
                IsBugCheck: true, IsApplicationCrash: false, IsSystemCrash: false));
            return;
        }

        // Application crash: "... faulting application name: foo.exe"
        if (flat.Contains("faulting application", StringComparison.OrdinalIgnoreCase) ||
            flat.Contains("application has terminated", StringComparison.OrdinalIgnoreCase) ||
            flat.Contains("Application Error", StringComparison.OrdinalIgnoreCase))
        {
            parsed.Add(new ParsedEvent(null, IsBugCheck: false, IsApplicationCrash: true, IsSystemCrash: false));
            return;
        }

        if (flat.Contains("unexpected shutdown", StringComparison.OrdinalIgnoreCase) ||
            flat.Contains("shutdown was unexpected", StringComparison.OrdinalIgnoreCase))
        {
            parsed.Add(new ParsedEvent(null, IsBugCheck: false, IsApplicationCrash: false, IsSystemCrash: true));
        }
    }

    /// <summary>
    /// Windows writes the stop code as a hex token, optionally followed by the symbolic name in brackets.
    /// </summary>
    /// <remarks>
    /// Matched rather than index-scanned: the same message also contains a Bucket ID, a parameter list and a
    /// dump path, and naive "find the first 0x and take the following characters" is how a dump path ends up
    /// losing its drive letter and a parameter list ends up in the stop-name field.
    /// </remarks>
    internal static class Patterns
    {
        /// <summary>
        /// A stop code as Windows records it: 2 to 8 hex digits. Two digits is the common case (<c>0x9F</c>,
        /// <c>0x1A</c>, <c>0xD1</c>), so a lower bound of 4 would skip the real code and match the Bucket ID
        /// further along the same message instead.
        /// </summary>
        internal static readonly Regex StopCode = new(@"\b0x[0-9A-Fa-f]{2,8}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static readonly Regex StopName = new(@"\b0x[0-9A-Fa-f]{2,8}\s*\(\s*([A-Za-z0-9_]+)\s*\)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>A full path with its drive letter, ending in the dump or driver extension.</summary>
        internal static readonly Regex DumpPath = new(@"\b[A-Za-z]:\\(?:[^""'<>|\r\n\0]+\\)*[^""'<>|\r\n\0]*\.(?:dmp|sys)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>The Bucket ID, which is the value that groups related crashes together.</summary>
        internal static readonly Regex BucketId = new(@"Bucket\s*(?:ID|Id)\s*[:=]\s*(0x[0-9A-Fa-f]+|\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }

    /// <summary>Reads the first <c>0x</c> stop code from a bugcheck message.</summary>
    internal static string? ExtractStopCode(string text)
    {
        var match = Patterns.StopCode.Match(text);
        return match.Success ? match.Value : null;
    }

    /// <summary>
    /// Reads the symbolic stop name from the brackets that follow the stop code, for example
    /// <c>0x9F (DRIVER_POWER_STATE_FAILURE)</c>. Returns null when Windows recorded a bare code.
    /// </summary>
    internal static string? ExtractStopName(string text)
    {
        var match = Patterns.StopName.Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// Reads the dump path with its drive letter intact, for example
    /// <c>C:\Windows\Minidump\071025-12345.dmp</c>.
    /// </summary>
    internal static string? ExtractDumpPath(string text)
    {
        var match = Patterns.DumpPath.Match(text);
        return match.Success ? match.Value : null;
    }

    /// <summary>Reads the Bucket ID that groups related crashes, or null when the message omits it.</summary>
    internal static string? ExtractBucketId(string text)
    {
        var match = Patterns.BucketId.Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    // --- WHEA hardware errors ----------------------------------------------

    /// <summary>Reads WHEA hardware errors and groups repeats by component.</summary>
    public async Task<OperationResult> DiagnoseHardwareErrorsAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var summary = await ReadHardwareErrorsAsync(DefaultDays, ct);
        ctx.Log(DiagnosticSeverity.Info, summary.Summary);

        if (summary.Events.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Success, "No WHEA hardware error events were reported.");
            return ctx.Complete(OperationResultKind.Information, summary.Summary);
        }

        foreach (var cluster in summary.Clusters)
        {
            var repeated = cluster.Count > 1;
            ctx.Find(
                repeated ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info,
                $"{cluster.Count} × {cluster.Component}",
                repeated
                    ? $"The same hardware component reported errors {cluster.Count} times between {cluster.First:yyyy-MM-dd} and {cluster.MostRecent:yyyy-MM-dd}. A repeated fault from one component is stronger evidence than a single event."
                    : $"A hardware error was reported on {cluster.MostRecent:yyyy-MM-dd}.",
                "Run the hardware vendor's diagnostics for this component. This is fault evidence, not a failure prediction.");
        }

        return ctx.Complete(summary.Clusters.Any(c => c.Count > 1) ? OperationResultKind.UserActionRequired : OperationResultKind.Information, summary.Summary);
    }

    /// <summary>Reads hardware errors from the WHEA operational log.</summary>
    public async Task<HardwareErrorSummary> ReadHardwareErrorsAsync(int days, CancellationToken ct = default)
    {
        var script =
            "Get-WinEvent -FilterHashtable @{LogName='Microsoft-Windows-WHEA-Logger'; StartTime=(Get-Date).AddDays(" + days + ")} -ErrorAction SilentlyContinue " +
            "| Select-Object -First " + MaxEvents + " TimeCreated,Id,MachineName,Message | ConvertTo-Json -Compress";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(45));
        var events = result.Success ? ParseHardwareErrors(result.StandardOutput, DateTimeOffset.Now) : [];
        if (!result.Success) _logger.Warn("WHEA query failed", new { error = result.StandardError });
        return new HardwareErrorSummary(events, ClusterHardwareErrors(events), days);
    }

    /// <summary>
    /// Parses WHEA events. The message shape varies between providers, so the component is taken from a set of
    /// known markers rather than assumed to be in one position.
    /// </summary>
    internal static IReadOnlyList<HardwareErrorEvent> ParseHardwareErrors(string json, DateTimeOffset now)
    {
        var events = new List<HardwareErrorEvent>();
        if (string.IsNullOrWhiteSpace(json)) return events;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in root.EnumerateArray())
                    AddHardwareError(element, now, events);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                AddHardwareError(root, now, events);
            }
        }
        catch (JsonException)
        {
            return events;
        }
        return events;
    }

    private static void AddHardwareError(JsonElement element, DateTimeOffset now, List<HardwareErrorEvent> events)
    {
        var timestamp = element.TryGetProperty("TimeCreated", out var t) && t.TryGetDateTimeOffset(out var when) ? when : now;
        var id = element.TryGetProperty("Id", out var i) && i.TryGetInt32(out var idValue) ? idValue : 0;
        var machine = element.TryGetProperty("MachineName", out var m) ? m.GetString() : null;
        var message = element.TryGetProperty("Message", out var msg) ? msg.GetString() ?? "" : "";
        var flat = message.Replace('\r', ' ').Replace('\n', ' ').Trim();

        events.Add(new HardwareErrorEvent(
            timestamp,
            ComponentOf(flat, id),
            DescribeWheaEvent(id),
            Truncate(flat, 240),
            string.IsNullOrWhiteSpace(machine) ? null : machine));
    }

    /// <summary>Names the WHEA event id, falling back to a neutral description for ids not in the list.</summary>
    private static string DescribeWheaEvent(int id) => id switch
    {
        17 => "Machine check exception",
        18 => "Corrected machine check",
        19 => "Corrected PCI error",
        20 => "Fatal machine check",
        46 => "Hardware error occurred",
        _ => "WHEA event"
    };

    /// <summary>Identifies the failing component from the message text.</summary>
    internal static string ComponentOf(string message, int eventId)
    {
        foreach (var marker in new[]
        {
            "PCIe", "PCI Express", "Processor", "CPU", "Memory", "NVDIMM", "EDAC",
            "Machine Check", "Cache", "Disk", "Storage", "Volatile", "Corrected", "Uncorrected"
        })
        {
            if (message.Contains(marker, StringComparison.OrdinalIgnoreCase)) return marker;
        }
        return eventId == 18 ? "Corrected hardware event" : eventId == 19 ? "PCIe hardware event" : "Unknown component";
    }

    /// <summary>Groups events by component so repeats are visible rather than averaged away.</summary>
    internal static IReadOnlyList<HardwareErrorCluster> ClusterHardwareErrors(IReadOnlyList<HardwareErrorEvent> events) =>
        events
            .GroupBy(e => e.Component, StringComparer.OrdinalIgnoreCase)
            .Select(g => new HardwareErrorCluster(
                g.Key,
                g.Count(),
                g.Min(e => e.Timestamp),
                g.Max(e => e.Timestamp)))
            .OrderByDescending(c => c.Count)
            .ThenBy(c => c.Component, StringComparer.Ordinal)
            .ToList();

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}
