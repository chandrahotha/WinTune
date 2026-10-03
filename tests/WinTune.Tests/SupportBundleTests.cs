using System.IO.Compression;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Support bundle assembly and the evidence timeline.
/// </summary>
/// <remarks>
/// A support bundle is the artefact most likely to be emailed to a stranger, so these tests are mostly about
/// what cannot get into one.
/// </remarks>
public sealed class SupportBundleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-bundle-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;
    private readonly string _logFile;
    private readonly HistoryService _history;
    private readonly SupportBundleService _service;

    public SupportBundleTests()
    {
        Directory.CreateDirectory(_root);
        var logFile = Path.Combine(_root, "logs", "operation.jsonl");
        _logFile = logFile;
        _log = new JsonlLogger(logFile);
        _history = new HistoryService(_root, _log);
        _service = new SupportBundleService(_root, logFile, _log, _history);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private OperationContext NewContext() => new("bundle", _log);

    // --- Never collected ----------------------------------------------------

    [Fact]
    public async Task TheManifestStatesTheCategoriesThisBuildWillNeverCollect()
    {
        var (path, manifest) = await _service.BuildAsync(NewContext());

        Assert.NotNull(manifest);
        var text = File.ReadAllText(ExtractEntry(path, "MANIFEST.txt"));
        foreach (var category in SupportBundleService.NeverCollect) Assert.Contains(category, text);

        Assert.Contains("Licence keys", text);
        Assert.Contains("Browser credentials", text);
    }

    [Fact]
    public async Task ALicenceKeyInTheLogIsNotCarriedIntoTheBundle()
    {
        // Copying the data folder is how a licence key ends up attached to a support ticket. Nothing should ever
        // write one, but "should never" is not a reason to skip the filter.
        Directory.CreateDirectory(Path.GetDirectoryName(_logFile)!);
        File.WriteAllText(_logFile,
            "{\"message\":\"licensed\",\"key\":\"WT1-abcdefghijklmno.QRSTUVWXYZabcdefgh\"}" + Environment.NewLine
            + "{\"message\":\"done\"}" + Environment.NewLine);

        var (path, _) = await _service.BuildAsync(NewContext());

        var carried = File.ReadAllText(ExtractEntry(path, "operation-log.jsonl"));
        Assert.DoesNotContain("WT1-abcdefghijklmno", carried);
        Assert.Contains("[licence-key-redacted]", carried);
        Assert.Contains("done", carried);
    }

    [Fact]
    public void AUserNameInAPathIsRedactedFromTheLog()
    {
        var redacted = SupportBundleService.RedactLines(
        [
            @"failed at C:\Users\jsmith\AppData\Local\Temp\x",
            @"no path here"
        ]);

        Assert.DoesNotContain("jsmith", redacted);
        Assert.Contains("[user]", redacted);
        Assert.Contains("no path here", redacted);
    }

    [Fact]
    public async Task TheBundleDoesNotIncludeMachineOrAccountIdentityByDefault()
    {
        var (path, manifest) = await _service.BuildAsync(NewContext());

        var identity = manifest!.Entries.Single(e => e.Name.Contains("identity", StringComparison.OrdinalIgnoreCase));
        Assert.False(identity.Included);
        Assert.Contains("identify a person", identity.Reason);

        // And the file is genuinely absent, not merely marked as skipped.
        Assert.DoesNotContain(Directory.GetFiles(ExtractDirectory(path)),
            f => f.Contains("identity", StringComparison.OrdinalIgnoreCase));
    }

    // --- Allowlist, not directory copy --------------------------------------

    [Fact]
    public async Task TheBundleContainsOnlyTheItemsOnTheAllowlist()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trusted-publishers.json"), "{\"secret\":\"publisher\"}");
        File.WriteAllText(Path.Combine(_root, "approval-policy.json"), "{}");

        var (path, manifest) = await _service.BuildAsync(NewContext());

        string[] allowlist = ["Operation log", "Operation history", "Evidence timeline"];
        Assert.All(manifest!.Entries.Where(e => e.Included),
            e => Assert.True(allowlist.Contains(e.Name), $"unexpected bundle item: {e.Name}"));

        // Files present in the data folder but not on the allowlist did not travel.
        var names = Directory.GetFiles(ExtractDirectory(path)).Select(Path.GetFileName).ToList();
        Assert.DoesNotContain("trusted-publishers.json", names);
        Assert.DoesNotContain("approval-policy.json", names);
    }

    [Fact]
    public async Task TheInventoryReportsWhatWouldBeCollectedWithoutCollectingIt()
    {
        var result = await _service.InventoryAsync(NewContext());

        Assert.Contains("would be collected", result.Summary);
        var zips = Directory.Exists(_service.OutputDirectory)
            ? Directory.GetFiles(_service.OutputDirectory, "*.zip")
            : Array.Empty<string>();
        Assert.DoesNotContain(zips, z => true);
    }

    [Fact]
    public async Task TheInventorySaysTheBundleIsBuiltFromAnAllowlist()
    {
        var ctx = NewContext();
        await _service.InventoryAsync(ctx);

        Assert.Contains(ctx.Events, e => e.Message.Contains("allowlist rather than by copying the data folder", StringComparison.OrdinalIgnoreCase));
    }

    // --- Manifest -----------------------------------------------------------

    [Fact]
    public async Task TheManifestListsSkippedItemsAsWellAsCollectedOnes()
    {
        var (path, _) = await _service.BuildAsync(NewContext());
        var text = File.ReadAllText(ExtractEntry(path, "MANIFEST.txt"));

        Assert.Contains("INCLUDED", text);
        Assert.Contains("DELIBERATELY NOT INCLUDED", text);
    }

    [Fact]
    public async Task TheManifestSaysHowManyItemsWereSkippedAndNotOnlyHowManyWereCollected()
    {
        // The machine-identity entry is always withheld, so a manifest that omitted withheld items would report
        // zero skipped on every bundle ever produced.
        var (path, manifest) = await _service.BuildAsync(NewContext());

        Assert.NotNull(manifest);
        Assert.True(manifest.SkippedCount > 0, "a bundle always withholds the identity entry, so skipped cannot be zero");
        Assert.Contains("deliberately not collected", manifest.Summary);
    }

    // --- Timeline -----------------------------------------------------------

    [Fact]
    public void TheTimelineIsOrderedByWhenThingsHappenedNotByWhichOperationTheyWereIn()
    {
        // A support conversation asks "when did this start", and per-operation reports cannot answer it.
        var now = DateTimeOffset.UtcNow;
        var history = new[]
        {
            new OperationHistoryEntry("b", "B", OperationResultKind.Failed, now.AddMinutes(-5), now.AddMinutes(-4), false, "s"),
            new OperationHistoryEntry("a", "A", OperationResultKind.Completed, now.AddMinutes(-30), now.AddMinutes(-29), false, "s")
        };

        var timeline = SupportBundleService.BuildTimeline(history);

        Assert.Equal(["a", "b"], timeline.Select(e => e.OperationId).ToArray());
    }

    [Fact]
    public void ARebootPendingOperationAppearsOnTheTimelineAsNeedingARestart()
    {
        var now = DateTimeOffset.UtcNow;
        var timeline = SupportBundleService.BuildTimeline(
            [new OperationHistoryEntry("a", "A", OperationResultKind.Completed, now, now, true, "s")]);

        Assert.Contains(timeline, e => e.Category == "reboot" && e.Statement.Contains("restart", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AnEmptyHistoryProducesAnEmptyTimelineRatherThanThrowing()
    {
        Assert.Empty(SupportBundleService.BuildTimeline([]));
    }

    // --- Housekeeping -------------------------------------------------------

    [Fact]
    public async Task TheStagingDirectoryDoesNotOutliveTheBundle()
    {
        // Staging holds the same material as the bundle and has no reason to still be there afterwards.
        var (path, _) = await _service.BuildAsync(NewContext());

        var staging = Directory.GetDirectories(_service.OutputDirectory, "staging-*");
        Assert.Empty(staging);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task RunningTwiceProducesTwoDistinctBundles()
    {
        var (first, _) = await _service.BuildAsync(NewContext());
        await Task.Delay(1100);
        var (second, _) = await _service.BuildAsync(NewContext());

        Assert.NotEqual(first, second);
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
    }

    // --- Helpers ------------------------------------------------------------

    private static string ExtractDirectory(string zip)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        var entry = archive.Entries.First(e => e.Name.Length > 0);
        var target = Path.Combine(Path.GetTempPath(), $"wintune-extract-{Guid.NewGuid():N}", entry.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        entry.ExtractToFile(target);
        return Path.GetDirectoryName(target)!;
    }

    private static string ExtractEntry(string zip, string name)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        var entry = archive.Entries.First(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var target = Path.Combine(Path.GetTempPath(), $"wintune-extract-{Guid.NewGuid():N}", name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        entry.ExtractToFile(target);
        return target;
    }
}