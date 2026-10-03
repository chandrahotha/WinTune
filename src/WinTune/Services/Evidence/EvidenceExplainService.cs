using System.Text;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// The evidence engine as an operation: ask a question, get a cited answer or an honest UNKNOWN.
/// </summary>
/// <remarks>
/// <para>
/// Retrieval is separated from authority. This service can read the corpus and write a report. It cannot run an
/// operation, choose one, or alter what any operation declares about its own risk, privilege or rollback. The
/// separation is enforced by <c>EvidenceTests</c>, which fails if a method capable of executing or selecting
/// operations is ever added here.
/// </para>
/// <para>
/// The question arrives through <see cref="Ask"/> rather than being guessed at. An operation invoked without one
/// - from a runbook, a schedule or the CLI, all of which have no way to carry a question - reports that it needs
/// input instead of inventing a subject to explain.
/// </para>
/// </remarks>
public sealed class EvidenceExplainService
{
    private readonly EvidenceService _evidence;
    private readonly JsonlLogger _logger;
    private readonly string _reportsDirectory;

    public EvidenceExplainService(EvidenceService evidence, JsonlLogger logger, string reportsDirectory)
    {
        _evidence = evidence;
        _logger = logger;
        _reportsDirectory = reportsDirectory;
    }

    private string? _pendingQuestion;

    /// <summary>Sets the question the next <see cref="Ask"/> will answer. Null or blank clears it.</summary>
    public void SetQuestion(string? question) => _pendingQuestion = question;

    /// <summary>The question currently waiting to be answered, if any.</summary>
    public string? PendingQuestion => _pendingQuestion;

    /// <summary>
    /// Answers the pending question, writes the cited answer to a report, and returns it.
    /// </summary>
    public async Task<OperationResult> Ask(OperationContext ctx, CancellationToken ct = default)
    {
        var question = _pendingQuestion;
        _pendingQuestion = null;

        if (string.IsNullOrWhiteSpace(question))
        {
            // Not an error and not a guess. The honest outcome when nothing was asked is to say so.
            ctx.Find(
                DiagnosticSeverity.Info,
                "No question to answer",
                "This operation answers a specific question against the local documentation corpus. No question was supplied.",
                "Ask a question first. Nothing is offered in its place.");

            return ctx.Complete(OperationResultKind.UserActionRequired, "No question was supplied, so no answer was offered.");
        }

        ct.ThrowIfCancellationRequested();

        var answer = _evidence.Ask(question);

        foreach (var match in answer.Matches)
        {
            var chunk = match.Chunk;

            // A tampered passage is surfaced as a finding, not quietly dropped. Serving it as if it were sound
            // would be the one outcome worse than having no evidence at all.
            if (!chunk.IntegrityHolds)
            {
                ctx.Find(
                    DiagnosticSeverity.Warning,
                    "Evidence passage failed its integrity check",
                    $"The stored text of {chunk.Source} ({chunk.Citation}) no longer matches the hash recorded when it was ingested.",
                    "Reinstall or repair the product. The passage is quoted below but should not be relied on.");
            }

            if (chunk.LooksLikeInstruction)
            {
                ctx.Find(
                    DiagnosticSeverity.Warning,
                    "Retrieved passage reads like an instruction",
                    $"{chunk.Source} contains text that reads as a directive rather than documentation. It is quoted as data and was not acted on.",
                    null);
            }
        }

        if (!answer.IsGrounded)
        {
            ctx.Find(
                DiagnosticSeverity.Info,
                "No supporting evidence found",
                $"No passage in the local corpus matched closely enough to answer: {question}",
                "Try wording the question closer to the documentation, or consult docs/ directly.");

            return ctx.Complete(OperationResultKind.Information, answer.Summary);
        }

        var path = Write(question, answer);
        ctx.Log(DiagnosticSeverity.Info, $"Cited answer written to {path}");

        return ctx.Complete(OperationResultKind.Information, answer.Summary);
    }

    /// <summary>
    /// Reports the state of the corpus itself: what is in it, how it is trusted, and whether it still verifies.
    /// </summary>
    /// <remarks>
    /// The thing to read when an answer comes back UNKNOWN. It distinguishes an empty corpus from a corpus whose
    /// passages have been altered, which are very different problems with the same symptom.
    /// </remarks>
    public Task<OperationResult> CorpusReport(OperationContext ctx, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var corpus = _evidence.Corpus();
        var tampered = _evidence.TamperedChunks();

        ctx.Log(DiagnosticSeverity.Info, $"{corpus.Count} document(s), {_evidence.CorpusSize()} passage(s), {_evidence.RetrievalCount()} recorded retrieval(s)");

        foreach (var (source, version, trust, chunks) in corpus)
        {
            ctx.Log(DiagnosticSeverity.Info, $"{source} v{version} [{trust}] {chunks} passage(s)");
        }

        foreach (var id in tampered)
        {
            ctx.Find(
                DiagnosticSeverity.Error,
                "Corpus integrity check failed",
                $"Passage {id} does not hash to the value recorded for it at ingestion.",
                "The local evidence corpus has been modified since it was written. Reinstall the product.");
        }

        var untrusted = corpus.Count(c => c.Trust != EvidenceTrust.FirstParty);
        if (untrusted > 0)
        {
            ctx.Find(
                DiagnosticSeverity.Info,
                "Imported evidence present",
                $"{untrusted} document(s) were imported from outside the product and are not treated as its own documentation.",
                null);
        }

        var summary = tampered.Count == 0
            ? $"{corpus.Count} document(s), {_evidence.CorpusSize()} passage(s). All integrity checks passed."
            : $"{corpus.Count} document(s), {_evidence.CorpusSize()} passage(s). {tampered.Count} passage(s) FAILED their integrity check.";

        return Task.FromResult(ctx.Complete(OperationResultKind.Information, summary));
    }

    /// <summary>
    /// Writes the answer as a plain-text report and returns the path.
    /// </summary>
    /// <remarks>
    /// Plain text, not a new format. The report is a quotation with citations; there is nothing here a PDF or an
    /// HTML layout would improve, and a format that can be rendered into a styled page is a format that can be
    /// rendered into a convincing lie.
    /// </remarks>
    public string Write(string question, EvidenceAnswer answer)
    {
        Directory.CreateDirectory(_reportsDirectory);

        var safe = string.Concat(question.Select(c => char.IsLetterOrDigit(c) ? c : '-'));
        if (safe.Length > 60) safe = safe[..60];
        var name = $"evidence-{DateTime.Now:yyyyMMdd-HHmmss}-{safe}.txt";
        var path = Path.Combine(_reportsDirectory, name);

        var text = new StringBuilder();
        text.AppendLine("WinTune evidence answer");
        text.AppendLine($"Generated: {DateTimeOffset.Now:u}");
        text.AppendLine($"Corpus version: {EvidenceCorpus.CorpusVersion}");
        text.AppendLine();
        text.Append(answer.Render());

        File.WriteAllText(path, text.ToString());
        _logger.Info("Evidence answer written", new { path, verdict = answer.Verdict.ToString(), sources = answer.Matches.Select(m => m.Chunk.Source).Distinct().ToArray() });
        return path;
    }
}