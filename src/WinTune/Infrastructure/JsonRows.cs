using System.Text.Json;

namespace WinTune.Infrastructure;

/// <summary>
/// The single supported way to read rows out of a JSON document produced by a PowerShell query.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this type exists.</b> A <see cref="JsonElement"/> is a view into the <see cref="JsonDocument"/> that
/// produced it, not an independent value. The obvious shape — materialise the elements, return them, read them
/// afterwards — hands back views that throw <see cref="ObjectDisposedException"/> on first access, because the
/// <c>using</c> that owns the document has already closed.
/// </para>
/// <para>
/// That defect appeared three times in this codebase during development, each time in a different service, and
/// each time it looked like a correct implementation at the call site. It is therefore removed as an option
/// rather than left as something to remember: there is one entry point, it takes a callback, and the callback
/// runs inside the document's lifetime, so there is no way to escape it by accident.
/// </para>
/// <para>
/// The single-object case matters too. <c>ConvertTo-Json</c> emits a bare object rather than a one-element array
/// when a query returns exactly one row, so a reader that assumes an array silently reports an empty result on a
/// machine that has one of something.
/// </para>
/// </remarks>
internal static class JsonRows
{
    /// <summary>
    /// Invokes <paramref name="read"/> once per row. Never throws for malformed JSON; a query that returned
    /// something unreadable produces no rows, which the caller should distinguish from an empty result.
    /// </summary>
    internal static void ForEachRow(string? json, Action<JsonElement> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            switch (root.ValueKind)
            {
                case JsonValueKind.Array:
                    foreach (var element in root.EnumerateArray()) read(element);
                    break;
                case JsonValueKind.Object:
                    read(root);
                    break;
                default:
                    break;
            }
        }
        catch (JsonException)
        {
            // No rows. Whether that means "nothing matched" or "could not read the output" is the caller's
            // judgement to make, so this helper does not guess on its behalf.
        }
    }

    /// <summary>Reads a string property, or an empty string when absent or not a string.</summary>
    internal static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    /// <summary>Reads a nullable string property.</summary>
    internal static string? NullableStr(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Reads a double property, or null when absent.</summary>
    internal static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var parsed)
            ? parsed
            : null;

    /// <summary>Reads a boolean property expressed as 0 or 1, or null when absent.</summary>
    internal static bool? Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var parsed)
            ? parsed != 0
            : null;
}