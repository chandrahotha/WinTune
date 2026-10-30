using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using WinTune.Data;
using WinTune.Infrastructure;

namespace WinTune.Services;

/// <summary>
/// Ingests documentation into the local corpus and answers questions from it.
/// </summary>
/// <remarks>
/// <para>
/// <b>No model, no network, no account.</b> Retrieval is lexical over an inverted index held in the database the
/// product already has. That is a deliberate trade: a vector store would give better ranking on a large corpus
/// and would need an embedding model, which is a multi-megabyte dependency and, more importantly, a second thing
/// that can be wrong. A few hundred passages are well within what exact term matching handles well.
/// </para>
/// <para>
/// <b>Answers are quotations, never paraphrases.</b> Each sentence in the output is a verbatim span of a stored
/// passage, paired with that passage's citation. There is no summarisation step, so there is nothing in the
/// pipeline capable of inventing a claim that the documentation does not contain. When nothing matches, the
/// answer is <c>UNKNOWN</c> and says so.
/// </para>
/// <para>
/// <b>Every retrieval is written to the audit table</b>, including the ones that returned nothing. A question
/// that produced no evidence is worth as much to a support case as one that did.
/// </para>
/// </remarks>
public sealed partial class EvidenceService
{
    /// <summary>A passage below this score is not evidence of anything.</summary>
    internal const double MinimumScore = 0.18;

    /// <summary>Terms from the question a passage must share to count as an answer on volume alone.</summary>
    internal const int MinimumMatchedTerms = 2;

    /// <summary>
    /// Fraction of the question's terms a passage must cover when it shares fewer than
    /// <see cref="MinimumMatchedTerms"/> of them.
    /// </summary>
    internal const double MinimumCoverage = 0.5;

    private readonly Database _database;
    private readonly JsonlLogger _logger;

    public EvidenceService(Database database, JsonlLogger logger)
    {
        _database = database;
        _logger = logger;
    }

    // --- Ingestion ----------------------------------------------------------

    /// <summary>
    /// Adds a document, replacing any earlier version of the same source.
    /// </summary>
    /// <remarks>
    /// Re-ingesting a source replaces it rather than accumulating copies, so a documentation update does not leave
    /// two contradictory passages in the corpus - one of which will eventually be cited for something the other
    /// contradicts.
    /// </remarks>
    public EvidenceIngestResult Ingest(string source, string version, string text, EvidenceTrust trust = EvidenceTrust.FirstParty)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(text);

        var normalised = EvidenceIntegrity.Normalise(text);
        var documentHash = EvidenceIntegrity.Hash(normalised);

        using var transaction = _database.Connection.BeginTransaction();

        long documentId;
        using (var find = _database.Connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = "SELECT id FROM evidence_documents WHERE source = $s AND version = $v;";
            find.Parameters.AddWithValue("$s", source);
            find.Parameters.AddWithValue("$v", version);
            var existing = find.ExecuteScalar();
            documentId = existing is null ? 0 : Convert.ToInt64(existing);
        }

        if (documentId != 0)
        {
            using var remove = _database.Connection.CreateCommand();
            remove.Transaction = transaction;
            remove.CommandText = "DELETE FROM evidence_documents WHERE id = $id;";
            remove.Parameters.AddWithValue("$id", documentId);
            remove.ExecuteNonQuery();
        }

        // Every earlier version of this source goes too, not only the identical version.
        //
        // Replacing only (source, version) left superseded text in the corpus, which is precisely what the method
        // promises not to do: two contradictory passages both remain retrievable, and one of them eventually gets
        // cited for something the other denies. A test caught it. Version history belongs in git, not in the
        // corpus a report quotes from.
        using (var removeVersions = _database.Connection.CreateCommand())
        {
            removeVersions.Transaction = transaction;
            removeVersions.CommandText = "DELETE FROM evidence_documents WHERE source = $s AND id <> $keep;";
            removeVersions.Parameters.AddWithValue("$s", source);
            removeVersions.Parameters.AddWithValue("$keep", documentId);
            removeVersions.ExecuteNonQuery();
        }

        using (var insert = _database.Connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO evidence_documents(source, version, sha256, byte_length, ingested_utc)
                VALUES($s,$v,$h,$b,$t);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$s", source);
            insert.Parameters.AddWithValue("$v", version);
            insert.Parameters.AddWithValue("$h", documentHash);
            insert.Parameters.AddWithValue("$b", normalised.Length);
            insert.Parameters.AddWithValue("$t", Repository.Iso(DateTimeOffset.UtcNow));
            documentId = Convert.ToInt64(insert.ExecuteScalar());
        }

