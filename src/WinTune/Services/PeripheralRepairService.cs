using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class PeripheralRepairService
{
    private readonly PowerShellRunner _ps;
    private readonly IProcessExecutor _processes;

    public PeripheralRepairService(PowerShellRunner ps, IProcessExecutor processes) => (_ps, _processes) = (ps, processes);

    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var services = await ReadServicesAsync(ctx, ct);
        foreach (var svc in services)
            ctx.Log(svc.Status.Equals("Running", StringComparison.OrdinalIgnoreCase) ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning,
                $"{svc.DisplayName}: {svc.Status} / {svc.StartType}");

        var pnp = await _ps.RunAsync("Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.ProblemCode -and $_.ProblemCode -ne 0 } | Select-Object Status,Class,FriendlyName,ProblemCode,InstanceId | ConvertTo-Json -Compress", false, ct, TimeSpan.FromSeconds(45));
        var devices = PowerShellJson.Read(pnp, MapProblemDevice, _ => true, "Plug and Play problem device query");
        if (devices.Status == QueryOutputStatus.Malformed)
        {
            // A query fault is neither "devices have problems" nor "no devices have problems"; it is reported
            // as what it is instead of the raw JSON the previous version put in the finding.
            ctx.Log(DiagnosticSeverity.Warning, "The Plug and Play device query returned output WinTune could not parse, so device problems are not known from this source.");
            if (devices.Detail is not null) ctx.Log(DiagnosticSeverity.Info, devices.Detail);
        }
        else if (devices.Items.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Success, "No present Plug and Play problem devices were returned.");
        }
        else
        {
            ctx.Find(DiagnosticSeverity.Warning, "Windows reports device problems",
                $"{devices.Items.Count} present device(s) report a non-zero problem code.",
                "Open Device Manager for the affected hardware.");
            foreach (var device in devices.Items)
                ctx.Log(DiagnosticSeverity.Info, $"{device.FriendlyName} (class {device.Class}): status {device.Status}, problem code {device.ProblemCode}.");
        }

        return ctx.Complete(ctx.Findings.Any(f => f.Severity == DiagnosticSeverity.Error) ? OperationResultKind.UserActionRequired : OperationResultKind.Information,
            "Audio, Bluetooth, printing and Plug and Play device health was reviewed.");
    }

    /// <summary>One problem device, materialised while the JSON document is open.</summary>
    private sealed record ProblemDevice(string Status, string Class, string FriendlyName, string ProblemCode, string InstanceId);

    private static ProblemDevice? MapProblemDevice(System.Text.Json.JsonElement element)
    {
        if (element.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
        return new ProblemDevice(
            Str(element, "Status"),
            Str(element, "Class"),
            Str(element, "FriendlyName"),
            Str(element, "ProblemCode"),
            Str(element, "InstanceId"));

        static string Str(System.Text.Json.JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }

    public Task<OperationResult> RepairAudioAsync(OperationContext ctx, CancellationToken ct = default) => RestartServicesAsync(ctx, new[] { ("AudioEndpointBuilder", "Audio Endpoint Builder"), ("Audiosrv", "Windows Audio") }, "Audio", ct);
    public Task<OperationResult> RepairBluetoothAsync(OperationContext ctx, CancellationToken ct = default) => RestartServicesAsync(ctx, new[] { ("bthserv", "Bluetooth Support Service") }, "Bluetooth", ct);

    public async Task<OperationResult> RepairPrinterAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ctx.Step("Diagnose Print Spooler before repair");
        var before = await ReadServicesAsync(ctx, ct);
        var spoolerBefore = before.FirstOrDefault(s => s.Name.Equals("Spooler", StringComparison.OrdinalIgnoreCase));
        if (spoolerBefore is null)
            ctx.Find(DiagnosticSeverity.Warning, "Print Spooler service was not found", "The Spooler service is not present or could not be queried.", "Confirm the Print Spooler feature is installed before repairing printing.");
        else
            ctx.Log(spoolerBefore.Status.Equals("Running", StringComparison.OrdinalIgnoreCase) ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, $"Print Spooler: {spoolerBefore.Status} / {spoolerBefore.StartType} before repair");

        var spool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "spool", "PRINTERS");
        ctx.Log(DiagnosticSeverity.Info, HasQueuedSpoolFiles(spool) ? "Queued spool files are present and will be cleared." : "No queued spool files were present before repair.");

        ctx.Step("Stop spooler, purge spool queue, and restart spooler (one administrator approval)");
        var repair = await _ps.RunAsync(RepairPrinterScript(), true, ct, TimeSpan.FromMinutes(4));
        var stopCode = MarkerReader.ReadInt(repair.StandardOutput, SpoolStopMarker);
        var cleared = MarkerReader.ReadLong(repair.StandardOutput, SpoolClearedMarker);
        var startCode = MarkerReader.ReadInt(repair.StandardOutput, SpoolStartMarker);

        ctx.Log(stopCode == 0 ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, $"Print Spooler stop exit code: {stopCode}");
        ctx.Log(DiagnosticSeverity.Info, $"Cleared approximately {CleanupService.FormatBytes(Math.Max(0, cleared))} of queued print spool data.");
        ctx.Log(startCode == 0 ? DiagnosticSeverity.Success : DiagnosticSeverity.Error, $"Print Spooler start exit code: {startCode}");

        // Verify by reading the real service state and the queue, not by trusting the start exit code.
        ctx.Step("Verify Print Spooler");
        var after = await ReadServicesAsync(ctx, ct);
        var spoolerAfter = after.FirstOrDefault(s => s.Name.Equals("Spooler", StringComparison.OrdinalIgnoreCase));
        var running = spoolerAfter is not null && spoolerAfter.Status.Equals("Running", StringComparison.OrdinalIgnoreCase);
        if (spoolerAfter is not null) ctx.Log(running ? DiagnosticSeverity.Success : DiagnosticSeverity.Error, $"Print Spooler: {spoolerAfter.Status} after repair.");
        else ctx.Log(DiagnosticSeverity.Warning, "Print Spooler state could not be re-read after the restart.");

        var remaining = HasQueuedSpoolFiles(spool);
        if (remaining)
            ctx.Find(DiagnosticSeverity.Warning, "Queued print jobs remain on disk", $"Files remain in {spool}.", "Open the active print queue in Settings → Devices → Printers & scanners, cancel the stuck jobs, then retry.");
        if (!running)
            ctx.Find(DiagnosticSeverity.Error, "Print Spooler is not running after repair", $"Observed state: {spoolerAfter?.Status ?? "unknown"}.", "Open Services, review the Spooler dependencies (RPC, HTTP), then retry or restart Windows.");

        var ok = running && !remaining;
        return ctx.Complete(ok ? OperationResultKind.Fixed : OperationResultKind.UserActionRequired, ok ? "Print Spooler was restarted, verified running and the queued spool files were cleared." : "Printer repair was attempted but the spooler or the print queue could not be fully verified.");
    }

    public static long ClearQueuedSpoolFiles(string spoolDirectory, Action<string>? onError = null, CancellationToken ct = default, OperationContext? ctx = null)
    {
        long cleared = 0;
        if (!Directory.Exists(spoolDirectory)) return 0;
        var winSpool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "spool", "PRINTERS");
        bool isApproved = FileSafety.IsApprovedCleanupRoot(spoolDirectory) || FileSafety.IsPathWithin(spoolDirectory, winSpool);
        if (!isApproved)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"Refusing to clear spool files from non-approved directory: {spoolDirectory}");
            return 0;
        }

        int skipped = 0;
        foreach (var file in FileSafety.EnumerateFilesSafe(spoolDirectory, ct))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsQueuedSpoolFile(file)) continue;
            if (FileSafety.IsProtectedPath(file))
            {
                skipped++;
                ctx?.Log(DiagnosticSeverity.Warning, $"Skipped protected spool file: {file}");
                continue;
            }
            try
            {
                var info = new FileInfo(file);
                var length = info.Exists ? info.Length : 0;
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
                cleared += length;
            }
            catch (Exception ex)
            {
                skipped++;
                onError?.Invoke($"{file}: {ex.Message}");
                ctx?.Log(DiagnosticSeverity.Warning, $"Spool file locked/inaccessible: {file} ({ex.GetType().Name})");
            }
        }
        if (skipped > 0)
        {
            ctx?.Log(DiagnosticSeverity.Info, $"Spool queue clearance skipped {skipped} locked or protected item(s).");
        }
        return cleared;
    }

    public static bool HasQueuedSpoolFiles(string spoolDirectory, OperationContext? ctx = null)
    {
        try
        {
            return Directory.Exists(spoolDirectory) && Directory.EnumerateFiles(spoolDirectory).Any(IsQueuedSpoolFile);
        }
        catch (Exception ex)
        {
            ctx?.Log(DiagnosticSeverity.Info, $"Spool queue check for '{spoolDirectory}' failed: {ex.GetType().Name} - {ex.Message}");
            return false;
        }
    }

    private static bool IsQueuedSpoolFile(string file) =>
        file.EndsWith(".spl", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".shd", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the current state of the peripheral services. Callers pass their <see cref="OperationContext"/>
    /// so a query that returns unreadable output is logged rather than silently becoming "no services".
    /// </summary>
    public async Task<IReadOnlyList<ServiceStatusInfo>> ReadServicesAsync(OperationContext? ctx = null, CancellationToken ct = default)
    {
        var names = new[] { "Audiosrv", "AudioEndpointBuilder", "bthserv", "Spooler", "Dhcp", "Dnscache", "WlanSvc", "wuauserv", "bits" };
        var query = await ServiceStatusQuery.RunAsync(_ps, names, ct, TimeSpan.FromSeconds(30));
        if (query.Status is QueryOutputStatus.Malformed or QueryOutputStatus.Failed)
        {
            // The previous version swallowed this and returned an empty list, which every caller then read as
            // "the services are not there" - a query fault reported as a machine finding.
            ctx?.Log(DiagnosticSeverity.Warning, query.Status == QueryOutputStatus.Failed
                ? "The peripheral service query did not complete."
                : "The peripheral service query returned output WinTune could not parse.");
            if (query.Detail is not null) ctx?.Log(DiagnosticSeverity.Info, query.Detail);
            return [];
        }
        return query.Items
            .Select(r => new ServiceStatusInfo(r.Name, r.DisplayName, r.Status, r.StartType, false))
            .ToArray();
    }

    private async Task<OperationResult> RestartServicesAsync(OperationContext ctx, IReadOnlyList<(string Name, string Label)> services, string area, CancellationToken ct)
    {
        ctx.Step($"Diagnose {area} services before repair");
        var before = await ReadServicesAsync(ctx, ct);
        foreach (var svc in services)
        {
            var state = before.FirstOrDefault(s => s.Name.Equals(svc.Name, StringComparison.OrdinalIgnoreCase));
            if (state is null)
                ctx.Find(DiagnosticSeverity.Warning, $"{svc.Label} was not found", "The service is not present or could not be queried.", $"Confirm the {area} feature and its driver are installed before repairing it.");
            else
                ctx.Log(state.Status.Equals("Running", StringComparison.OrdinalIgnoreCase) ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, $"{svc.Label}: {state.Status} / {state.StartType} before repair");
        }

        // One elevated session restarts the whole area, so an area repair costs a single UAC approval
        // instead of one per stop/start pair. The authoritative outcome is still the re-read state below.
        ctx.Step($"Restart {area} services (one administrator approval)");
        var restart = await _ps.RunAsync(RestartServicesScript(services.Select(s => s.Name)), true, ct, TimeSpan.FromMinutes(5));
        foreach (var failure in ParseRestartFailures(restart.StandardOutput))
            ctx.Log(failure.Starting ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                $"{failure.Service}: {(failure.Starting ? "start" : "stop")} did not succeed inside the elevated restart (the service may already have been in that state).");

        // Verification reads the real service state instead of trusting the start exit code.
        ctx.Step($"Verify {area} services");
        var after = await ReadServicesAsync(ctx, ct);
        if (after.Count == 0)
        {
            ctx.Find(DiagnosticSeverity.Warning, $"{area} service state could not be verified", "Service state could not be read after the restart.", "Open Services and confirm the state manually before trusting this repair.");
            return ctx.Complete(OperationResultKind.UserActionRequired, $"{area} repair was attempted but the service state could not be verified.");
        }

        var notRunning = new List<string>();
        foreach (var svc in services)
        {
            var state = after.FirstOrDefault(s => s.Name.Equals(svc.Name, StringComparison.OrdinalIgnoreCase));
            var running = state is not null && state.Status.Equals("Running", StringComparison.OrdinalIgnoreCase);
            ctx.Log(state is null ? DiagnosticSeverity.Warning : running ? DiagnosticSeverity.Success : DiagnosticSeverity.Error, $"{svc.Label}: {state?.Status ?? "not found"} after repair.");
            if (!running) notRunning.Add($"{svc.Label} ({(state?.Status ?? "not found")})");
        }

        if (notRunning.Count > 0)
        {
            ctx.Find(DiagnosticSeverity.Error, $"{area} services are not running after repair", string.Join(", ", notRunning), "Open Services, review the service dependencies and the Windows event log, then retry or restart Windows.");
            return ctx.Complete(OperationResultKind.UserActionRequired, $"{area} repair was attempted; one or more services are still not running.");
        }
        return ctx.Complete(OperationResultKind.Fixed, $"{area} services were restarted and verified running.");
    }

    internal const string StopFailedMarker = MarkerReader.Prefix + "STOP-FAILED=";
    internal const string StartFailedMarker = MarkerReader.Prefix + "START-FAILED=";

    internal const string SpoolStopMarker = MarkerReader.Prefix + "SPOOL-STOP-EXIT=";
    internal const string SpoolClearedMarker = MarkerReader.Prefix + "SPOOL-CLEARED-BYTES=";
    internal const string SpoolStartMarker = MarkerReader.Prefix + "SPOOL-START-EXIT=";

    /// <summary>
    /// Batches stopping the print spooler, clearing queued spool files with administrator rights, and starting the spooler into one elevated session.
    /// </summary>
    internal static string RepairPrinterScript() =>
        """
        $ErrorActionPreference='Continue';
        $LASTEXITCODE=-1; $stop = & net.exe stop spooler 2>&1 | Out-String; $stopCode = $LASTEXITCODE; Write-Output $stop; Write-Output ('WINKKIT-SPOOL-STOP-EXIT=' + $stopCode);
        $cleared = 0;
        $spoolDir = Join-Path $env:windir 'System32\spool\PRINTERS';
        if (Test-Path -LiteralPath $spoolDir) {
            Get-ChildItem -LiteralPath $spoolDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -match '^\.(spl|shd)$' } | ForEach-Object {
                try {
                    $len = $_.Length;
                    Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop;
                    $cleared += $len;
                } catch { Write-Output ('WINKKIT-SPOOL-WARN=' + $_.FullName) }
            }
        }
        Write-Output ('WINKKIT-SPOOL-CLEARED-BYTES=' + $cleared);
        $LASTEXITCODE=-1; $start = & net.exe start spooler 2>&1 | Out-String; $startCode = $LASTEXITCODE; Write-Output $start; Write-Output ('WINKKIT-SPOOL-START-EXIT=' + $startCode);
        """;

    /// <summary>
    /// Restarts every service of one area inside a single elevated PowerShell session.
    /// </summary>
    /// <remarks>
    /// Windows has no API for batching UAC approvals, so grouping the whole area into one script is what
    /// keeps an area repair at one approval instead of one per stop/start pair. All stops happen before any
    /// start, which is also more correct for services that depend on each other. Internal so tests can
    /// assert the batching and the ordering without restarting anything on the test machine.
    /// </remarks>
    internal static string RestartServicesScript(IEnumerable<string> services)
    {
        var list = string.Join(",", services.Select(s => $"'{s}'"));
        return $$"""
            $ErrorActionPreference='Continue';
            $targets=@({{list}});
            foreach($name in $targets){ try { Stop-Service -Name $name -Force -ErrorAction Stop } catch { Write-Output ('WINKKIT-STOP-FAILED=' + $name) } }
            foreach($name in $targets){ try { Start-Service -Name $name -ErrorAction Stop } catch { Write-Output ('WINKKIT-START-FAILED=' + $name) } }
            """;
    }

    /// <summary>Returns the services the elevated restart script reported as failing to stop or start.</summary>
    internal static IReadOnlyList<(bool Starting, string Service)> ParseRestartFailures(string output)
    {
        var failures = new List<(bool Starting, string Service)>();
        foreach (var line in MarkerReader.ReadLines(output, StopFailedMarker))
            failures.Add((false, line[StopFailedMarker.Length..]));
        foreach (var line in MarkerReader.ReadLines(output, StartFailedMarker))
            failures.Add((true, line[StartFailedMarker.Length..]));
        return failures;
    }
}
