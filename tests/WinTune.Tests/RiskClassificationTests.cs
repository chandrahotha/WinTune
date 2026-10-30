using WinTune.Infrastructure;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// The catalog's risk labels are what the engine gates on and what <c>--list-ops</c> reports.
/// </summary>
public sealed class RiskClassificationTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-risk-{Guid.NewGuid():N}");

    [Fact]
    public void EveryOperationAgreesAboutWhetherItIsReadOnly()
    {
        var root = NewRoot();
        try
        {
            var described = ServiceContainer.Create(root).Catalog.Describe();

            var mismatched = described
                .Where(d => d.ReadOnly != (d.Risk == "ReadOnly"))
                .Select(d => $"{d.Id}: ReadOnly={d.ReadOnly}, Risk={d.Risk}")
                .ToList();

            Assert.Empty(mismatched);
        }
        finally { TryDelete(root); }
    }

    [Theory]
    [InlineData("safe-maintenance", "Safe")]
    [InlineData("custom-cleanup", "Destructive")]
    [InlineData("battery-report", "Safe")]
    [InlineData("maintenance-policy-set", "Safe")]
    [InlineData("deferred-work-clear", "Safe")]
    [InlineData("benchmark-capture", "Safe")]
    [InlineData("baseline-capture", "Safe")]
    [InlineData("baseline-export", "Safe")]
    [InlineData("history-export-csv", "Safe")]
    [InlineData("history-export-json", "Safe")]
    public void StateChangingOperationsAreLabelledByWhatTheyChange(string id, string risk)
    {
        var root = NewRoot();
        try
        {
            var described = ServiceContainer.Create(root).Catalog.Describe();
            var operation = described.Single(d => d.Id == id);

            Assert.False(operation.ReadOnly);
            Assert.Equal(risk, operation.Risk);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void EveryDestructiveOperationReportsItsPreviewInTheDescriptor()
    {
        var root = NewRoot();
        try
        {
            // Describe() used to read the bare catalog entry, so every preview registered by PreviewService or
            // AppPreviewService was reported as absent. --list-ops then contradicted what the engine would do.
            var described = ServiceContainer.Create(root).Catalog.Describe();

            var missing = described
                .Where(d => d.Risk is "Destructive" or "Critical")
                .Where(d => !d.SupportsPreview)
                .Select(d => d.Id)
                .ToList();

            Assert.Empty(missing);
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
    }
}
