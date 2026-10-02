using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// A catalog over fake operations, so runbook parsing and execution can be asserted without touching Windows.
/// </summary>
internal sealed class FakeCatalogHarness : IDisposable
{
    public FakeCatalogHarness()
    {
        Root = Path.Combine(Path.GetTempPath(), $"wintune-runbook-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
        Logger = new JsonlLogger(Path.Combine(Root, "runbook-test.jsonl"));
        License = new ProLicensingService(Logger, Root);
        License.Install(ProLicensingService.CreateKey(ProTier.Pro, "Test Harness"));
        Catalog = Build();
        // The runbook resolves each step through the same engine the cockpit uses, so the harness supplies one.
        // Its preview and verification registries are deliberately empty here, which is the stricter case: an
        // operation with no verifier must not be able to claim a verified fix.
        Engine = new OperationEngine(Catalog, Logger);
        Runbooks = new RunbookService(Catalog, License, Engine, Logger);
    }

    public string Root { get; }
    public JsonlLogger Logger { get; }
    public ProLicensingService License { get; }
    public OperationCatalog Catalog { get; }
    public OperationEngine Engine { get; }
    public RunbookService Runbooks { get; }
    public List<string> Executed { get; } = [];

    private OperationCatalog Build()
    {
        var entries = new List<CatalogOperation>
        {
            // "alpha" and "beta" succeed; "gamma" fails. Failure tests name the failing step explicitly.
            Free("alpha", true),
            Free("beta", true),
            Free("gamma", false),
            Paid("delta"),
            Throwing("explode")
        };
        return OperationCatalog.ForTesting(entries);
    }

    private CatalogOperation Free(string id, bool succeeds) => new(
        id, id, "Test", ProTier.Community, false, false,
        (ctx, _) =>
        {
            Executed.Add(id);
            return Task.FromResult(ctx.Complete(
                succeeds ? OperationResultKind.Completed : OperationResultKind.Failed,
                succeeds ? $"{id} ok" : $"{id} failed"));
        });

    private CatalogOperation Paid(string id) => new(
        id, id, "Test", ProTier.Pro, false, false,
        (ctx, _) =>
        {
            Executed.Add(id);
            return Task.FromResult(ctx.Complete(OperationResultKind.Completed, $"{id} ok"));
        });

    private CatalogOperation Throwing(string id) => new(
        id, id, "Test", ProTier.Community, false, false,
        (_, _) => throw new InvalidOperationException("boom"));

    public void Dispose()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); } catch { }
    }
}

public sealed class RunbookServiceTests
{
    [Fact]
    public void Parse_AcceptsValidProfile()
    {
        using var harness = new FakeCatalogHarness();
        var json = """{"name":"nightly","steps":[{"operation":"alpha"},{"operation":"beta","label":"second"}]}""";

        var result = harness.Runbooks.Parse(json, out var definition);

        Assert.Equal(OperationResultKind.Information, result.Kind);
        Assert.NotNull(definition);
        Assert.Equal("nightly", definition!.Name);
        Assert.Equal(2, definition.Steps.Count);
        Assert.Equal("alpha", definition.Steps[0].OperationId);
        Assert.Equal("second", definition.Steps[1].DisplayLabel);
    }

    [Fact]
    public void Parse_RejectsUnknownOperation()
    {
        using var harness = new FakeCatalogHarness();

        var result = harness.Runbooks.Parse("""{"name":"x","steps":[{"operation":"not-real"}]}""", out var definition);

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Null(definition);
        Assert.Contains("not a WinTune operation", result.Summary);
    }

    [Fact]
    public void Parse_RejectsDuplicateSteps()
    {
        using var harness = new FakeCatalogHarness();

        var result = harness.Runbooks.Parse("""{"steps":["alpha","alpha"]}""", out var definition);

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Null(definition);
        Assert.Contains("more than once", result.Summary);
    }

    [Fact]
    public void Parse_RejectsEmptySteps()
    {
        using var harness = new FakeCatalogHarness();

        var result = harness.Runbooks.Parse("""{"name":"x","steps":[]}""", out var definition);

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Null(definition);
    }

    [Fact]
    public void Parse_RejectsMissingStepsArray()
    {
        using var harness = new FakeCatalogHarness();

        var result = harness.Runbooks.Parse("""{"name":"x"}""", out var definition);

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Null(definition);
        Assert.Contains("steps", result.Summary);
    }

    [Fact]
    public void Parse_RejectsInvalidJson()
    {
        using var harness = new FakeCatalogHarness();

        var result = harness.Runbooks.Parse("{not json", out var definition);

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Null(definition);
    }

    [Fact]
    public void Parse_RejectsOversizedProfile()
    {
        using var harness = new FakeCatalogHarness();
        var json = "{\"name\":\"x\",\"steps\":[" + new string('a', 300_000) + "]}";

        var result = harness.Runbooks.Parse(json, out var definition);

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Null(definition);
    }

    [Fact]
    public void Parse_AcceptsPlainStringSteps()
    {
        using var harness = new FakeCatalogHarness();

        var result = harness.Runbooks.Parse("""{"name":"x","steps":["alpha","beta"]}""", out var definition);

        Assert.Equal(OperationResultKind.Information, result.Kind);
        Assert.Equal(2, definition!.Steps.Count);
    }

