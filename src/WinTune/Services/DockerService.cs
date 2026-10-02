using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class DockerService
{
    private readonly IProcessExecutor _processes;
    public DockerService(IProcessExecutor processes) => _processes = processes;

    public string? LastSummary { get; private set; }

    public async Task<OperationResult> AnalyzeAsync(OperationContext ctx, CancellationToken ct = default)
    {
        if (!await IsAvailableAsync(ct, ctx))
        {
            ctx.Log(DiagnosticSeverity.Info, "Docker daemon is not available; nothing was analyzed. Start Docker Desktop to use this operation.");
            LastSummary = null;
            return ctx.Complete(OperationResultKind.Information, "Docker daemon is not available.");
        }
        var result = await _processes.RunAsync("docker.exe", "system df", false, ct, TimeSpan.FromMinutes(2));
        if (!result.Success)
        {
            ctx.Find(DiagnosticSeverity.Warning, "Docker analysis failed", result.StandardError.Trim(), "Start Docker Desktop and retry.");
            LastSummary = null;
            return ctx.Complete(OperationResultKind.UserActionRequired, "Docker was detected but its daemon could not be queried.");
        }
        var lines = result.StandardOutput.Split(Environment.NewLine.ToCharArray(), StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines.Take(160)) ctx.Log(DiagnosticSeverity.Info, line.Trim());

        // Extract reclaimable summary from table if present
        var reclaimableParts = new List<string>();
        foreach (var line in lines.Skip(1))
        {
            var cols = line.Split([' '], StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length >= 4 && !cols[0].Equals("Local", StringComparison.OrdinalIgnoreCase))
            {
                reclaimableParts.Add($"{cols[0]}: {cols[^1]} reclaimable");
            }
        }
        LastSummary = reclaimableParts.Count > 0 ? string.Join(", ", reclaimableParts) : "reclaimable items detected";

        return ctx.Complete(OperationResultKind.Information, $"Docker storage analysis completed ({LastSummary}).");
    }

    public Task<bool> IsAvailableAsync(CancellationToken ct = default, OperationContext? ctx = null) => IsAvailableCoreAsync(ct, ctx);

    private async Task<bool> IsAvailableCoreAsync(CancellationToken ct, OperationContext? ctx = null)
    {
        try
        {
            var result = await _processes.RunAsync("docker.exe", "info", false, ct, TimeSpan.FromSeconds(30));
            return result.Success;
        }
        catch (Exception ex)
        {
            ctx?.Log(DiagnosticSeverity.Info, $"Docker info check failed: {ex.GetType().Name} - {ex.Message}");
            return false;
        }
    }

    public async Task<OperationResult> SafePruneAsync(OperationContext ctx, CancellationToken ct = default)
    {
        if (!await IsAvailableAsync(ct))
        {
            ctx.Log(DiagnosticSeverity.Info, "Docker is not available; nothing was removed.");
            return ctx.Complete(OperationResultKind.Information, "Docker is not available; nothing was removed.");
        }
        ctx.Log(DiagnosticSeverity.Info, "Docker volumes are intentionally excluded from safe prune.");
        var steps = new[]
        {
            ("container prune -f", "Remove stopped containers"),
            ("network prune -f", "Remove unused networks"),
            ("image prune -f", "Remove dangling images"),
            ("builder prune -f", "Remove unused build cache")
        };
        var ok = true;
        foreach (var (args, label) in steps)
        {
            ct.ThrowIfCancellationRequested();
            ctx.Step(label);
            var result = await _processes.RunAsync("docker.exe", args, false, ct, TimeSpan.FromMinutes(10));
            ctx.Log(result.Success ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, label + " exit code: " + result.ExitCode);
            ok &= result.Success;
        }
        return ctx.Complete(ok ? OperationResultKind.Completed : OperationResultKind.UserActionRequired,
            ok ? "Docker safe prune completed. Volumes were not touched." : "Docker safe prune partially completed; review the logged exit codes.");
    }
}

