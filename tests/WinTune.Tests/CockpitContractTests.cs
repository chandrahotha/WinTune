using System.Reflection;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using WinTune.ViewModels;

namespace WinTune.Tests;

/// <summary>
/// Asserts that the cockpit cannot reach a state-changing operation except through the engine.
/// </summary>
/// <remarks>
/// The defect this exists to prevent is concrete rather than theoretical. The interface used to resolve an
/// operation by matching its on-screen label against the catalog's display name. When the label drifted — "Deep
/// cleanup" against "Deep component cleanup", "Windows repair" against "DISM and SFC component repair" — the
/// lookup found nothing, and the code read that as "nothing to confirm, continue". Four destructive actions were
/// reachable that way: deep cleanup, DISM/SFC repair, Windows Update store repair and print spooler reset. The
/// engine refuses a destructive operation that cannot show what it changes; the interface was not going through
/// the engine, so it did the work anyway.
/// <para>
/// These tests assert structure and behaviour rather than reading the view model's source. A test that greps a
/// .cs file proves something about a file layout, not about the product, and quietly stops testing anything the
/// day the layout changes.
/// </para>
/// </remarks>
public sealed class CockpitContractTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-cockpit-{Guid.NewGuid():N}");

    [Fact]
    public void TheCockpitHasNoEntryPointThatRunsAServiceDelegateDirectly()
    {
        var type = typeof(MainViewModel);

        // The old single RunOperationAsync(name, delegate, confirm, text) is gone. A state-changing delegate
        // cannot now be introduced without choosing a path by name, and the two names mean different things:
        // one is catalog-backed, the other is documented as touching nothing outside WinTune's own data.
        Assert.Null(type.GetMethod("RunOperationAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        Assert.NotNull(type.GetMethod("RunCatalogOperationAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        Assert.NotNull(type.GetMethod("RunLocalActionAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
    }

    [Fact]
    public void TheCatalogNoLongerResolvesOperationsByOnScreenLabel()
    {
        // Display-name lookup is what failed open. The cockpit holds catalog ids, so the lookup has no caller
        // left and is removed rather than left in place as a trap for the next contributor.
        Assert.Null(typeof(OperationCatalog).GetMethod("TryGetByDisplayName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
    }

    [Theory]
    [InlineData("cleanup-deep")]
    [InlineData("repair-windows")]
    [InlineData("repair-windows-update")]
    [InlineData("repair-printer")]
    public void TheOperationsThatUsedToBypassThePreviewAreDestructiveAndPreviewable(string id)
    {
        var root = NewRoot();
        try
        {
            var catalog = ServiceContainer.Create(root).Catalog;
            var contract = catalog.ContractFor(id);

            // Each of these used to run from the interface with no confirmation against a real enumeration.
            // They are all destructive or critical, and all of them can enumerate their targets, so the engine
            // will gate them rather than let them through.
            Assert.NotNull(contract);
            Assert.True(contract!.Risk >= OperationRisk.Destructive, $"{id} should be classified destructive or critical.");
            Assert.True(contract.SupportsPreview, $"{id} must be able to show what it changes.");
            Assert.True(catalog.IsDirectlyInvokable(catalog.ContractFor(id) is null ? null! : OperationById(catalog, id)));
        }
        finally { TryDelete(root); }
    }

    private static CatalogOperation OperationById(OperationCatalog catalog, string id)
    {
        Assert.True(catalog.TryGet(id, out var operation), $"'{id}' is not in the catalog.");
        return operation;
    }

    [Fact]
    public void EveryDestructiveOperationIsDirectlyInvokableOrDeliberatelyEscalationOnly()
    {
        var root = NewRoot();
        try
        {
            var catalog = ServiceContainer.Create(root).Catalog;
            foreach (var operation in catalog.All)
            {
                var contract = catalog.ResolveContract(operation);
                if (contract.Risk < OperationRisk.Destructive) continue;

                // Every destructive operation is either a button that goes through the engine, or one named in
                // EscalationOnlyOperations because exposing it directly would break the repair ladder. There is
                // no third category, which is what makes "the interface cannot bypass the contract" checkable.
                Assert.True(catalog.IsDirectlyInvokable(operation) || OperationCatalog.EscalationOnlyOperations.Contains(operation.Id, StringComparer.OrdinalIgnoreCase),
                    $"{operation.Id} is {contract.Risk} but is neither directly invokable nor declared escalation-only.");
            }
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ASystemResetIsNeverADirectAction()
    {
        var root = NewRoot();
        try
        {
            var catalog = ServiceContainer.Create(root).Catalog;
            Assert.True(catalog.TryGet("reset-network", out var reset));

            // Reachable, but only as a level on the ladder and only when a diagnosis justifies it.
            Assert.False(catalog.IsDirectlyInvokable(reset));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task TheEngineActsOnThePreviewTheUserApprovedWithoutReenumerating()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var enumerations = 0;
            var executed = false;
            var operation = new CatalogOperation("delete", "Delete", "Test", ProTier.Community, false, false,
                (ctx, _) => { executed = true; return Task.FromResult(ctx.Complete(OperationResultKind.Completed, "done")); },
                OperationRisk.Destructive)
            {
                Preview = (_, _) =>
                {
                    enumerations++;
                    return Task.FromResult(new OperationPreview([], []));
                }
            };
            var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), logger);
            var shown = new OperationPreview([new PreviewItem("Cache", @"C:\Cache", 1024, 2)], []);

            var result = await engine.ExecuteAsync(operation, shown, CancellationToken.None);

            // Consent given for a specific set of paths must attach to that set. Re-enumerating would allow a
            // different list to be deleted than the one the user actually read.
            Assert.True(executed);
            Assert.Equal(0, enumerations);
            Assert.Contains(result.Events, e => e.Message.Contains("2 item(s)", StringComparison.Ordinal));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task TheEngineStillRefusesWhenThereIsNeitherAPreviewNorAnApprovedSet()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var ran = false;
            var operation = new CatalogOperation("blind", "Blind", "Test", ProTier.Community, false, false,
                (ctx, _) => { ran = true; return Task.FromResult(ctx.Complete(OperationResultKind.Completed, "done")); },
                OperationRisk.Destructive);
            var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), logger);

            var result = await engine.ExecuteAsync(operation, approvedPreview: null, CancellationToken.None);

            Assert.False(ran);
            Assert.Equal(OperationResultKind.Failed, result.Kind);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task AnApprovedPreviewDoesNotBypassThePreconditions()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var ran = false;
            var operation = new CatalogOperation("guarded", "Guarded", "Test", ProTier.Community, false, false,
                (ctx, _) => { ran = true; return Task.FromResult(ctx.Complete(OperationResultKind.Completed, "done")); },
                OperationRisk.Destructive)
            {
                Preconditions = [new OperationPrecondition("is not in use", () => PreconditionResult.Fail("something holds a lock"))]
            };
            var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), logger);

            var result = await engine.ExecuteAsync(operation, new OperationPreview([], []), CancellationToken.None);

            // Passing a preview is not a pass for the rest of the contract.
            Assert.False(ran);
            Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ADescribeBlockNamesTheEscalationLevelInPlainLanguage()
    {
        var root = NewRoot();
        try
        {
            var catalog = ServiceContainer.Create(root).Catalog;
            var contract = catalog.ContractFor("repair-windows")!;
            var preview = new OperationPreview([new PreviewItem("Temp", @"C:\Temp", 2048, 4)], []);

            var text = contract.BuildConsentText(preview);

            // The name is resolved from the ladder, not printed as a method signature. An omitted call here
            // renders "System.Func`2[...]" in front of the user, which is the whole contract rendered useless.
            Assert.Contains("level 4 (System reset)", text, StringComparison.Ordinal);
            Assert.DoesNotContain("System.Func", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Int32", text, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
    }
}