    [Fact]
    public async Task RunAsync_ExecutesStepsInOrder()
    {
        using var harness = new FakeCatalogHarness();
        var definition = new RunbookDefinition("ordered", "", [new("alpha"), new("beta")]);

        var run = await harness.Runbooks.RunAsync(definition, "ordered", harness.Logger);

        Assert.Equal(OperationResultKind.Completed, run.Kind);
        Assert.Equal(["alpha", "beta"], harness.Executed);
        Assert.Equal(0, run.FailedSteps);
    }

    [Fact]
    public async Task RunAsync_StopsAfterFailureByDefault()
    {
        using var harness = new FakeCatalogHarness();
        var definition = new RunbookDefinition("stopping", "", [new("gamma"), new("alpha")]);

        var run = await harness.Runbooks.RunAsync(definition, "stopping", harness.Logger);

        Assert.Equal(OperationResultKind.Failed, run.Kind);
        Assert.Equal(["gamma"], harness.Executed);
        Assert.Equal(1, run.FailedSteps);
    }

    [Fact]
    public async Task RunAsync_ContinuesAfterFailureWhenStopOnFailureIsFalse()
    {
        using var harness = new FakeCatalogHarness();
        var definition = new RunbookDefinition("continuing", "", [new("gamma", StopOnFailure: false), new("alpha")]);

        var run = await harness.Runbooks.RunAsync(definition, "continuing", harness.Logger);

        Assert.Equal(["gamma", "alpha"], harness.Executed);
        Assert.Equal(1, run.FailedSteps);
    }

    [Fact]
    public async Task RunAsync_SkipsPaidStepWhenLicenseIsMissing()
    {
        using var harness = new FakeCatalogHarness();
        // Remove the license so the gate has to refuse the paid step.
        harness.License.Uninstall();
        var definition = new RunbookDefinition("mixed", "", [new("alpha"), new("delta")]);

        var run = await harness.Runbooks.RunAsync(definition, "mixed", harness.Logger);

        Assert.Equal(["alpha"], harness.Executed);
        Assert.Equal(1, run.SkippedSteps);
        Assert.Equal(0, run.FailedSteps);
        Assert.Equal(OperationResultKind.Completed, run.Kind);
    }

    [Fact]
    public async Task RunAsync_RecordsThrownStepAsFailureWithoutCrashing()
    {
        using var harness = new FakeCatalogHarness();
        var definition = new RunbookDefinition("boom", "", [new("explode", StopOnFailure: false), new("alpha")]);

        var run = await harness.Runbooks.RunAsync(definition, "boom", harness.Logger);

        Assert.Equal(1, run.FailedSteps);
        Assert.Contains("alpha", harness.Executed);
    }

    [Fact]
    public async Task RunAsync_ReportsCancellationAsSkippedNotFailed()
    {
        using var harness = new FakeCatalogHarness();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var definition = new RunbookDefinition("cancelled", "", [new("alpha"), new("beta")]);

        var run = await harness.Runbooks.RunAsync(definition, "cancelled", harness.Logger, cancellation.Token);

        Assert.True(run.Cancelled);
        Assert.Empty(harness.Executed);
        Assert.Equal(2, run.SkippedSteps);
    }

    [Fact]
    public async Task RunAsync_ReportsADurationAndZeroReclaimWhenNoStepReclaims()
    {
        using var harness = new FakeCatalogHarness();
        var definition = new RunbookDefinition("timing", "", [new("alpha"), new("beta")]);

        var run = await harness.Runbooks.RunAsync(definition, "timing", harness.Logger);

        Assert.Equal(OperationResultKind.Completed, run.Kind);
        Assert.True(run.Duration >= TimeSpan.Zero);
        Assert.Equal(0, run.TotalReclaimedBytes);
    }

    [Fact]
    public void Single_BuildsOneStepRunbook()
    {
        var definition = RunbookService.Single("alpha", "only step");

        Assert.Single(definition.Steps);
        Assert.Equal("alpha", definition.Steps[0].OperationId);
        Assert.Equal("only step", definition.Steps[0].DisplayLabel);
    }

    [Fact]
    public void LoadFromFile_RejectsMissingFile()
    {
        using var harness = new FakeCatalogHarness();

        var result = harness.Runbooks.LoadFromFile(Path.Combine(harness.Root, "nope.json"), out var definition);

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Null(definition);
    }

    [Fact]
    public void LoadFromFile_ReadsValidProfile()
    {
        using var harness = new FakeCatalogHarness();
        var path = Path.Combine(harness.Root, "profile.json");
        File.WriteAllText(path, """{"name":"from-disk","steps":["alpha"]}""");

        var result = harness.Runbooks.LoadFromFile(path, out var definition);

        Assert.Equal(OperationResultKind.Information, result.Kind);
        Assert.Equal("from-disk", definition!.Name);
    }

    [Fact]
    public void Parse_NormalizesSeparatorVariants()
    {
        using var harness = new FakeCatalogHarness();

        var result = harness.Runbooks.Parse("""{"steps":[{"operation":"ALPHA"}]}""", out var definition);

        Assert.Equal(OperationResultKind.Information, result.Kind);
        Assert.Equal("alpha", definition!.Steps[0].OperationId);
    }
}