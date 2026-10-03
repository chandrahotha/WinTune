using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinTune.Infrastructure;

/// <summary>Why a read did or did not produce a value.</summary>
/// <remarks>
/// The distinction matters more than it looks. "No policy" and "the policy could not be read" lead to opposite
/// behaviour in a safety control: the first permits, the second must refuse. Collapsing them into null is how a
/// corrupt file quietly disables a safeguard.
/// </remarks>
public enum StoreStatus
{
    /// <summary>The file was read and understood.</summary>
    Ok,

    /// <summary>No file exists. For a policy this means defaults, which is not the same as unreadable.</summary>
    Missing,

    /// <summary>The file exists but could not be parsed.</summary>
    Corrupt,

    /// <summary>
    /// The file was written by a newer build and this one cannot know what it means.
    /// </summary>
    /// <remarks>
    /// Treated as unreadable rather than ignored. Silently discarding a file a newer version wrote would let a
    /// downgrade silently erase a trust store or an approval policy, which is a security regression rather than
    /// an inconvenience.
    /// </remarks>
    UnsupportedSchema
}

/// <summary>The outcome of a read, carrying the reason when there is no value.</summary>
public sealed record StoreResult<T>(StoreStatus Status, T? Value, string? Detail, bool ReadFailed)
{
    public bool HasValue => Status == StoreStatus.Ok && Value is not null;

    /// <summary>True only when the file is genuinely absent, so defaults are a defensible answer.</summary>
    public bool IsMissing => Status == StoreStatus.Missing;

    public string Describe(string path) => Status switch
    {
        StoreStatus.Ok => "read",
        StoreStatus.Missing => $"not present ({path})",
        StoreStatus.Corrupt => $"corrupt ({Detail})",
        StoreStatus.UnsupportedSchema => $"written by a newer version ({Detail})",
        _ => "unknown"
    };
}

/// <summary>
/// Versioned, atomic JSON persistence.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> Roughly thirty places in this product write JSON with a bare
/// <c>File.WriteAllText</c>. That is three problems at once: a write interrupted by a crash or a full disk leaves a
/// truncated file that then reads as corrupt forever; nothing records which schema wrote the file, so a future
/// change cannot tell an old file from a new one; and every service re-implements "missing versus unreadable" with
/// a slightly different answer.
/// </para>
/// <para>
/// <b>Atomic writes.</b> Content is written to a temporary file in the same directory and then moved into place, so
/// a reader sees either the old file or the new one and never a half-written mixture. Where the destination
/// already exists, <see cref="File.Replace(string, string, string?)"/> is used, which is a single filesystem
/// operation.
/// </para>
/// <para>
/// <b>Versioning.</b> Files are wrapped in a small envelope carrying a schema version, the kind of data, and when
/// it was written. Files written before this existed are still read - they are treated as version 1 - so an upgrade
/// never loses a user's trust store or policy because of a shape change.
/// </para>
/// </remarks>
public static class JsonStore
{
    /// <summary>The schema version this build writes and fully understands.</summary>
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Enums are written as their names. Several of these files are meant to be readable and hand-editable -
        // an approval policy above all - and a file full of bare integers is neither legible nor safe to edit: it
        // silently changes meaning if the enum is ever reordered. It also means an existing policy written with
        // names keeps working.
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>The wrapper written around every persisted document.</summary>
    internal sealed record Envelope<T>(
        [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("writtenUtc")] DateTimeOffset WrittenUtc,
        [property: JsonPropertyName("payload")] T Payload);

    /// <summary>
    /// Reads a document, distinguishing absent, corrupt and newer-than-understood.
    /// </summary>
    /// <param name="path">Absolute path to the file.</param>
    /// <param name="kind">Expected kind, used only for diagnostics.</param>
    public static StoreResult<T> Read<T>(string path, string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string text;
        try
        {
            if (!File.Exists(path)) return new StoreResult<T>(StoreStatus.Missing, default, null, false);
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new StoreResult<T>(StoreStatus.Corrupt, default, ex.Message, true);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return new StoreResult<T>(StoreStatus.Corrupt, default, "the file is empty", true);
        }

        try
        {
            using var probe = JsonDocument.Parse(text);

            // Legacy shape: the payload was written directly with no envelope. Accepted rather than refused, so
            // an upgrade does not strand a file written by an earlier build.
            if (probe.RootElement.ValueKind != JsonValueKind.Object
                || !probe.RootElement.TryGetProperty("schemaVersion", out var versionElement))
            {
                var bare = JsonSerializer.Deserialize<T>(text, Options);
                return bare is null
                    ? new StoreResult<T>(StoreStatus.Corrupt, default, "the file holds no recognisable document", true)
                    : new StoreResult<T>(StoreStatus.Ok, bare, null, false);
            }

            var version = versionElement.GetInt32();
            if (version > CurrentSchemaVersion)
            {
                return new StoreResult<T>(StoreStatus.UnsupportedSchema, default,
                    $"schema version {version}, this build understands {CurrentSchemaVersion}", true);
            }

            var envelope = JsonSerializer.Deserialize<Envelope<T>>(text, Options);
            return envelope is null
                ? new StoreResult<T>(StoreStatus.Corrupt, default, "the envelope could not be read", true)
                : new StoreResult<T>(StoreStatus.Ok, envelope.Payload, null, false);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return new StoreResult<T>(StoreStatus.Corrupt, default, ex.Message, true);
        }
    }

