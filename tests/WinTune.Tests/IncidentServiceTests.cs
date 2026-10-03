using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Maintenance checklists and incident attachments.
/// </summary>
public sealed class IncidentServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-inc-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;
    private readonly IncidentService _service;
    private readonly OperationGovernanceService _governance;

    public IncidentServiceTests()
    {
        Directory.CreateDirectory(_root);
        _log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
        _service = new IncidentService(_root, _log);
        _governance = new OperationGovernanceService(_root, _log);
        _governance.Load(NewContext());
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private OperationContext NewContext() => new("incident", _log);
    private OperationCatalog Catalog => ServiceContainer.Create(_root).Catalog;

    private OperationResult Save(string name, params ChecklistItem[] items) =>
        _service.SaveChecklist(name, "d", items, Catalog, _governance, NewContext());

    // --- Checklists ---------------------------------------------------------

    [Fact]
    public void AChecklistOfRealOperationsIsSavedAndCounted()
    {
        var result = Save("standard", new ChecklistItem("storage-analyze"), new ChecklistItem("system-diagnose"));

        Assert.Equal(OperationResultKind.Completed, result.Kind);
        var (checklists, failed) = _service.ReadChecklists();
        Assert.False(failed);
        Assert.Equal(2, Assert.Single(checklists).Total);
    }

    [Fact]
    public void AChecklistNamingAnUnknownOperationIsRefused()
    {
        Assert.Equal(OperationResultKind.Failed, Save("bad", new ChecklistItem("not-real")).Kind);
        Assert.Empty(_service.ReadChecklists().Checklists);
    }

    [Fact]
    public void AnEmptyChecklistIsRefusedRatherThanSavedAsComplete()
    {
        // A checklist with no items reports 100% progress by the arithmetic, which would be a lie.
        Assert.Equal(OperationResultKind.Failed, Save("empty").Kind);
        Assert.Contains("is empty", new MaintenanceChecklist("x", "d", []).Summary);
    }

    [Fact]
    public void AChecklistUsingAnExcludedOperationIsRefusedAtSaveTime()
    {
        // Where it can be fixed, not half way through a visit.
        _governance.Save(new OperationGovernance { Excluded = ["recycle-bin"] }, Catalog, NewContext());

        var result = Save("blocked", new ChecklistItem("storage-analyze"), new ChecklistItem("recycle-bin"));

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Contains("governance", result.Summary);
    }

    [Fact]
    public void AChecklistWithAConflictingOperationOrderIsRefused()
    {
        Assert.Equal(OperationResultKind.Failed,
            Save("wrong-order", new ChecklistItem("repair-network"), new ChecklistItem("reset-network")).Kind);
    }

    [Fact]
    public void RecordingAnOutcomeMarksTheItemDoneAndCountsIt()
    {
        Save("visit", new ChecklistItem("storage-analyze"), new ChecklistItem("system-diagnose"));

        var result = _service.RecordItem("visit", "storage-analyze", "Checked, nothing to do", NewContext());

        Assert.Contains("1 of 2 done", result.Summary);
        Assert.Contains("1 required item(s) outstanding", result.Summary);
    }

    [Fact]
    public void AChecklistWithEveryRequiredItemDoneIsReportedComplete()
    {
        Save("visit", new ChecklistItem("storage-analyze"));
        _service.RecordItem("visit", "storage-analyze", "done", NewContext());

        var (checklists, _) = _service.ReadChecklists();
        Assert.True(Assert.Single(checklists).IsComplete);
    }

    [Fact]
    public void AnOptionalOutstandingItemDoesNotStopAChecklistBeingComplete()
    {
        Save("visit", new ChecklistItem("storage-analyze"), new ChecklistItem("battery-report", Required: false));
        _service.RecordItem("visit", "storage-analyze", "done", NewContext());

        var (checklists, _) = _service.ReadChecklists();
        Assert.True(Assert.Single(checklists).IsComplete);
    }

    [Fact]
    public void RecordingAnOutcomeForAnItemThatIsNotOnTheChecklistIsRefused()
    {
        Save("visit", new ChecklistItem("storage-analyze"));

        var result = _service.RecordItem("visit", "recycle-bin", "done", NewContext());

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Contains("no item for", result.Summary);
    }

    [Fact]
    public void RecordingAnOutcomeForAChecklistThatDoesNotExistIsRefused()
    {
        Assert.Equal(OperationResultKind.Failed, _service.RecordItem("nope", "storage-analyze", "d", NewContext()).Kind);
    }

    [Fact]
    public void AChecklistItemNamesAnOperationAndHasNowhereToPutACommand()
    {
        // The field list is the guarantee: a checklist must stay a selection from the catalog.
        var fields = typeof(ChecklistItem).GetProperties().Select(p => p.Name).ToList();

        Assert.DoesNotContain(fields, f => f.Contains("Command", StringComparison.OrdinalIgnoreCase)
                                        || f.Contains("Script", StringComparison.OrdinalIgnoreCase)
                                        || f.Contains("Path", StringComparison.OrdinalIgnoreCase)
                                        || f.Contains("Args", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ChecklistProgressIsNotDescribedAsAScoreOrACondition()
    {
        var checklist = new MaintenanceChecklist("v", "d",
            [new ChecklistItem("storage-analyze"), new ChecklistItem("system-diagnose")]);

        // The rendered checklist carries no score language of its own.
        Assert.DoesNotContain("healthy", checklist.Render(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/100", checklist.Render());
        Assert.DoesNotContain("score", checklist.Render(), StringComparison.OrdinalIgnoreCase);
    }

    // --- Attachments --------------------------------------------------------

    [Fact]
    public async Task AnAttachmentIsCopiedIntoTheIncidentStoreRatherThanReferenced()
    {
        // A ticket pointing at a path on the customer's desktop is worthless in three weeks.
        var source = Path.Combine(_root, "evidence.png");
        await File.WriteAllTextAsync(source, "not really a png");

        var ctx = NewContext();
        var result = await _service.Attach("INC-1", source, ctx);

        Assert.Equal(OperationResultKind.Completed, result.Kind);
        Assert.Contains(ctx.Events, e => e.Message.Contains("copied into the incident store, not referenced", StringComparison.Ordinal));

        // The original is untouched, and a copy exists.
        Assert.True(File.Exists(source));
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_root, "incidents"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task AnExecutableAttachmentIsRefusedRatherThanStoredAndLeftAlone()
    {
        // A support bundle is a file people send around. It should not carry anything that runs.
        var source = Path.Combine(_root, "payload.exe");
        await File.WriteAllTextAsync(source, "MZ");

        var result = await _service.Attach("INC-1", source, NewContext());

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Contains("Executable and script content is refused", result.Summary);
        Assert.False(Directory.Exists(Path.Combine(_root, "incidents")), "refusing to attach must not create the store");
    }

    [Fact]
    public async Task AScriptAttachmentIsRefusedToo()
    {
        var source = Path.Combine(_root, "run.bat");
        await File.WriteAllTextAsync(source, "echo hi");

        Assert.Equal(OperationResultKind.Failed, (await _service.Attach("INC-1", source, NewContext())).Kind);
    }

    [Fact]
    public async Task TheSameEvidenceAttachedTwiceIsStoredOnce()
    {
        var source = Path.Combine(_root, "evidence.txt");
        await File.WriteAllTextAsync(source, "same bytes");

        await _service.Attach("INC-1", source, NewContext());
        await _service.Attach("INC-1", source, NewContext());

        Assert.Single(Directory.GetFiles(Path.Combine(_root, "incidents"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task AttachingAMissingFileIsRefusedRatherThanThrowing()
    {
        var result = await _service.Attach("INC-1", Path.Combine(_root, "absent.txt"), NewContext());

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Contains("No such file", result.Summary);
    }

    [Fact]
    public async Task AnIncidentReferenceCannotEscapeTheIncidentDirectory()
    {
        var source = Path.Combine(_root, "evidence.txt");
        await File.WriteAllTextAsync(source, "x");

        await _service.Attach("../../escape", source, NewContext());

        var written = Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .Where(f => f.Contains("evidence", StringComparison.OrdinalIgnoreCase));
        Assert.All(written, f => Assert.StartsWith(Path.GetFullPath(_root), Path.GetFullPath(f)));
    }

    // --- Reporting ----------------------------------------------------------

    [Fact]
    public async Task TheReportSaysProgressIsNotAConditionRatherThanImplyingItIsOne()
    {
        Save("visit", new ChecklistItem("storage-analyze"));

        var ctx = NewContext();
        await _service.ReportAsync(ctx);

        Assert.Contains(ctx.Events, e => e.Message.Contains("not a machine condition", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WithNothingSavedTheReportSaysSoRatherThanLookingLikeACleanBillOfHealth()
    {
        var ctx = NewContext();
        await _service.ReportAsync(ctx);

        Assert.Contains(ctx.Events, e => e.Message.Contains("No checklists are saved.", StringComparison.Ordinal));
        Assert.Contains(ctx.Events, e => e.Message.Contains("No incidents recorded.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnUnreadableChecklistFileIsReportedAsAFailureRatherThanAsNoChecklists()
    {
        File.WriteAllText(_service.ChecklistsFile, "{ broken");

        var result = await _service.ReportAsync(NewContext());

        Assert.Equal(OperationResultKind.Failed, result.Kind);
    }
}