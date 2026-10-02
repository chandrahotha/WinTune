using WinTune.Models;

namespace WinTune.Services;

public sealed class MaintenanceService
{
    private readonly SystemHealthService _health;
    private readonly CleanupService _cleanup;
    private readonly StorageService _storage;
    private readonly NetworkService _network;
    private readonly RepairService _repair;
    private readonly OptimizationService _optimization;
    private readonly DeveloperCleanupService _developer;
    private readonly DockerService _docker;
    private readonly DeviceService _devices;
    private readonly StartupService _startup;
    private readonly BrowserCleanupService _browsers;
    private readonly SecurityService _security;
    private readonly EventDiagnosticsService _events;
    private readonly PerformanceService _performance;
    private readonly PeripheralRepairService _peripherals;
    private readonly PowerService _power;
    private readonly WindowsServiceHealthService _windowsServices;

    public MaintenanceService(SystemHealthService health, CleanupService cleanup, StorageService storage, NetworkService network, RepairService repair, OptimizationService optimization, DeveloperCleanupService developer, DockerService docker, DeviceService devices, StartupService startup, BrowserCleanupService browsers, SecurityService security, EventDiagnosticsService events, PerformanceService performance, PeripheralRepairService peripherals, PowerService power, WindowsServiceHealthService windowsServices)
    {
        _health = health; _cleanup = cleanup; _storage = storage; _network = network; _repair = repair; _optimization = optimization; _developer = developer; _docker = docker; _devices = devices; _startup = startup; _browsers = browsers; _security = security; _events = events; _performance = performance; _peripherals = peripherals; _power = power; _windowsServices = windowsServices;
    }

    public async Task<OperationResult> FullCheckAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ctx.Step("System health"); await _health.DiagnoseAsync(ctx, ct);
        ctx.Step("Storage"); await _storage.AnalyzeAsync(ctx, ct);
        ctx.Step("Network"); await _network.DiagnoseAsync(ctx, ct);
        ctx.Step("Devices and peripherals"); await _devices.DiagnoseAsync(ctx, ct); await _peripherals.DiagnoseAsync(ctx, ct);
        ctx.Step("Windows services"); await _windowsServices.DiagnoseAsync(ctx, ct);
        ctx.Step("Performance"); await _performance.AnalyzeAsync(ctx, ct);
        ctx.Step("Startup"); await _startup.AnalyzeAsync(ctx, ct);
        ctx.Step("Security"); await _security.DiagnoseAsync(ctx, ct);
        ctx.Step("Recent Windows errors"); await _events.DiagnoseRecentErrorsAsync(ctx, ct);
        ctx.Step("Developer and browser cache analysis"); await _developer.AnalyzeAsync(ctx, ct); await _browsers.AnalyzeAsync(ctx, ct);
        ctx.Step("Power"); await _power.DiagnoseAsync(ctx, ct);
        var errors = ctx.Findings.Count(f => f.Severity == DiagnosticSeverity.Error);
        var warnings = ctx.Findings.Count(f => f.Severity == DiagnosticSeverity.Warning);
        return ctx.Complete(errors > 0 ? OperationResultKind.UserActionRequired : OperationResultKind.Information, $"Full check completed: {errors} error(s), {warnings} warning(s). No repair changes were made by Full Check.");
    }

    public async Task<OperationResult> SafeMaintenanceAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var clean = await _cleanup.CleanSafeAsync(ctx, ct);
        await _storage.AnalyzeAsync(ctx, ct); await _developer.AnalyzeAsync(ctx, ct); await _browsers.AnalyzeAsync(ctx, ct);
        return ctx.Complete(clean.Kind == OperationResultKind.Completed ? OperationResultKind.Completed : OperationResultKind.Information, "Safe maintenance completed. No user documents, passwords, browser cookies or Docker volumes were targeted.", reclaimedBytes: clean.ReclaimedBytes);
    }

}
