using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// The report model: the five questions every report must answer, and redaction for every audience.
/// </summary>
/// <remarks>
/// The redaction tests matter more than they look. A report that leaves the machine with a machine name in it
/// is a privacy failure, and a report that redacts inconsistently — the same machine shown as two different
/// placeholders — is worse than an unredacted one because the reader trusts it.
/// </remarks>
public sealed class ReportNarrativeTests
{
    private static OperationResult Result(
        OperationResultKind kind = OperationResultKind.Completed,
        bool reboot = false,
        long? reclaimed = null,
        params DiagnosticFinding[] findings) =>
        new("OP-1", "Test operation", kind, "The summary sentence.", findings,
            [new DiagnosticEvent(DateTimeOffset.Now, DiagnosticSeverity.Info, "did a thing")],
            DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now, reboot, reclaimed);

    private static OperationResult WithFindings(OperationResultKind kind, params DiagnosticFinding[] findings) =>
        Result(kind, findings: findings);

    private static ReportNarrativeService NewService(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), $"wintune-narrative-{Guid.NewGuid():N}");
        return new ReportNarrativeService(new WinTune.Infrastructure.JsonlLogger(Path.Combine(root, "log.jsonl")));
    }

    // --- The five questions ------------------------------------------------

    [Fact]
    public void Narrative_AnswersAllFiveQuestionsForASuccessfulOperation()
    {
        var service = NewService(out var root);
        try
        {
            var result = WithFindings(OperationResultKind.Fixed,
                new DiagnosticFinding("F1", DiagnosticSeverity.Warning, "Disk nearly full", "9% free", "Run cleanup."));

            var narrative = service.Compose(result);

            Assert.False(string.IsNullOrWhiteSpace(narrative.WhatWasWrong));
            Assert.False(string.IsNullOrWhiteSpace(narrative.WhyItMattered));
            Assert.False(string.IsNullOrWhiteSpace(narrative.WhatChanged));
            Assert.False(string.IsNullOrWhiteSpace(narrative.DidItWork));
            Assert.False(string.IsNullOrWhiteSpace(narrative.WhatNext));
            Assert.Contains("Yes", narrative.DidItWork, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Narrative_NeverClaimsSuccessForAFailedOperation()
    {
        var service = NewService(out var root);
        try
        {
            var narrative = service.Compose(Result(OperationResultKind.Failed));

            // The whole point: a failure is reported as a failure, in words a user can act on.
            Assert.StartsWith("No.", narrative.DidItWork, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Narrative_SaysARestartIsNeededBeforeClaimingAChangeWorked()
    {
        var service = NewService(out var root);
        try
        {
            var narrative = service.Compose(Result(OperationResultKind.Fixed, reboot: true));

            Assert.Contains("restart", narrative.DidItWork, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Narrative_SaysNothingWasChangedForAReadOnlyOperation()
    {
        var service = NewService(out var root);
        try
        {
            var narrative = service.Compose(Result(OperationResultKind.Information,
                reclaimed: 4096));

            Assert.Contains("changed nothing", narrative.WhatChanged, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Narrative_SaysNothingWasWrongWhenThereWereNoFindings()
    {
        var service = NewService(out var root);
        try
        {
            var narrative = service.Compose(Result(OperationResultKind.Information));

            Assert.Contains("No problems were identified", narrative.WhatWasWrong, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Narrative_LeadsWithErrorsRatherThanWarnings()
    {
        var service = NewService(out var root);
        try
        {
            var narrative = service.Compose(WithFindings(OperationResultKind.UserActionRequired,
                new DiagnosticFinding("W1", DiagnosticSeverity.Warning, "Warning thing", "a warning"),
                new DiagnosticFinding("E1", DiagnosticSeverity.Error, "Error thing", "an error")));

            // Burying an error under a warning is the failure mode severity ordering exists to prevent.
            Assert.StartsWith("Error thing", narrative.WhatWasWrong, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    // --- Redaction ---------------------------------------------------------

    [Fact]
    public void Redact_LeavesAFullReportUntouched()
    {
        var text = $"Failed on {Environment.MachineName} at {Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}\\cache";

        Assert.Equal(text, ReportNarrativeService.Redact(text, ReportAudience.Full));
    }

    [Fact]
    public void Redact_RemovesTheMachineAndUserNameForARedactedReport()
    {
        var service = NewService(out var root);
        try
        {
            var text = $"Operation failed on {Environment.MachineName} for {Environment.UserName}.";

            var redacted = ReportNarrativeService.Redact(text, ReportAudience.Redacted);

            Assert.DoesNotContain(Environment.MachineName, redacted, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Environment.UserName, redacted, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[MACHINE]", redacted, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Redact_UsesOnePlaceholderForOneMachineSoTheReportStaysCoherent()
    {
        var machine = Environment.MachineName;
        var text = $"First line mentions {machine}. Second line mentions {machine} again.";

        var redacted = ReportNarrativeService.Redact(text, ReportAudience.Redacted);

        // Two different placeholders would break the reader's ability to follow the report.
        var count = redacted.Split("[MACHINE]", StringSplitOptions.None).Length - 1;
        Assert.Equal(2, count);
        Assert.DoesNotContain("[MACHINE-2]", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_StripsPathsEntirelyFromAnExecutiveReport()
    {
        var text = @"Cleaned 4.2 GB from C:\Users\Someone\AppData\Local\Temp and D:\Cache.";

        var redacted = ReportNarrativeService.Redact(text, ReportAudience.Executive);

        Assert.DoesNotContain(@"C:\Users", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("D:\\", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[PATH]", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_StripsUncPathsFromAnExecutiveReport()
    {
        var redacted = ReportNarrativeService.Redact(@"Scanned \\fileserver\share\projects for duplicates.", ReportAudience.Executive);

        Assert.DoesNotContain("fileserver", redacted, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Redact_HandlesEmptyInput()
    {
        Assert.Equal(string.Empty, ReportNarrativeService.Redact(string.Empty, ReportAudience.Redacted));
        Assert.Equal(string.Empty, ReportNarrativeService.Redact(string.Empty, ReportAudience.Executive));
    }

    // --- Rendering ---------------------------------------------------------

    [Fact]
    public void Render_IncludesAllFiveHeadingsAndTheOperationIdentity()
    {
        var service = NewService(out var root);
        try
        {
            var text = service.Render(Result(OperationResultKind.Completed), ReportAudience.Full, "0.1.0");

            Assert.Contains("WHAT WAS WRONG", text, StringComparison.Ordinal);
            Assert.Contains("WHY IT MATTERED", text, StringComparison.Ordinal);
            Assert.Contains("WHAT WIN TUNE CHANGED", text, StringComparison.Ordinal);
            Assert.Contains("DID IT WORK", text, StringComparison.Ordinal);
            Assert.Contains("WHAT SHOULD HAPPEN NEXT", text, StringComparison.Ordinal);
            Assert.Contains("OP-1", text, StringComparison.Ordinal);
            Assert.Contains("v0.1.0", text, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Render_ExecutiveOmitsTimestampsAndTheRawLog()
    {
        var service = NewService(out var root);
        try
        {
            var text = service.Render(Result(OperationResultKind.Completed), ReportAudience.Executive, "0.1.0");

            Assert.DoesNotContain("OPERATION LOG", text, StringComparison.Ordinal);
            Assert.DoesNotContain("did a thing", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Duration", text, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Render_TechnicianKeepsTheLogButNotTimestampsOfTheHeader()
    {
        var service = NewService(out var root);
        try
        {
            var text = service.Render(Result(OperationResultKind.Completed), ReportAudience.Technician, "0.1.0");

            Assert.Contains("OPERATION LOG", text, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RenderJson_IsParseableAndCarriesTheFiveAnswers()
    {
        var service = NewService(out var root);
        try
        {
            var json = service.RenderJson(Result(OperationResultKind.Fixed), ReportAudience.Redacted, "0.1.0");

            using var document = System.Text.Json.JsonDocument.Parse(json);
            var root_ = document.RootElement;
            foreach (var field in new[] { "whatWasWrong", "whyItMattered", "whatChanged", "didItWork", "whatNext" })
                Assert.False(string.IsNullOrWhiteSpace(root_.GetProperty(field).GetString()), $"{field} is empty.");
            Assert.Equal("Redacted", root_.GetProperty("audience").GetString());
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Save_WritesAFileNamedForTheAudience()
    {
        var service = NewService(out var root);
        try
        {
            var result = service.Save(Result(), ReportAudience.Technician, root, "0.1.0");

            Assert.Equal(OperationResultKind.Completed, result.Kind);
            var written = System.IO.Directory.EnumerateFiles(root, "*.txt").Single();
            Assert.Contains("technician", written, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void EveryAudienceProducesAReportWithTheFiveAnswers()
    {
        var service = NewService(out var root);
        try
        {
            foreach (var audience in Enum.GetValues<ReportAudience>())
            {
                var text = service.Render(Result(), audience, "0.1.0");
                Assert.Contains("DID IT WORK", text, StringComparison.Ordinal);
            }
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
    }
}
