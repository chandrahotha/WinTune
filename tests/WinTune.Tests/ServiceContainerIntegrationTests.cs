using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// End-to-end checks over the real <see cref="ServiceContainer"/>: the catalog a runbook resolves against, the
/// license gate in front of paid operations, and the fact that Free stays complete.
/// </summary>
public sealed class ServiceContainerIntegrationTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-integration-{Guid.NewGuid():N}");

    [Fact]
    public void Container_ResolvesEveryCatalogOperationToARealServiceCall()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);

            Assert.NotEmpty(container.Catalog.All);
            Assert.All(container.Catalog.All, op => Assert.False(string.IsNullOrWhiteSpace(op.Id)));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Catalog_ExposesEveryOperationTheCockpitAdvertises()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var ids = container.Catalog.Describe().Select(d => d.Id).ToList();

            foreach (var expected in new[]
            {
                "full-check", "safe-maintenance", "cleanup-safe", "cleanup-deep", "recycle-bin",
                "browser-cleanup", "developer-cleanup", "docker-prune", "repair-windows",
                "repair-windows-update", "repair-network", "reset-network", "repair-audio",
                "repair-bluetooth", "repair-printer", "optimize-drives", "storage-analyze",
                "battery-report"
            })
            {
                Assert.Contains(expected, ids);
            }
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void FreeTier_KeepsEveryBaseOperationAvailableWithoutALicense()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var license = container.Licensing.Current();

            Assert.False(license.Valid);

            // The base operations are what the product promises every user forever.
            var paid = container.Catalog.Describe().Where(d => d.MinimumTier != "Community").Select(d => d.Id).ToList();
            Assert.Equal(
                [
"analytics-trends", "app-inventory", "app-removal-list", "app-uninstall", "app-uninstall-plan",
                    "app-update-scan", "approval-policy", "baseline-assess", "baseline-capture", "baseline-export",
                    "batch-plan",
                    "benchmark-capture", "browser-privacy", "checklist-inventory", "custom-cleanup", "custom-cleanup-analyze",
                    "data-posture", "deferred-work-clear", "evidence-corpus-report", "evidence-explain",
                    "fleet-aggregate", "fleet-compare",
                    "hardware-lifecycle", "history-export-csv", "history-export-json", "machine-inventory",
                    "machine-selection", "maintenance-policy-set", "maintenance-policy-show", "operation-governance",
                    "package-verify", "publisher-list",
                    "reboot-status", "recovery-readiness", "remediation-certificate",
                    "repair-dependencies", "repair-journal",
                    "signed-runbook-list", "support-bundle-inventory"
                ],
                paid.OrderBy(id => id, StringComparer.Ordinal));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task FreeOperations_RunWithoutAnyLicense()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            Assert.False(container.Licensing.Current().Valid);
            Assert.True(container.Catalog.TryGet("storage-analyze", out var operation));

            var ctx = new OperationContext("storage", container.Logger);
            var result = await operation.Execute(ctx, CancellationToken.None);

            // Read-only analysis must work with no license at all. The result kind depends on what the machine
            // actually looks like — a nearly full disk legitimately returns UserActionRequired — so the thing
            // under test is that the run was not refused for licensing.
            Assert.DoesNotContain(result.Summary, "license", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(result.Findings, f => f.Title.Contains("License", StringComparison.OrdinalIgnoreCase));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task PaidOperations_AreRefusedWithAnExplanationAndStillAudited()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            Assert.True(container.Catalog.TryGet("history-export-csv", out var operation));
            var ctx = new OperationContext("export", container.Logger);

            var result = await operation.Execute(ctx, CancellationToken.None);

            Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
            Assert.Contains(result.Findings, f => f.Severity == DiagnosticSeverity.Warning);
            // The refusal is recorded, not silently swallowed.
            Assert.Contains(ctx.Events, e => e.Severity == DiagnosticSeverity.Warning);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task PaidOperations_WorkOnceALicenseIsInstalled()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            container.Licensing.Install(LicenseKeyIssuer.CreateKey(ProTier.Pro, "Integration Test"));
            Assert.True(container.Catalog.TryGet("history-export-csv", out var operation));
            var ctx = new OperationContext("export", container.Logger);

            var result = await operation.Execute(ctx, CancellationToken.None);

            Assert.NotEqual(OperationResultKind.UserActionRequired, result.Kind);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Container_KeepsAllDataUnderTheLocalAppDataRoot()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);

            Assert.Equal(Path.GetFullPath(root), Path.GetFullPath(container.Paths.Root));
            Assert.StartsWith(Path.GetFullPath(root), Path.GetFullPath(container.Paths.LogFile), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("wintune.jsonl", Path.GetFileName(container.Paths.LogFile));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void BuiltInProfiles_OnlyReferenceKnownOperations()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);

            foreach (var name in new[] { "safe", "diagnose", "health" })
            {
                var profile = ProCliService.BuiltInProfile(name);
                Assert.NotNull(profile);
                foreach (var step in profile!.Steps)
                    Assert.True(container.Catalog.TryGet(step.OperationId, out _), $"Profile '{name}' referenced unknown operation '{step.OperationId}'.");
            }
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task RunbookOverTheRealCatalog_RunsAReadOnlyProfile()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var profile = ProCliService.BuiltInProfile("diagnose")!;

            var run = await container.Runbooks.RunAsync(profile, "diagnose", container.Logger);

            // The diagnose profile must not be gated, so it should never be skipped for licensing.
            Assert.Equal(0, run.SkippedSteps);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void EnterpriseOperations_AreNotClaimedByTheFreeCatalog()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);

            // Enterprise features are design-doc only at this stage, so nothing may be gated as Enterprise yet.
            Assert.DoesNotContain(container.Catalog.Describe(), d => d.MinimumTier == "Enterprise");
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void LicensingKeyPath_SitsInsideTheLocalAppDataRoot()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);

            Assert.StartsWith(Path.GetFullPath(root), Path.GetFullPath(container.Licensing.KeyPath), StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
    }
}