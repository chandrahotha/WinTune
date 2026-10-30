using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// A Winsock/TCP reset is reachable only through the repair ladder.
/// </summary>
/// <remarks>
/// The catalog has always named it escalation-only, but the guard had no caller, so the CLI, a runbook step and
/// the cockpit ladder could all reach the critical operation without a diagnosis. These tests pin the entry points
/// that must refuse it, and the read-only surfaces that must keep working.
/// </remarks>
public sealed class ResetReachabilityTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-reset-{Guid.NewGuid():N}");

    [Fact]
    public async Task ADirectCliRunIsRefusedAsAUsageError()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);

            var outcome = await container.Cli.ExecuteAsync(ProCliService.Parse(["--run", "reset-network"]));

            Assert.Equal(ExitCodes.UsageError, outcome.ExitCode);
            Assert.Contains("escalation-only", outcome.StandardError, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task DescribeAndDryRunStillWork()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);

            var describe = await container.Cli.ExecuteAsync(ProCliService.Parse(["--describe", "reset-network"]));
            var dryRun = await container.Cli.ExecuteAsync(ProCliService.Parse(["--dry-run", "--run", "reset-network"]));

            Assert.Equal(ExitCodes.Success, describe.ExitCode);
            Assert.Contains("Winsock", describe.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(ExitCodes.Success, dryRun.ExitCode);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ARunbookStepCannotBypassTheLadder()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var definition = RunbookService.Single("reset-network");

            var run = await container.Runbooks.RunAsync(definition, "reset-only", container.Logger);

            Assert.Equal(OperationResultKind.Failed, run.Kind);
            Assert.Contains(run.Results, r => r.Summary.Contains("escalation-only", StringComparison.OrdinalIgnoreCase));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void TheLadderStillRefusesAResetWithoutADiagnosis()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var logger = new JsonlLogger(Path.Combine(root, "l.jsonl"));
            var escalation = new RepairEscalationService(logger);

            var decision = escalation.Evaluate(EscalationLevel.SystemReset, assessment: null);

            Assert.False(decision.Allowed);
            Assert.Contains("diagnosis", decision.Explanation, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
    }
}
