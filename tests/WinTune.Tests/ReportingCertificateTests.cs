using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// The remediation certificate and the redacted customer report.
/// </summary>
/// <remarks>
/// These documents are read by someone deciding whether to trust a machine they did not watch being fixed.
/// Almost every assertion here is about not saying more than the evidence supports.
/// </remarks>
public sealed class ReportingCertificateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-cert-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;
    private readonly HistoryService _history;
    private readonly ReportingCertificateService _service;

    public ReportingCertificateTests()
    {
        Directory.CreateDirectory(_root);
        _log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
        _history = new HistoryService(_root, _log);
        _service = new ReportingCertificateService(_root, _log, _history);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private OperationContext NewContext() => new("cert", _log);

    private static OperationResult Result(
        string id = "cleanup-safe",
        OperationResultKind kind = OperationResultKind.Completed,
        bool reboot = false,
        string summary = "s") =>
        new(id, id, kind, summary, [], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, reboot, null);

    // --- The wording a certificate may use ---------------------------------

    [Fact]
    public void NoPathThroughTheServiceCanProduceTheWordAllClear()
    {
        // If some future outcome mapped to a phrase like this, the certificate would be asserting something no
        // amount of evidence supports. The test is deliberately blunt about it.
        var render = _service.Build("pc-01", [Result()]).Render();
        var customer = _service.Certificate.Render("pc-01", "Acme", [Result()]);

        foreach (var text in new[] { render, customer })
        {
            Assert.DoesNotContain("all clear", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("all healthy", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("100%", text);
            Assert.DoesNotContain("/100", text);
        }
    }

    [Fact]
    public void EveryCertificateStatesTheThingsItDoesNotClaim()
    {
        var rendered = _service.Build("pc-01", [Result()]).Render();

        Assert.Contains("WHAT THIS DOCUMENT DOES NOT CLAIM", rendered);
        Assert.Contains("not a health score", rendered);
        Assert.Contains("not a prediction", rendered);
        Assert.Contains("not an independent audit", rendered);
    }

    [Fact]
    public void NoFindingsIsDescribedAsNoFindingsOnTheDayRatherThanAsHealthy()
    {
        var rendered = _service.Build("pc-01", [Result()]).Render();

        Assert.Contains("on the date shown", rendered);
    }

    // --- Not-done work is never omitted -------------------------------------

    [Fact]
    public void AnOperationWaitingOnARestartIsRecordedAsNotDoneRatherThanAsWork()
    {
        // This is the case the certificate exists for. A change that has not finished taking effect is not
        // remediation, and listing it as completed with a footnote is how it gets mistaken for done.
        var certificate = _service.Build("pc-01", [Result(reboot: true)]);

        Assert.DoesNotContain(certificate.Lines, l => l.Kind == CertificateLineKind.Work);
        var notDone = Assert.Single(certificate.Lines, l => l.Kind == CertificateLineKind.NotDone);
        Assert.Contains("restart", notDone.Statement, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AFailureIsRecordedAsNotDone()
    {
        var certificate = _service.Build("pc-01", [Result(kind: OperationResultKind.Failed)]);

        Assert.Contains(certificate.Lines, l => l.Kind == CertificateLineKind.NotDone);
    }

    [Fact]
    public void ARolledBackOperationSaysSoRatherThanAppearingAsWork()
    {
        var certificate = _service.Build("pc-01", [Result(kind: OperationResultKind.RolledBack)]);

        Assert.Contains(certificate.Lines,
            l => l.Kind == CertificateLineKind.NotDone && l.Statement.Contains("rolled back", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ACompletedOperationSaysTheOutcomeWasNotItselfVerified()
    {
        // The distinction the product's whole verification model rests on, restated on the page a customer reads.
        var certificate = _service.Build("pc-01", [Result(kind: OperationResultKind.Completed)]);

        Assert.Contains(certificate.Lines, l => l.Statement.Contains("not itself verified", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AFixedOperationIsWordedAsReportedFixedAndVerified()
    {
        var certificate = _service.Build("pc-01", [Result(kind: OperationResultKind.Fixed)]);

        Assert.Contains(certificate.Lines,
            l => l.Kind == CertificateLineKind.Work && l.Statement.Contains("recorded by the verification step", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CompletedAndFixedAreNotDescribedWithTheSameWords()
    {
        var completed = _service.Build("pc-01", [Result(kind: OperationResultKind.Completed)]).Lines[0].Statement;
        var fixedLine = _service.Build("pc-01", [Result(kind: OperationResultKind.Fixed)]).Lines[0].Statement;

        Assert.NotEqual(completed, fixedLine);
    }

    // --- Built from real history --------------------------------------------

    [Fact]
    public async Task WithNoHistoryTheAnswerIsThatThereIsNothingToCertify()
    {
        // A certificate is generated from results, never written from memory. Until something has run, any
        // certificate would be fiction.
        var ctx = NewContext();
        var result = await _service.DiagnoseCertificateReadinessAsync(ctx);

        Assert.Contains("No operation history", result.Summary);
        Assert.Contains(ctx.Events, e => e.Message.Contains("never written from memory", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UnfinishedWorkIsCountedSeparatelyFromCompletedWork()
    {
        // A summary that said "5 operations" without saying three of them failed is a summary someone reads wrongly.
        _history.Record(Result("a", OperationResultKind.Completed));
        _history.Record(Result("b", OperationResultKind.Failed));
        _history.Record(Result("c", reboot: true));

        var ctx = NewContext();
        var result = await _service.DiagnoseCertificateReadinessAsync(ctx);

        Assert.Contains("2 not complete", result.Summary);
    }

    [Fact]
    public async Task TheReadinessOperationStatesThatItCannotSayAllClear()
    {
        _history.Record(Result("a"));

        var ctx = NewContext();
        await _service.DiagnoseCertificateReadinessAsync(ctx);

        Assert.Contains(ctx.Events, e => e.Message.Contains("cannot say", StringComparison.OrdinalIgnoreCase));
    }

    // --- Filenames ----------------------------------------------------------

    [Fact]
    public void AMachineLabelCannotEscapeTheCertificateDirectoryThroughItsFilename()
    {
        // The label is technician-supplied free text and this writes it into a filename.
        Assert.Equal("pc___01", ReportingCertificateService.Sanitise("pc<>|01"));
        Assert.Equal("certificate", ReportingCertificateService.Sanitise("   "));
        Assert.DoesNotContain('/', ReportingCertificateService.Sanitise("a/b"));
        Assert.DoesNotContain('\\', ReportingCertificateService.Sanitise(@"a\b"));
    }

    [Fact]
    public void WritingACertificateUsesAFixedDirectoryAndReportsWhereItWent()
    {
        var certificate = _service.Build("reception-pc", [Result()]);

        var result = _service.WriteCertificate(certificate, NewContext());

        Assert.Equal(OperationResultKind.Completed, result.Kind);
        var files = Directory.GetFiles(_service.OutputDirectory, "*.txt");
        Assert.Single(files);
        Assert.Contains("REMEDIATION CERTIFICATE", File.ReadAllText(files[0]));
    }

    // --- Redaction ----------------------------------------------------------

    [Fact]
    public void TheCustomerReportIsRedactedAtGenerationRatherThanCopiedAndScrubbed()
    {
        // Writing a full report and then scrubbing a copy leaves the original behind, and the original is the one
        // that gets attached to the wrong email.
        var json = _service.Certificate.Render("reception-pc", "Acme Ltd", [Result(summary: "serviced reception-pc for Acme Ltd")]);

        Assert.DoesNotContain("reception-pc", json);
        Assert.DoesNotContain("Acme Ltd", json);
        Assert.Contains("[redacted]", json);
    }

    [Fact]
    public void EachRedactionLevelSaysWhatItRemovedAndThatItIsNotAnonymisation()
    {
        var level1 = _service.Certificate.Render("pc-01", "Acme", [Result()], 1);
        var level3 = _service.Certificate.Render("pc-01", "Acme", [Result()], 3);

        Assert.Contains("machine name and client name", level1);
        Assert.Contains("Operational detail has been removed", level3);
        Assert.Contains("not anonymisation", level1);
        Assert.Contains("not anonymisation", level3);
    }

    [Fact]
    public void LevelTwoRemovesUserPathsThatSurviveLevelOne()
    {
        Assert.Equal("failed at [path]", CustomerReportService.Redact(@"failed at C:\Users\jsmith\AppData\Local", 2));
        Assert.Contains("jsmith", CustomerReportService.Redact(@"failed at C:\Users\jsmith\AppData\Local", 1));
    }

    [Fact]
    public void LevelThreeRemovesNumericValuesButKeepsTheOutcome()
    {
        var redacted = CustomerReportService.Redact("reclaimed 4096 bytes in 3 steps", 3);

        Assert.DoesNotContain("4096", redacted);
        Assert.DoesNotContain("3 steps", redacted);
    }

    [Fact]
    public void AReportWithNothingToRedactIsStillLabelledWithItsLevel()
    {
        var json = _service.Certificate.Render("pc-01", null, [], 1);

        Assert.Contains("\"redactionLevel\": 1", json);
        Assert.Equal("[]", System.Text.Json.JsonDocument.Parse(json).RootElement
            .GetProperty("operations").ToString().Replace(" ", ""));
    }
}