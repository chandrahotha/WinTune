using System.Text;

namespace WinTune.Infrastructure;

/// <summary>
/// A delimiter-separated record format for PowerShell queries, used instead of <c>ConvertTo-Json</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this format exists.</b> A JSON serializer has to get escaping right for every field of every row,
/// at any payload size, for the parse to succeed at all — one malformed string anywhere means the whole
/// inventory parses to nothing. A scheduled-task inventory is exactly the shape that stresses that
/// guarantee: tens of kilobytes of free text, with quotes, tabs, newlines and non-ASCII characters in
/// descriptions as the normal case rather than the edge case.
/// </para>
/// <para>
/// This format removes the question entirely. Every field is Base64-encoded by PowerShell, so
/// the wire text is pure ASCII containing no delimiter, no quote and no newline regardless of what the source
/// string held. There is no escaping to get wrong at any size, which is a robustness property of the format
/// rather than a workaround for a reproducible encoder defect.
/// </para>
/// <para>
/// An earlier version of these remarks asserted that Windows PowerShell 5.1's <c>ConvertTo-Json</c> drops
/// escape backslashes on large payloads. That claim was tested directly and could not be reproduced (see the
/// withdrawn claim CLM-001 in BUGVILLA.md). It is recorded here because a documented phantom defect is worse
/// than no note: it justifies permanent workarounds nobody can test, and it trains readers to discount the
/// comments around the code where real defects hide.
/// </para>
/// <para>
/// The cost is roughly a third more characters. That is a fair price for a query that returns the same answer
/// every time it is run.
/// </para>
/// </remarks>
internal static class PowerShellTable
{
    /// <summary>The record separator. Never produced by Base64 output.</summary>
    internal const char FieldSeparator = '\t';

    internal const char RecordSeparator = '\n';

    /// <summary>
    /// Builds the PowerShell expression for one projected field.
    /// </summary>
    /// <remarks>
    /// A null or empty value becomes an empty field rather than the Base64 of nothing, so an absent value and an
    /// empty string stay distinguishable, which is all the queries need.
    /// </remarks>
    internal static string FieldExpression(string valueExpression) =>
        $"[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]({valueExpression})))";

    /// <summary>
    /// Decodes one field. Returns null for an absent field and an empty string for an empty value, and never
    /// throws: a field that is not valid Base64 is a query that changed shape, and losing that field is better
    /// than failing the whole inventory.
    /// </summary>
    internal static string? Decode(string? field)
    {
        if (field is null) return null;
        if (field.Length == 0) return string.Empty;
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(field));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Decodes an integer field, or returns null when absent or unparseable.</summary>
    internal static int? DecodeInt(string? field)
    {
        var text = Decode(field);
        return int.TryParse(text, out var value) ? value : null;
    }

    /// <summary>
    /// Splits encoded output into rows of decoded fields.
    /// </summary>
    /// <remarks>
    /// Carriage returns are stripped because PowerShell on Windows terminates lines with CRLF and the record
    /// separator is LF; leaving the CR inside the final Base64 field would corrupt the last column of every row.
    /// </remarks>
    internal static IEnumerable<string[]> ParseRows(string? encodedOutput)
    {
        if (string.IsNullOrWhiteSpace(encodedOutput)) yield break;
        foreach (var line in encodedOutput.Split(RecordSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var row = line.TrimEnd('\r');
            if (row.Length == 0) continue;
            yield return row.Split(FieldSeparator);
        }
    }

    /// <summary>Reads one field from a decoded row, or null when the row is short.</summary>
    internal static string? FieldAt(string[] row, int index) =>
        index >= 0 && index < row.Length ? row[index] : null;
}
