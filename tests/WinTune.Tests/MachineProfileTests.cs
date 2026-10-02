using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Machine labels and maintenance templates.
/// </summary>
/// <remarks>
/// The property worth defending is that a label stays a label. If free text chosen by a technician could ever
/// reach a command line, this feature would be the hole that replaces the reflection path the catalog closes.
/// </remarks>
public sealed class MachineProfileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-mach-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;
    private readonly MachineProfileService _service;

    public MachineProfileTests()
    {
        Directory.CreateDirectory(_root);
        _log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
        _service = new MachineProfileService(_root, _log);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private OperationContext NewContext() => new("machines", _log);

    private OperationCatalog Catalog => ServiceContainer.Create(_root).Catalog;

    // --- Labels stay labels -------------------------------------------------

    [Fact]
    public void ALabelIsNeverResolvedToAnOperationCommandOrPath()
    {
        // The whole reason labels may be free text. There is no method that turns a label into something runnable.
        var methods = typeof(MachineProfileService).GetMethods(
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(m => m.Name)
            .ToList();

        Assert.DoesNotContain(methods, n => n.Contains("Execute", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Launch", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Resolve", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Invoke", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ALabelContainingShellMetacharactersIsFlaggedRatherThanSilentlyAccepted()
    {
        Assert.True(new MachineProfileService.MachineProfile("pc&calc").ContainsShellMetacharacter);
        Assert.True(new MachineProfileService.MachineProfile("a|b").ContainsShellMetacharacter);
        Assert.True(new MachineProfileService.MachineProfile("x;rm").ContainsShellMetacharacter);
        Assert.False(new MachineProfileService.MachineProfile("reception-laptop").ContainsShellMetacharacter);
    }

    [Fact]
    public void RecordingALabelWithMetacharactersWarnsButStillRecords()
    {
        var ctx = NewContext();
        _service.RecordMachine("pc&calc", "front desk", null, ctx);

        Assert.Contains(ctx.Events, e => e.Severity == DiagnosticSeverity.Warning
                                      && e.Message.Contains("command line", StringComparison.OrdinalIgnoreCase));
        Assert.Single(_service.ReadMachines().Machines);
    }

    // --- Machine records ----------------------------------------------------

    [Fact]
    public void RecordingTheSameLabelTwiceUpdatesRatherThanDuplicates()
    {
        _service.RecordMachine("reception", "first note", "Acme", NewContext());
        _service.RecordMachine("reception", "second note", "Acme", NewContext());

        var (machines, failed) = _service.ReadMachines();
        Assert.False(failed);
        var machine = Assert.Single(machines);
        Assert.Equal("second note", machine.Notes);
    }

    [Fact]
    public void AnEmptyLabelIsRefused()
    {
        Assert.Equal(OperationResultKind.Failed, _service.RecordMachine("  ", "n", null, NewContext()).Kind);
        Assert.Empty(_service.ReadMachines().Machines);
    }

    [Fact]
    public void MachinesSurviveANewServiceInstance()
    {
        _service.RecordMachine("kiosk-3", "shop floor", "Acme", NewContext());

        var reopened = new MachineProfileService(_root, _log);
        Assert.Single(reopened.ReadMachines().Machines);
    }

    [Fact]
    public void ACorruptMachineListIsReportedRatherThanTreatedAsNoMachines()
    {
        // "No machines" and "we cannot read your machine list" are different facts.
        File.WriteAllText(_service.ProfilesFile, "{ broken");

        var (machines, failed) = _service.ReadMachines();

        Assert.True(failed);
        Assert.Empty(machines);
    }

    [Fact]
    public void RecordingAMachineWhenTheListIsUnreadableWritesNothing()
    {
        // Silently replacing an unreadable list with a one-entry list would destroy every other label.
        File.WriteAllText(_service.ProfilesFile, "{ broken");

        var result = _service.RecordMachine("new", "n", null, NewContext());

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Contains("{ broken", File.ReadAllText(_service.ProfilesFile));
    }

    // --- Templates ----------------------------------------------------------

    [Fact]
    public void ATemplateOfKnownOperationsIsSavedWithItsSteps()
    {
        var result = _service.SaveTemplate("standard-visit", "The usual", ["storage-analyze", "system-diagnose"], Catalog, NewContext());

        Assert.Equal(OperationResultKind.Completed, result.Kind);
        var (templates, failed) = _service.ReadTemplates();
        Assert.False(failed);
        Assert.Equal(2, Assert.Single(templates).StepCount);
    }

    [Fact]
    public void ATemplateNamingAnOperationThisBuildDoesNotHaveIsRefused()
    {
        // Caught where it can be fixed, rather than during a visit on a client's machine.
        var result = _service.SaveTemplate("bad", "d", ["storage-analyze", "not-real"], Catalog, NewContext());

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Contains("not-real", result.Summary);
        Assert.Empty(_service.ReadTemplates().Templates);
    }

    [Fact]
    public void ATemplateWithAConflictingOrderIsRefused()
    {
        var result = _service.SaveTemplate("bad-order", "d", ["repair-network", "reset-network"], Catalog, NewContext());

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Contains("ordering conflict", result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_service.ReadTemplates().Templates);
    }

    [Fact]
    public void AnEmptyTemplateIsRefused()
    {
        Assert.Equal(OperationResultKind.Failed, _service.SaveTemplate("empty", "d", [], Catalog, NewContext()).Kind);
        Assert.Equal(OperationResultKind.Failed, _service.SaveTemplate("  ", "d", ["storage-analyze"], Catalog, NewContext()).Kind);
    }

    [Fact]
    public void ThereIsNowhereInATemplateToPutACommandScriptOrPath()
    {
        // The field list is the guarantee. A template is a selection from what this build already offers.
        var fields = typeof(MachineProfileService.MaintenanceTemplate)
            .GetProperties()
            .Where(p => p.CanWrite || p.Name is "Name" or "Description" or "OperationIds")
            .Select(p => p.Name)
            .ToList();

        Assert.Equal(["CreatedUtc", "Description", "Name", "OperationIds"], fields.OrderBy(f => f, StringComparer.Ordinal));

        // Word-boundary match. A plain substring test false-positives on "Description", which contains "script",
        // and an assertion that fires on a legitimate field name is worse than no assertion - it trains a reader
        // to ignore the one check guarding the property.
        var forbidden = new[] { "Command", "Script", "Path", "Args", "Arguments", "Payload", "Exe", "Shell", "Payload" };
        foreach (var field in fields)
        {
            var words = System.Text.RegularExpressions.Regex.Split(field, "(?<=[a-z])(?=[A-Z])");
            Assert.DoesNotContain(words, w => forbidden.Contains(w, StringComparer.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void SavingATemplateTwiceReplacesIt()
    {
        _service.SaveTemplate("visit", "v1", ["storage-analyze"], Catalog, NewContext());
        _service.SaveTemplate("visit", "v2", ["system-diagnose"], Catalog, NewContext());

        var template = Assert.Single(_service.ReadTemplates().Templates);
        Assert.Equal("v2", template.Description);
        Assert.Equal(["system-diagnose"], template.OperationIds);
    }

    [Fact]
    public void AnEmptyTemplateSummarySaysItHasNoStepsRatherThanLookingComplete()
    {
        Assert.Contains("contains no steps", new MachineProfileService.MaintenanceTemplate("t", "d", []).Summary);
    }

    // --- Inventory ----------------------------------------------------------

    [Fact]
    public async Task AnEmptyInventoryReportsZeroOfEachRatherThanFailing()
    {
        var result = await _service.InventoryAsync(NewContext());

        Assert.Contains("0 machine(s)", result.Summary);
        Assert.Contains("0 template(s)", result.Summary);
    }

    [Fact]
    public async Task AnUnreadableListIsReportedAsNeedingAttentionRatherThanAsEmpty()
    {
        File.WriteAllText(_service.ProfilesFile, "{ broken");

        var result = await _service.InventoryAsync(NewContext());

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
    }

    [Fact]
    public async Task TheInventoryStatesThatTemplatesCannotCarryCommands()
    {
        var ctx = NewContext();
        await _service.InventoryAsync(ctx);

        Assert.Contains(ctx.Events, e => e.Message.Contains("nowhere in a template to put a command", StringComparison.OrdinalIgnoreCase));
    }
}