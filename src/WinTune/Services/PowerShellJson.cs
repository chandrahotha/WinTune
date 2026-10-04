using System.Text.Json;
using WinTune.Infrastructure;

namespace WinTune.Services;

/// <summary>Why a PowerShell query's output could not be turned into data.</summary>
public enum QueryOutputStatus
{
    /// <summary>The output was understood.</summary>
    Ok = 0,

    /// <summary>The process succeeded and produced no output at all.</summary>
    Empty,

    /// <summary>The process succeeded but the output was not the shape we asked for.</summary>
    Malformed,

    /// <summary>The process itself failed.</summary>
    Failed
}

/// <summary>The outcome of a PowerShell query, with the reason when there is nothing to show.</summary>
/// <typeparam name="T">The parsed type.</typeparam>
public readonly record struct QueryResult<T>(QueryOutputStatus Status, IReadOnlyList<T> Items, string? Detail)
{
    public bool HasItems => Items.Count > 0;

    /// <summary>
    /// A sentence saying what happened, for a finding.
    /// </summary>
    /// <remarks>
    /// "Malformed" and "empty" are different diagnoses with different remedies, and a diagnostic that reports
    /// them identically leaves the user chasing a problem that is not there. A query whose output could not be
    /// parsed is an environment fault in WinTune or in the host, not evidence about the machine.
    /// </remarks>
    public string? Explanation => Status switch
    {
        QueryOutputStatus.Malformed =>
            "The query returned output WinTune could not parse, so nothing is known from this source. This is a fault in the query or the host, not a finding about the machine.",
        QueryOutputStatus.Failed =>
            "The query did not complete, so nothing is known from this source.",
        _ => null
    };
}

/// <summary>
/// Reads JSON produced by a PowerShell query, keeping track of why it could not be read.
/// </summary>
/// <remarks>
/// <para>
/// This exists because a bare <c>catch (JsonException)</c> that returns an empty list is indistinguishable from
/// a machine that genuinely had no matching events. Those two cases send the user in opposite directions, and
/// only one of them is true.
/// </para>
/// <para>
/// An earlier version of this file claimed Windows PowerShell 5.1's <c>ConvertTo-Json</c> emits malformed JSON on
/// large payloads. That claim was tested directly and could not be reproduced: arrays to 20,000 items - 1.9 MB of
/// JSON - and single strings to 60 KB all round-tripped intact on this machine, with escaping correct throughout.
/// The claim is withdrawn. It is recorded here because a documented phantom defect is worse than no note: it
/// justifies permanent workarounds that nobody can test, and it trains readers to discount the comments in this
/// file.
/// </para>
/// <para>
/// What remains true, and is what this type is for: output can be malformed for ordinary reasons - a changed
/// script, a truncated pipe, a different PowerShell version - and the distinction from empty has to survive that.
/// Large free-text enumerations still use <see cref="PowerShellTable"/> because a fixed-width encoding has no
/// escaping to get wrong at all, which is a robustness choice rather than a workaround for a confirmed bug.
/// </para>
/// </remarks>
public static class PowerShellJson
{
/// <summary>
/// Whether a failed query actually means "nothing found" rather than "something went wrong".
/// </summary>
/// <remarks>
/// <para>
/// Found by the acceptance run: <c>crash-diagnostics</c> and <c>hardware-errors</c> reported
/// <b>"the crash history could not be read"</b> on a machine with no crashes in the window. Reproduced
/// directly: <c>Get-WinEvent -FilterHashtable @{LogName='System'; Id=1001; StartTime=...}</c> returns
/// <b>exit code 1, empty stdout, and no error text</b> when nothing matches. PowerShell writes a suppressed
/// <c>NoMatchingEventsFound</c> error record, and <c>-ErrorAction SilentlyContinue</c> discards it, so the only
/// remaining evidence is a non-zero exit.
/// </para>
/// <para>
/// That made the most damaging possible inversion available to this product: a healthy machine reported as
/// unreadable, with an error telling the user the query or host is at fault. Real failures still fail, because a
/// genuinely broken cmdlet leaves real text on stderr.
/// </para>
/// </remarks>
public static bool IsNoResults(ProcessResult result)
{
    ArgumentNullException.ThrowIfNull(result);

    if (result.Success) return false;
    if (!string.IsNullOrWhiteSpace(result.StandardOutput)) return false;

    return IsOnlyProgressNoise(result.StandardError);
}

/// <summary>
/// Whether stderr carries nothing but PowerShell's start-up progress chatter.
/// </summary>
/// <remarks>
/// A fresh powershell.exe emits a CLIXML progress stream about "Preparing modules for first use" on every run.
/// Treating that as an error would make every query look broken; treating it as output would be worse.
/// </remarks>
internal static bool IsOnlyProgressNoise(string? stderr)
{
    if (string.IsNullOrWhiteSpace(stderr)) return true;

    foreach (var line in stderr.Split('\n'))
    {
        var text = line.Trim();
        if (text.Length == 0) continue;
        if (text.StartsWith("#< CLIXML", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<Objs", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<Obj ", StringComparison.Ordinal)) continue;
        if (text.StartsWith("</Objs", StringComparison.Ordinal)) continue;
        if (text.StartsWith("</Obj>", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<TNRefId", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<MS>", StringComparison.Ordinal)) continue;
        if (text.StartsWith("</MS>", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<I64", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<PR ", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<T>", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<T ", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<Nil", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<PI>", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<PC>", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<SR>", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<SD>", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<AV>", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<AI>", StringComparison.Ordinal)) continue;
        if (text.StartsWith("<C ", StringComparison.Ordinal)) continue;

        // Anything left is real content, and real content means the query actually failed.
        return false;
    }

    return true;
}


    /// <summary>
    /// Maps each element of a JSON document to <typeparamref name="T"/>, reading every field inside the
    /// document's lifetime.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A <see cref="JsonElement"/> is a view into its document, not a value. Collecting elements and reading
    /// them after the parse has been disposed hands back views that throw on first access, so the mapping
    /// happens here rather than by the caller.
    /// </para>
    /// <para>
    /// Takes the JSON text rather than a <see cref="ProcessResult"/> for the parsers that are asserted without
    /// Windows. Empty and malformed are still distinguished, which is the whole reason this type exists; a
    /// caller that ignores the status is making the mistake this reader was built to prevent, and the
    /// PowerShell-parsing guard names such callers.
    /// </para>
    /// </remarks>
    public static QueryResult<T> Read<T>(string? json, Func<JsonElement, T?> map, string queryName)
    {
        ArgumentNullException.ThrowIfNull(map);

        if (string.IsNullOrWhiteSpace(json)) return new QueryResult<T>(QueryOutputStatus.Empty, [], null);

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var items = new List<T>();
            switch (root.ValueKind)
            {
                case JsonValueKind.Array:
                    foreach (var element in root.EnumerateArray())
                    {
                        if (map(element) is { } value) items.Add(value);
                    }
                    break;
                case JsonValueKind.Object:
                    if (map(root) is { } single) items.Add(single);
                    break;
                default:
                    return new QueryResult<T>(QueryOutputStatus.Malformed, [], $"Expected an object or an array from {queryName}.");
            }
            return new QueryResult<T>(QueryOutputStatus.Ok, items, null);
        }
        catch (JsonException ex)
        {
            // Deliberately loud. Output can be malformed for ordinary reasons - a changed script, a truncated
            // pipe - and swallowing it is how a query fault gets reported as a healthy machine.
            return new QueryResult<T>(QueryOutputStatus.Malformed, [], ex.Message);
        }
    }

    /// <summary>
    /// Maps each element of a JSON result to <typeparamref name="T"/>, reading every field inside the
    /// document's lifetime.
    /// </summary>
    /// <remarks>
    /// A <see cref="JsonElement"/> is a view into its document, not a value. Collecting elements and reading
    /// them after the parse has been disposed hands back views that throw on first access, so the mapping
    /// happens here rather than by the caller.
    /// </remarks>
    public static QueryResult<T> Read<T>(
        ProcessResult result,
        Func<JsonElement, T?> map,
        Func<T, bool> isValid,
        string queryName)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(isValid);

        // "Nothing matched" is not a failure. See IsNoResults for the reproduction.
        if (IsNoResults(result)) return new QueryResult<T>(QueryOutputStatus.Empty, [], null);
        if (!result.Success) return new QueryResult<T>(QueryOutputStatus.Failed, [], result.StandardError.Trim());

        var parsed = Read(result.StandardOutput, map, queryName);
        if (parsed.Status != QueryOutputStatus.Ok || parsed.Items.Count == 0) return parsed;
        return new QueryResult<T>(QueryOutputStatus.Ok, parsed.Items.Where(isValid).ToList(), null);
    }