        var chunks = Split(normalised);
        var ordinal = 0;
        var flagged = 0;

        foreach (var (heading, body) in chunks)
        {
            if (string.IsNullOrWhiteSpace(body)) continue;
            if (EvidenceIntegrity.LooksLikeInstruction(body)) flagged++;

            long chunkId;
            using (var insertChunk = _database.Connection.CreateCommand())
            {
                insertChunk.Transaction = transaction;
                insertChunk.CommandText = """
                    INSERT INTO evidence_chunks(document_id, ordinal, heading, body, sha256, token_count, trust)
                    VALUES($d,$o,$h,$b,$s,$t,$tr);
                    SELECT last_insert_rowid();
                    """;
                insertChunk.Parameters.AddWithValue("$d", documentId);
                insertChunk.Parameters.AddWithValue("$o", ordinal);
                insertChunk.Parameters.AddWithValue("$h", heading);
                insertChunk.Parameters.AddWithValue("$b", body);
                insertChunk.Parameters.AddWithValue("$s", EvidenceIntegrity.Hash(body));
                insertChunk.Parameters.AddWithValue("$t", Tokenise(body).Count);
                insertChunk.Parameters.AddWithValue("$tr", trust.ToString());
                chunkId = Convert.ToInt64(insertChunk.ExecuteScalar());
            }

            foreach (var term in Tokenise(body).Distinct(StringComparer.Ordinal))
            {
                using var index = _database.Connection.CreateCommand();
                index.Transaction = transaction;
                index.CommandText = "INSERT OR IGNORE INTO evidence_terms(term, chunk_id) VALUES($t,$c);";
                index.Parameters.AddWithValue("$t", term);
                index.Parameters.AddWithValue("$c", chunkId);
                index.ExecuteNonQuery();
            }

            ordinal++;
        }

        transaction.Commit();

        if (flagged > 0)
        {
            // Flagged, not removed. A passage that reads like an instruction is still a passage; hiding it would
            // mean a reader cannot tell "absent" from "withheld", which is its own dishonesty.
            _logger.Warn("Evidence passages read like instructions and were flagged for review", new { source, flagged });
        }

