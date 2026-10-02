using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// The guardrails that matter most: a paid feature must not be able to widen what the application is allowed
/// to delete, and automation must not be able to name something the application does not already do.
/// </summary>
public sealed class SafetyBoundaryTests
{
    private static (CustomCleanupService Service, ProLicensingService License, string Root) NewCustom(bool licensed)
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-custom-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var logger = new JsonlLogger(Path.Combine(root, "custom-test.jsonl"));
        var license = new ProLicensingService(logger, root);
        if (licensed) license.Install(ProLicensingService.CreateKey(ProTier.Pro, "Test"));
        return (new CustomCleanupService(root, license, logger), license, root);
    }

    [Fact]
    public void CustomCleanup_RefusesFeatureWithoutLicense()
    {
        var (service, _, root) = NewCustom(licensed: false);
        try
        {
            var result = service.Register(Path.GetTempPath(), "temp");

            Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void CustomCleanup_RefusesProtectedUserFolders()
    {
        var (service, _, root) = NewCustom(licensed: true);
        try
        {
            foreach (var folder in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            })
            {
                if (string.IsNullOrEmpty(folder)) continue;
                var result = service.Register(folder, "should be refused");
                Assert.Equal(OperationResultKind.Failed, result.Kind);
                // The refusal reason differs by folder (protected location vs. profile root) but it must
                // always explain itself rather than just failing.
                Assert.False(string.IsNullOrWhiteSpace(result.Summary));
                Assert.True(
                    new[] { "protected", "profile", "documents", "desktop", "downloads", "program files", "windows" }
                        .Any(word => result.Summary.Contains(word, StringComparison.OrdinalIgnoreCase)),
                    $"The refusal reason should explain itself, but was: {result.Summary}");
            }
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void CustomCleanup_RefusesAFolderThatContainsProtectedLocations()
    {
        var (service, _, root) = NewCustom(licensed: true);
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(profile) || !Directory.Exists(profile)) return;

            var result = service.Register(profile, "should be refused");

            Assert.Equal(OperationResultKind.Failed, result.Kind);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void IsProfileRootOrAbove_DetectsTheProfileAndItsAncestors()
    {
        var profile = Path.Combine("C:", "Users", "Someone");

        Assert.True(CustomCleanupService.IsProfileRootOrAbove(profile, profile));
        Assert.True(CustomCleanupService.IsProfileRootOrAbove("C:\\Users", profile));
        Assert.True(CustomCleanupService.IsProfileRootOrAbove("C:\\", profile));
        Assert.False(CustomCleanupService.IsProfileRootOrAbove(Path.Combine("C:", "Users", "Someone", "AppData", "Local", "Temp"), profile));
        Assert.False(CustomCleanupService.IsProfileRootOrAbove(Path.Combine("C:", "Users", "SomeoneElse"), profile));
    }

    [Fact]
    public void CustomCleanup_RefusesWindowsDirectory()
    {
        var (service, _, root) = NewCustom(licensed: true);
        try
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrEmpty(windows)) return;

            var result = service.Register(windows, "should be refused");

            Assert.Equal(OperationResultKind.Failed, result.Kind);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void CustomCleanup_RefusesDriveRoot()
    {
        var (service, _, root) = NewCustom(licensed: true);
        try
        {
            var result = service.Register("C:\\", "should be refused");

            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Contains("root", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void CustomCleanup_RefusesNonExistentPath()
    {
        var (service, _, root) = NewCustom(licensed: true);
        try
        {
            var result = service.Register(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}"), "nope");

            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Contains("does not exist", result.Summary);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void CustomCleanup_RefusesSymlinkedTargetSoDeletionCannotBeRedirected()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), $"wintune-link-{Guid.NewGuid():N}");
        var realTarget = Path.Combine(baseDir, "real");
        var linkPath = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(realTarget);
        try
        {
            Directory.CreateSymbolicLink(linkPath, realTarget);
            var reason = CustomCleanupService.RefuseReason(linkPath);

            Assert.NotNull(reason);
            Assert.Contains("link", reason!, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { /* symlink creation needs privileges that are not required for this test to be meaningful */ }
        finally { TryDelete(baseDir); }
    }

    [Fact]
    public void CustomCleanup_RegistersAnOrdinaryFolder()
    {
        var (service, _, root) = NewCustom(licensed: true);
        var target = Path.Combine(Path.GetTempPath(), $"wintune-buildcache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(target);
        try
        {
            var result = service.Register(target, "build cache");

            Assert.Equal(OperationResultKind.Completed, result.Kind);
            Assert.Single(service.List());

            var again = service.Register(target, "build cache");
            Assert.Equal(OperationResultKind.Failed, again.Kind);
            Assert.Contains("already registered", again.Summary);
        }
        finally { TryDelete(root); TryDelete(target); }
    }

    [Fact]
    public void CustomCleanup_RemovesRegisteredTarget()
    {
        var (service, _, root) = NewCustom(licensed: true);
        var target = Path.Combine(Path.GetTempPath(), $"wintune-buildcache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(target);
        try
        {
            service.Register(target, "cache");
            Assert.Single(service.List());

            var removed = service.Remove(target);

            Assert.Equal(OperationResultKind.Completed, removed.Kind);
            Assert.Empty(service.List());
        }
        finally { TryDelete(root); TryDelete(target); }
    }

    [Fact]
    public async Task CustomCleanup_CleanWithNoTargetsIsANoOp()
    {
        var (service, _, root) = NewCustom(licensed: true);
        try
        {
            var ctx = new OperationContext("clean", new JsonlLogger(Path.Combine(root, "op.jsonl")));

            var result = await service.CleanAsync(ctx);

            Assert.Equal(OperationResultKind.Information, result.Kind);
            Assert.Contains("no custom cleanup targets", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void OperationCatalog_RejectsProEntryDeclaredAsFree()
    {
        var (service, _, root) = NewCustom(licensed: true);
        try
        {
            var catalog = OperationCatalog.Build(ServiceContainer.Create(root), new ContractRegistry());
            var fake = new CatalogOperation("sneaky", "Sneaky", "Test", ProTier.Community, false, false,
                (_, _) => Task.FromResult((OperationResult)null!));

            var ex = Assert.Throws<InvalidOperationException>(() => catalog.WithProOperations([fake]));

            Assert.Contains("bypass the license gate", ex.Message);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void OperationCatalog_RejectsDuplicateIds()
    {
        var (service, _, root) = NewCustom(licensed: true);
        try
        {
            var catalog = OperationCatalog.Build(ServiceContainer.Create(root), new ContractRegistry());
            var duplicate = new CatalogOperation("full-check", "Duplicate", "Test", ProTier.Pro, false, false,
                (_, _) => Task.FromResult((OperationResult)null!));

            Assert.Throws<InvalidOperationException>(() => catalog.WithProOperations([duplicate]));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void OperationCatalog_ResolvesIdsCaseAndSeparatorInsensitively()
    {
        var (service, _, root) = NewCustom(licensed: true);
        try
        {
            var catalog = OperationCatalog.Build(ServiceContainer.Create(root), new ContractRegistry());

            Assert.True(catalog.TryGet("FULL_CHECK", out _));
            Assert.True(catalog.TryGet("full check", out _));
            Assert.True(catalog.TryGet("  full-check  ", out _));
            Assert.False(catalog.TryGet("nope", out _));
            Assert.False(catalog.TryGet(null, out _));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void OperationCatalog_KeepsEveryBaseOperationFreeAndReadOnlyFlagsCorrect()
    {
        var (service, _, root) = NewCustom(licensed: true);
        try
        {
            var catalog = OperationCatalog.Build(ServiceContainer.Create(root), new ContractRegistry());
            var described = catalog.Describe();

            // The sacred rule: the base maintenance operations are never behind a license.
            Assert.All(described, d =>
            {
                if (d.MinimumTier != "Community")
                    Assert.True(d.Id is "custom-cleanup" or "custom-cleanup-analyze"
                        or "history-export-csv" or "history-export-json"
                        or "benchmark-capture" or "baseline-capture" or "baseline-assess" or "baseline-export",
                        $"Unexpected paid operation '{d.Id}'.");
            });

            // A diagnose operation must be marked read-only; a repair must not be.
            Assert.True(catalog.TryGet("full-check", out var check) && check.ReadOnly);
            Assert.True(catalog.TryGet("cleanup-safe", out var cleanup) && !cleanup.ReadOnly);
            Assert.True(catalog.TryGet("repair-windows", out var repair) && repair.RequiresElevation);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ServiceContainer_ExposesProOperationsGatedBehindProTier()
    {
        var (service, _, root) = NewCustom(licensed: false);
        try
        {
            var container = ServiceContainer.Create(root);
            var described = container.Catalog.Describe();

            Assert.Contains(described, d => d.Id == "custom-cleanup" && d.MinimumTier == "Pro");
            Assert.Contains(described, d => d.Id == "history-export-csv" && d.MinimumTier == "Pro");
            Assert.Contains(described, d => d.Id == "benchmark-capture" && d.MinimumTier == "Pro");
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task GatedProOperation_RefusesWithoutLicense()
    {
        var (service, _, root) = NewCustom(licensed: false);
        try
        {
            var container = ServiceContainer.Create(root);
            var ctx = new OperationContext("pro-op", container.Logger);

            Assert.True(container.Catalog.TryGet("history-export-csv", out var operation));
            var result = await operation.Execute(ctx, CancellationToken.None);

            Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
            Assert.Contains("license", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AdvancedDedup_RejectsEmptyRootList()
    {
        var ex = Assert.Throws<ArgumentException>(() => AdvancedDedupService.NormalizeRoots([]));

        Assert.Contains("At least one scan root", ex.Message);
    }

    [Fact]
    public void AdvancedDedup_DeduplicatesAndNormalizesRoots()
    {
        var temp = Path.GetTempPath();

        var roots = AdvancedDedupService.NormalizeRoots([temp, temp.ToUpperInvariant(), "  " + temp]);

        Assert.Single(roots);
        Assert.Equal(Path.GetFullPath(temp), roots[0]);
    }

    [Fact]
    public void AdvancedDedup_RejectsTooManyRoots()
    {
        var many = Enumerable.Range(0, AdvancedDedupService.MaxRoots + 1).Select(i => Path.Combine(Path.GetTempPath(), $"root{i}"));

        var ex = Assert.Throws<ArgumentException>(() => AdvancedDedupService.NormalizeRoots(many));

        Assert.Contains("At most", ex.Message);
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
    }
}