    private static QueryResult<TItem> Ok<TItem>(IReadOnlyList<TItem> items) => new(QueryOutputStatus.Ok, items, null);

    /// <summary>
    /// Reads a JSON document of flat objects into string-valued dictionaries.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Handles the two things that make hand-rolled PowerShell JSON parsing wrong. First, PowerShell emits a bare
    /// object rather than a one-element array when a query returns exactly one row, so anything assuming an array
    /// silently finds nothing on a machine with one disk, one battery or one suspect port. Second, malformed
    /// output and legitimately empty output are different diagnoses, and this keeps them apart.
    /// </para>
    /// <para>
    /// Values are stringified rather than typed because PowerShell serialises CIM properties inconsistently - the
    /// same property arrives as a number, a string or an array depending on the class. Reading everything as text
    /// and letting the caller decide is the only shape that does not misreport a value it did not expect.
    /// </para>
    /// </remarks>
    public static QueryResult<IReadOnlyDictionary<string, string>> Objects(string? json, string queryName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new QueryResult<IReadOnlyDictionary<string, string>>(QueryOutputStatus.Empty, [], null);
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            // A single row arrives as a bare object, not a one-element array. Assuming an array here is how a
            // machine with exactly one disk, battery or suspect device reports nothing at all.
            var elements = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root];

            var rows = new List<IReadOnlyDictionary<string, string>>();
            foreach (var element in elements)
            {
                if (element.ValueKind != JsonValueKind.Object) continue;

                var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in element.EnumerateObject())
                {
                    properties[property.Name] = property.Value.ValueKind switch
                    {
                        JsonValueKind.String => property.Value.GetString() ?? string.Empty,
                        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
                        JsonValueKind.Array or JsonValueKind.Object => property.Value.GetRawText(),
                        _ => property.Value.ToString()
                    };
                }
                rows.Add(properties);
            }

            return new QueryResult<IReadOnlyDictionary<string, string>>(QueryOutputStatus.Ok, rows, null);
        }
        catch (JsonException ex)
        {
            return new QueryResult<IReadOnlyDictionary<string, string>>(QueryOutputStatus.Malformed, [], $"{queryName}: {ex.Message}");
        }
    }

    private static QueryResult<TItem> Empty<TItem>() => new(QueryOutputStatus.Empty, [], null);
    private static QueryResult<TItem> Malformed<TItem>(string detail) => new(QueryOutputStatus.Malformed, [], detail);
    private static QueryResult<TItem> Failed<TItem>(string detail) => new(QueryOutputStatus.Failed, [], detail);
}