    /// <summary>
    /// Writes a document atomically.
    /// </summary>
    /// <remarks>
    /// The temporary file lives in the same directory as the destination so the final move is a rename within one
    /// volume, which is the only way it can be atomic on Windows. A leftover temporary file from a previous crash
    /// is removed rather than accumulated.
    /// </remarks>
    public static void Write<T>(string path, T value, string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(value);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var envelope = new Envelope<T>(CurrentSchemaVersion, kind, DateTimeOffset.UtcNow, value);
        var json = JsonSerializer.Serialize(envelope, Options);
        var temporary = path + ".tmp";

        File.WriteAllText(temporary, json);

        try
        {
            if (File.Exists(path))
            {
                // Replaces the destination in one operation, and takes a backup copy so a failure part-way through
                // leaves the previous version recoverable rather than absent.
                File.Replace(temporary, path, path + ".bak", ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporary, path);
            }
        }
        catch (IOException) when (!File.Exists(path))
        {
            // Replace fails on some filesystems when the destination has gone in between. A plain move is still
            // atomic within the volume, so it is an acceptable second attempt rather than a lost write.
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            TryDeleteTemporary(temporary);
        }
    }

    private static void TryDeleteTemporary(string temporary)
    {
        try
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A stray temporary file is untidy, not harmful. Failing the write here would be worse than leaving it.
        }
    }

    /// <summary>Removes the backup left by the last write, if any. Called after a write has been confirmed good.</summary>
    public static void ClearBackup(string path)
    {
        try
        {
            var backup = path + ".bak";
            if (File.Exists(backup)) File.Delete(backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Reads a list, tolerating the several shapes a list gets written in.</summary>
    /// <remarks>
    /// <para>
    /// The payload's actual shape decides how it is read, rather than attempting a single object first. That
    /// earlier attempt was a real bug: an envelope whose payload is an <em>array</em> also deserialises
    /// successfully as one object, silently producing a single entry whose every field is null. A trust store read
    /// that way reported one publisher with no name, and every genuine publisher was refused.
    /// </para>
    /// <para>
    /// A file holding one object rather than an array is still accepted, because a list of one serialised directly
    /// is a shape a hand-edited or early-version file can have, and refusing it would make a user's single saved
    /// template disappear.
    /// </para>
    /// </remarks>
    public static StoreResult<List<T>> ReadList<T>(string path, string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string text;
        try
        {
            if (!File.Exists(path)) return new StoreResult<List<T>>(StoreStatus.Missing, [], null, false);
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new StoreResult<List<T>>(StoreStatus.Corrupt, [], ex.Message, true);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return new StoreResult<List<T>>(StoreStatus.Corrupt, [], "the file is empty", true);
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;

            // TryGetProperty throws on a non-object element rather than returning false, so the kind is
            // checked first. A bare array is a legitimate shape here and was crashing the read.
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var versionElement))
            {
                // No envelope: either a bare array or a bare single object.
                return ReadArrayOrSingle<T>(root);
            }

            var version = versionElement.GetInt32();
            if (version > CurrentSchemaVersion)
            {
                return new StoreResult<List<T>>(StoreStatus.UnsupportedSchema, [],
                    $"schema version {version}, this build understands {CurrentSchemaVersion}", true);
            }

            if (!root.TryGetProperty("payload", out var payload))
            {
                return new StoreResult<List<T>>(StoreStatus.Corrupt, [], "the envelope carries no payload", true);
            }

            return ReadArrayOrSingle<T>(payload);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return new StoreResult<List<T>>(StoreStatus.Corrupt, [], ex.Message, true);
        }
    }

    /// <summary>
    /// Reads a payload that may legitimately be either an array or a single object.
    /// </summary>
    /// <remarks>
    /// The check is on <see cref="JsonValueKind"/>, not on a trial deserialisation. An array also deserialises
    /// "successfully" as one object, yielding an entry with every field null - which is exactly the silent
    /// corruption this replaces.
    /// </remarks>
    private static StoreResult<List<T>> ReadArrayOrSingle<T>(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            var list = element.Deserialize<List<T>>(Options);
            return list is null
                ? new StoreResult<List<T>>(StoreStatus.Corrupt, [], "the list could not be read", true)
                : new StoreResult<List<T>>(StoreStatus.Ok, list, null, false);
        }

        var one = element.Deserialize<T>(Options);
        return one is null
            ? new StoreResult<List<T>>(StoreStatus.Corrupt, [], "the document could not be read", true)
            : new StoreResult<List<T>>(StoreStatus.Ok, [one], null, false);
    }

    public static void WriteList<T>(string path, IEnumerable<T> items, string kind) =>
        Write(path, items?.ToList() ?? [], kind);

    /// <summary>Serializer options used for persisted documents, exposed so services write compatible shapes.</summary>
    public static JsonSerializerOptions DocumentOptions => Options;
}