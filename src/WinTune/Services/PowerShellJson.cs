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

    public static QueryResult<T> Ok(IReadOnlyList<T> items) => new(QueryOutputStatus.Ok, items, null);
    public static QueryResult<T> Empty() => new(QueryOutputStatus.Empty, [], null);
    public static QueryResult<T> Malformed(string detail) => new(QueryOutputStatus.Malformed, [], detail);
    public static QueryResult<T> Failed(string detail) => new(QueryOutputStatus.Failed, [], detail);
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
/// It also documents a live hazard. Windows PowerShell 5.1's <c>ConvertTo-Json</c> emits malformed JSON on
/// larger payloads, dropping the backslashes that escape quotes inside strings. A query returning a few dozen
/// rows is fine; one returning a few hundred rows of free text can silently produce output that does not parse.
/// Large enumerations should use <see cref="PowerShellTable"/> instead, which has no escaping to get wrong.
/// This type makes the failure loud when one slips through, rather than letting it read as an empty result.
/// </para>
/// </remarks>
public static class PowerShellJson
{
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

        if (!result.Success) return QueryResult<T>.Failed(result.StandardError.Trim());
        if (string.IsNullOrWhiteSpace(result.StandardOutput)) return QueryResult<T>.Empty();

        try
        {
            using var document = JsonDocument.Parse(result.StandardOutput);
            var root = document.RootElement;
            var items = new List<T>();
            switch (root.ValueKind)
            {
                case JsonValueKind.Array:
                    foreach (var element in root.EnumerateArray())
                    {
                        if (map(element) is { } value && isValid(value)) items.Add(value);
                    }
                    break;
                case JsonValueKind.Object:
                    if (map(root) is { } single && isValid(single)) items.Add(single);
                    break;
                default:
                    return QueryResult<T>.Malformed($"Expected an object or an array from {queryName}.");
            }
            return QueryResult<T>.Ok(items);
        }
        catch (JsonException ex)
        {
            // Deliberately loud. Windows PowerShell 5.1 produces malformed JSON for large payloads, so this is a
            // reachable failure and not a hypothetical one.
            return QueryResult<T>.Malformed(ex.Message);
        }
    }
}