        return new EvidenceIngestResult(source, version, documentHash, ordinal, flagged);
    }

    public sealed record EvidenceIngestResult(string Source, string Version, string DocumentSha256, int Chunks, int Flagged);

    /// <summary>
    /// Splits markdown into heading-plus-body passages.
    /// </summary>
    /// <remarks>
    /// Split on headings rather than on a fixed length so a passage keeps its section name, which is most of what
    /// makes a citation useful.
    /// </remarks>
    internal static IReadOnlyList<(string Heading, string Body)> Split(string markdown)
    {
        var passages = new List<(string, string)>();
        var heading = string.Empty;
        var buffer = new StringBuilder();

        foreach (var raw in (markdown ?? string.Empty).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var match = HeadingPattern().Match(line);
            if (match.Success)
            {
                if (!string.IsNullOrWhiteSpace(buffer.ToString())) passages.Add((heading, buffer.ToString().Trim()));
                heading = match.Groups[1].Value.Trim();
                buffer.Clear();
                continue;
            }

            buffer.AppendLine(line);
        }

        if (!string.IsNullOrWhiteSpace(buffer.ToString())) passages.Add((heading, buffer.ToString().Trim()));
        return passages;
    }

    [GeneratedRegex(@"^#{1,6}\s+(.+)$")]
    private static partial Regex HeadingPattern();

    // --- Tokenising ---------------------------------------------------------

    /// <summary>
    /// Splits text into terms, discarding stop words.
    /// </summary>
    /// <remarks>
    /// Stop words are dropped because "the", "is" and "of" match almost everything, and a corpus ranked by
    /// common words returns the same three passages for every question.
    /// </remarks>
    internal static List<string> Tokenise(string text)
    {
        var tokens = new List<string>();
        foreach (var raw in (text ?? string.Empty).Split(new[] { ' ', '\t', '\n', '\r', '.', ',', ';', ':', '(', ')', '[', ']', '{', '}', '"', '\'', '/', '\\', '|', '*', '#', '-', '_', '=', '<', '>', '?', '!', '@', '$', '%', '^', '&', '+', '~', '`' },
            StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim().ToLowerInvariant();
            if (token.Length < 3) continue;
            if (StopWords.Contains(token)) continue;
            tokens.Add(token);
        }
        return tokens;
    }

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "are", "but", "not", "you", "all", "any", "can", "had", "her", "was", "one",
        "our", "out", "day", "get", "has", "him", "his", "how", "its", "may", "new", "now", "old", "see", "two",
        "way", "who", "did", "yes", "this", "that", "with", "from", "they", "will", "have", "been", "were",
        "which", "there", "their", "would", "about", "into", "than", "then", "them", "these", "some", "could",
        "when", "what", "your", "also", "only", "over", "such", "each", "more", "most", "must", "does", "done"
    };

    // --- Retrieval ----------------------------------------------------------

    /// <summary>
    /// Answers a question from the corpus, or returns <see cref="EvidenceVerdict.Unknown"/>.
    /// </summary>
    /// <remarks>
    /// Always writes an audit row, including when the answer is UNKNOWN. A question that found nothing is
    /// exactly the kind of thing a support case needs to be able to see.
    /// </remarks>
    public EvidenceAnswer Ask(string question, int topK = 3, string? operationId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);

        var terms = Tokenise(question).Distinct(StringComparer.Ordinal).ToList();
        var matches = Score(terms, topK);

        EvidenceVerdict verdict;
        string explanation;

        if (terms.Count == 0)
        {
            verdict = EvidenceVerdict.Unknown;
            explanation = "The question contains no searchable terms.";
        }
        else if (matches.Count == 0 || matches[0].Score < MinimumScore)
        {
            verdict = EvidenceVerdict.Unknown;
            explanation = matches.Count == 0
                ? "No passage in the local corpus shares a term with the question."
                : $"The best match scored {matches[0].Score:F2}, below the {MinimumScore:F2} needed to call it evidence.";
        }
        else if (!AccountsForTheQuestion(terms, matches[0]))
        {
            // The score gate alone cannot catch this. A question about quarterly revenue shares the word "explain"
            // with the documentation for the explain operation; "explain" is rare in this corpus, so the
            // inverse-document-frequency weighting calls that valuable and the passage clears 0.18.
            //
            // One shared word is a coincidence of vocabulary, not evidence, and quoting it is precisely the guessing
            // the product promises never to do. A passage is an answer only when it accounts for most of what was
            // asked, or for several of its terms.
            verdict = EvidenceVerdict.Unknown;
            var unaccounted = UnmatchedTerms(terms, matches[0]);
            explanation = $"The closest passage accounts for {matches[0].MatchedTerms.Count} of the {terms.Count} terms asked and leaves " +
                          $"{unaccounted.Count} unaccounted for ({string.Join(", ", unaccounted)}), which is a shared word rather than an answer.";
        }
        else
        {
            verdict = EvidenceVerdict.Grounded;
            explanation = $"Quoted verbatim from {matches.Count} passage(s) in the local corpus. " +
                          "These are the documentation's words, not a generated explanation.";
        }

        var sentences = verdict == EvidenceVerdict.Grounded
            ? matches.Select(m => BestSentence(m.Chunk.Body, terms)).ToList()
            : [];

        Record(question, verdict, operationId, matches, explainer: "extractive");
        return new EvidenceAnswer(verdict, question, matches, sentences, explanation);
    }

    /// <summary>
    /// True when the closest passage really is an answer to the question rather than a passage that happens to
    /// contain one of its words.
    /// </summary>
    /// <remarks>
    /// Two ways to qualify: share several of the terms asked, or account for at least half of them. The second
    /// clause is what keeps a one-word question ("telemetry") answerable at all - with a single term to go on, full
    /// coverage is the best that any passage can do, and refusing it would be the engine withholding evidence it
    /// legitimately has.
    /// </remarks>
    private static bool AccountsForTheQuestion(IReadOnlyList<string> terms, EvidenceMatch best)
    {
        if (terms.Count == 0) return false;
        if (best.MatchedTerms.Count >= MinimumMatchedTerms) return true;

        return best.MatchedTerms.Count >= Math.Ceiling(terms.Count * MinimumCoverage);
    }

    private static List<string> UnmatchedTerms(IReadOnlyList<string> terms, EvidenceMatch best)
    {
        var matched = best.MatchedTerms.ToHashSet(StringComparer.Ordinal);
        return terms.Where(t => !matched.Contains(t)).ToList();
    }

    /// <summary>
    /// Scores every chunk by term overlap, weighted toward rarer terms.
    /// </summary>
    /// <remarks>
    /// Rare terms count for more than common ones. Without that weighting, a question about a specific service
    /// ranks every passage mentioning "service" equally, and the top hit is whichever one happens to be longest.
    /// </remarks>
    internal List<EvidenceMatch> Score(IReadOnlyList<string> terms, int topK)
    {
        if (terms.Count == 0) return [];

        var documentFrequency = new Dictionary<string, int>(StringComparer.Ordinal);
        var candidates = new HashSet<long>();

        foreach (var term in terms.Distinct(StringComparer.Ordinal))
        {
            using var command = _database.Connection.CreateCommand();
            command.CommandText = "SELECT chunk_id FROM evidence_terms WHERE term = $t;";
            command.Parameters.AddWithValue("$t", term);

            using var reader = command.ExecuteReader();
            var found = 0;
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                candidates.Add(id);
                found++;
            }
            documentFrequency[term] = Math.Max(found, 1);
        }

        var total = Math.Max(candidates.Count, 1);
        var results = new List<EvidenceMatch>();

        foreach (var chunkId in candidates)
        {
            var chunk = LoadChunk(chunkId);
            if (chunk is null) continue;

            var chunkTerms = Tokenise(chunk.Body);
            var chunkSet = chunkTerms.ToHashSet(StringComparer.Ordinal);

            var matched = terms.Distinct(StringComparer.Ordinal).Where(chunkSet.Contains).ToList();
            if (matched.Count == 0) continue;

            // Sum of inverse document frequency over the matched terms, normalised by the query's total weight.
            // A passage matching two rare terms outranks one matching two common ones, which is the behaviour
            // someone expects from search and gets by default from a vector store.
            double weight = 0, possible = 0;
            foreach (var term in terms.Distinct(StringComparer.Ordinal))
            {
                var idf = Math.Log(1 + (total / (double)documentFrequency.GetValueOrDefault(term, 1)));
                possible += idf;
                if (chunkSet.Contains(term)) weight += idf;
            }

            var score = possible <= 0 ? 0 : weight / possible;
            if (score <= 0) continue;
            results.Add(new EvidenceMatch(chunk, score, matched));
        }

        // Equal scores are normal in a lexical index over a few dozen passages, and how they are broken is a
        // ranking decision. Ordering the remainder by file name was not one: a question about what a destructive
        // operation does before it runs cited ARCHITECTURE.md and CLI.md and dropped SAFETY_MODEL.md - the document
        // that states the rule - purely because those names sort earlier. When two passages score the same, the one
        // that matched the *rarer* term is the one addressing the subject that was asked about, so that is the
        // tie-break, with the source name kept only as the final deterministic fallback.
        return results.OrderByDescending(r => r.Score)
            .ThenBy(r => r.MatchedTerms.Min(t => documentFrequency.GetValueOrDefault(t, 1)))
            .ThenBy(r => r.Chunk.Source, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(topK, 1)).ToList();
    }

    private EvidenceChunk? LoadChunk(long chunkId)
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = """
                SELECT c.id, c.heading, c.body, c.sha256, c.ordinal, d.source, d.version, d.ingested_utc, c.trust
                FROM evidence_chunks c JOIN evidence_documents d ON d.id = c.document_id
                WHERE c.id = $id;
                """;
            command.Parameters.AddWithValue("$id", chunkId);

            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;

            // Columns, in order: c.id(0) c.heading(1) c.body(2) c.sha256(3) c.ordinal(4)
            //                     d.source(5) d.version(6) d.ingested_utc(7) c.trust(8)
            return new EvidenceChunk(
                reader.GetInt64(0), reader.GetString(5), reader.GetString(6), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), DateTimeOffset.Parse(reader.GetString(7), null, System.Globalization.DateTimeStyles.RoundtripKind),
                ParseTrust(reader.GetString(8)), reader.GetInt32(4));
    }

    /// <summary>
    /// Reads a stored trust value, treating an unrecognised one as untrusted rather than as ours.
    /// </summary>
    /// <remarks>
    /// The fallback matters. If a future writer stores a value this build does not understand, assuming
    /// <see cref="EvidenceTrust.FirstParty"/> would promote it. Assuming the lowest trust only costs us a
    /// label, whereas the other default would let unknown text speak with our voice.
    /// </remarks>
    private static EvidenceTrust ParseTrust(string stored) =>
        Enum.TryParse(stored, ignoreCase: true, out EvidenceTrust trust) ? trust : EvidenceTrust.Untrusted;

    /// <summary>
    /// Picks the sentence from a passage that best covers the query terms.
    /// </summary>
    /// <remarks>
    /// A quotation, not a summary. Every sentence returned exists character-for-character in the stored passage,
    /// which is what makes "the answer cannot contain a sentence that is not in the documentation" testable.
    /// </remarks>
    internal static string BestSentence(string body, IReadOnlyList<string> terms)
    {
        var sentences = SentenceSplit().Split(body)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0);

        var best = string.Empty;
        var bestScore = -1;

        foreach (var sentence in sentences)
        {
            var set = Tokenise(sentence).ToHashSet(StringComparer.Ordinal);
            var score = terms.Count(set.Contains);
            if (score > bestScore)
            {
                bestScore = score;
                best = sentence;
            }
        }

        // Falling back to the opening of the passage is honest as long as it really is a quotation of it.
        return best.Length > 0 ? best : body.Trim();
    }

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceSplit();

    // --- Audit --------------------------------------------------------------

    private void Record(string question, EvidenceVerdict verdict, string? operationId, IReadOnlyList<EvidenceMatch> matches, string explainer)
    {
        try
        {
            using var command = _database.Connection.CreateCommand();
            command.CommandText = """
                INSERT INTO evidence_retrievals(at_utc, query, query_sha256, verdict, operation_id, chunk_ids, top_score, explainer)
                VALUES($t,$q,$qh,$v,$o,$c,$s,$e);
                """;
            command.Parameters.AddWithValue("$t", Repository.Iso(DateTimeOffset.UtcNow));
            command.Parameters.AddWithValue("$q", question);
            command.Parameters.AddWithValue("$qh", EvidenceIntegrity.Hash(question));
            command.Parameters.AddWithValue("$v", verdict.ToString());
            command.Parameters.AddWithValue("$o", (object?)operationId ?? DBNull.Value);
            command.Parameters.AddWithValue("$c", string.Join(",", matches.Select(m => m.Chunk.Id)));
            command.Parameters.AddWithValue("$s", matches.Count == 0 ? 0 : matches[0].Score);
            command.Parameters.AddWithValue("$e", explainer);
            command.ExecuteNonQuery();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            // An audit write that fails must not turn a working answer into an error, but it must be visible.
            _logger.Warn("Evidence retrieval could not be written to the audit trail", new { error = ex.Message });
        }
    }

    public int CorpusSize() => ReadCount("SELECT COUNT(*) FROM evidence_chunks;");
    public int DocumentCount() => ReadCount("SELECT COUNT(*) FROM evidence_documents;");
    public int RetrievalCount() => ReadCount("SELECT COUNT(*) FROM evidence_retrievals;");

    /// <summary>
    /// The recorded content hash of a document, or null when it is not in the corpus.
    /// </summary>
    /// <remarks>
    /// Used by the corpus bootstrap to decide whether an unchanged build needs rewriting. Comparing hashes rather
    /// than timestamps keeps the decision about the content itself, so a reinstall with the same version still
    /// converges on one copy instead of adding another.
    /// </remarks>
    public string? DocumentHash(string source)
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = "SELECT sha256 FROM evidence_documents WHERE source = $s ORDER BY id DESC LIMIT 1;";
        command.Parameters.AddWithValue("$s", source);
        return command.ExecuteScalar() as string;
    }

    /// <summary>
    /// Whether the corpus already holds exactly this text for this source.
    /// </summary>
    /// <remarks>
    /// Lives here rather than in the bootstrap because the comparison has to use the same normalisation that
    /// <see cref="Ingest"/> applied. Comparing the caller's raw text against a hash of the normalised text
    /// compares two different things, and on CRLF input it disagrees for every document - so an unchanged build
    /// rewrote the whole corpus on every launch, filling the database with copies of itself.
    /// </remarks>
    public bool IsCurrent(string source, string text) =>
        DocumentHash(source) == EvidenceIntegrity.Hash(EvidenceIntegrity.Normalise(text));

    /// <summary>Distinct sources in the corpus, with the trust state each was stored under.</summary>
    public IReadOnlyList<(string Source, string Version, EvidenceTrust Trust, int Chunks)> Corpus()
    {
        var rows = new List<(string, string, EvidenceTrust, int)>();
        using var command = _database.Connection.CreateCommand();
        command.CommandText = """
            SELECT d.source, d.version, MIN(c.trust), COUNT(c.id)
            FROM evidence_documents d LEFT JOIN evidence_chunks c ON c.document_id = d.id
            GROUP BY d.id ORDER BY d.source;
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1), ParseTrust(reader.GetString(2)), reader.GetInt32(3)));
        }
        return rows;
    }

    private int ReadCount(string sql)
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar() ?? 0);
    }

    /// <summary>Chunks whose stored text no longer hashes to what was recorded.</summary>
    public IReadOnlyList<long> TamperedChunks()
    {
        var bad = new List<long>();
        using var command = _database.Connection.CreateCommand();
        command.CommandText = "SELECT id, body, sha256 FROM evidence_chunks;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (EvidenceIntegrity.Hash(reader.GetString(1)) != reader.GetString(2)) bad.Add(reader.GetInt64(0));
        }
        return bad;
    }
}