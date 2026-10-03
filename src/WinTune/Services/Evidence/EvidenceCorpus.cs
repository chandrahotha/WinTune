using System.Reflection;

namespace WinTune.Services;

/// <summary>
/// Builds the evidence corpus from the documentation compiled into this build.
/// </summary>
/// <remarks>
/// The corpus is deliberately not configurable. A user-supplied document folder would be the obvious way to let
/// someone add their own notes, and it would also be the obvious way to inject text that the product then quotes
/// back as though the product had written it. Import exists, and it is recorded as
/// <see cref="EvidenceTrust.Untrusted"/> - but it is not what the product treats as its own voice.
/// </remarks>
public static class EvidenceCorpus
{
    private const string ResourcePrefix = "WinTune.Evidence.";

    /// <summary>The documentation this build ships as first-party evidence.</summary>
    public static IReadOnlyList<string> ResourceNames { get; } =
        typeof(EvidenceCorpus).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(n => n[ResourcePrefix.Length..])
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    /// <summary>The build version, recorded as the corpus version.</summary>
    public static string CorpusVersion =>
        typeof(EvidenceCorpus).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(EvidenceCorpus).Assembly.GetName().Version?.ToString()
        ?? "0.0.0";

    /// <summary>
    /// Ingests the embedded documentation, skipping any document already stored at the same hash.
    /// </summary>
    /// <remarks>
    /// Idempotent and cheap on the second run: the hash of the embedded text is compared against the hash
    /// recorded when it was last ingested, so an unchanged build does no writing and produces no duplicate rows.
    /// A changed build replaces the document rather than adding a second version, because a corpus holding both
    /// would eventually cite the superseded text for something the current text denies.
    /// </remarks>
    public static EvidenceBootstrapReport Bootstrap(EvidenceService evidence)
    {
        int ingested = 0, unchanged = 0, missing = 0;

        foreach (var name in ResourceNames)
        {
            var text = Read(name);
            if (text is null)
            {
                // A resource the assembly advertises but cannot read is a packaging fault, not something to paper
                // over with an empty document: an empty document would look like a corpus entry that says nothing.
                missing++;
                continue;
            }

            if (evidence.IsCurrent($"docs/{name}", text)) unchanged++;
            else
            {
                evidence.Ingest($"docs/{name}", CorpusVersion, text, EvidenceTrust.FirstParty);
                ingested++;
            }
        }

        return new EvidenceBootstrapReport(ingested, unchanged, missing, evidence.DocumentCount(), evidence.CorpusSize());
    }

    private static string? Read(string name)
    {
        using var stream = typeof(EvidenceCorpus).Assembly
            .GetManifestResourceStream(ResourcePrefix + name);

        if (stream is null) return null;

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>What <see cref="EvidenceCorpus.Bootstrap"/> actually did.</summary>
/// <param name="Ingested">Documents written or replaced.</param>
/// <param name="Unchanged">Documents already stored at this hash, so left alone.</param>
/// <param name="Missing">Resources the assembly listed but could not read.</param>
/// <param name="Documents">Documents now in the corpus, including any imported separately.</param>
/// <param name="Chunks">Passages now in the corpus.</param>
public sealed record EvidenceBootstrapReport(
    int Ingested,
    int Unchanged,
    int Missing,
    int Documents,
    int Chunks)
{
    /// <summary>
    /// True when the corpus is not fully usable. Surfaced rather than swallowed: a build whose own
    /// documentation failed to load has an evidence engine that will answer UNKNOWN about itself, and that is
    /// worth knowing about.
    /// </summary>
    public bool IsComplete => Missing == 0;
}