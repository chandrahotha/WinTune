using System.Text.Json;
using WinTune.Infrastructure;

namespace WinTune.Services;

/// <summary>One service row as reported by a <c>Get-Service</c> status query.</summary>
internal sealed record ServiceStatusRow(string Name, string Status, string DisplayName, string StartType);

/// <summary>
/// The single reader for <c>Get-Service</c> status queries, shared by every service that re-reads service
/// state to diagnose or verify it.
/// </summary>
/// <remarks>
/// <para>
/// Four services once carried their own copy of this query and their own parser for its output. Each copy
/// drifted: one mapped numeric enum statuses, the others assumed strings; one swallowed a parse failure
/// silently; none distinguished "no rows" from "could not read the rows". A verification that cannot tell
/// those apart reports a repair as failed on an empty result and as successful on a broken one, which is
/// wrong in both directions.
/// </para>
/// <para>
/// The query projects <c>Status</c> and <c>StartType</c> through <c>.ToString()</c> because
/// <c>ConvertTo-Json</c> serializes a bare .NET enum as a number. The parser still accepts the numeric form,
/// since an older script shape or a different PowerShell version can emit it, and a status that arrives as
/// <c>4</c> means <c>Running</c> regardless of how it was asked for.
/// </para>
/// </remarks>
internal static class ServiceStatusQuery
{
    /// <summary>Builds the script that projects the fields <see cref="Parse"/> reads.</summary>
    internal static string Script(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var list = string.Join(",", names.Select(n => $"'{n}'"));
        return "Get-Service -Name " + list + " -ErrorAction SilentlyContinue " +
            "| Select-Object Name,DisplayName,@{N='Status';E={$_.Status.ToString()}},@{N='StartType';E={$_.StartType.ToString()}} | ConvertTo-Json -Compress";
    }

    /// <summary>Parses the query output, distinguishing empty from malformed from readable.</summary>
    internal static QueryResult<ServiceStatusRow> Parse(string? json) =>
        PowerShellJson.Read(json, MapRow, "service status query");

    /// <summary>Runs the query and parses the result through the careful reader.</summary>
    internal static async Task<QueryResult<ServiceStatusRow>> RunAsync(
        PowerShellRunner ps,
        IReadOnlyList<string> names,
        CancellationToken ct,
        TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(ps);
        var result = await ps.RunAsync(Script(names), false, ct, timeout);
        return PowerShellJson.Read(result, MapRow, _ => true, "service status query");
    }

    private static ServiceStatusRow? MapRow(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;

        var name = Str(element, "Name");
        if (name.Length == 0) return null;

        return new ServiceStatusRow(name, StatusOf(element), Str(element, "DisplayName"), StartModeOf(element));
    }

    /// <summary>
    /// Reads the status as text or as the numeric enum form <c>ConvertTo-Json</c> emits when the script
    /// forgets to stringify it.
    /// </summary>
    private static string StatusOf(JsonElement element)
    {
        if (!TryProperty(element, "Status", out var status) && !TryProperty(element, "State", out status)) return string.Empty;
        return status.ValueKind switch
        {
            JsonValueKind.String => status.GetString() ?? string.Empty,
            JsonValueKind.Number when status.TryGetInt32(out var code) => code switch
            {
                1 => "Stopped",
                2 => "StartPending",
                3 => "StopPending",
                4 => "Running",
                5 => "ContinuePending",
                6 => "PausePending",
                7 => "Paused",
                _ => "Unknown"
            },
            _ => string.Empty
        };
    }

    /// <summary>Reads the start mode, accepting either projection name older scripts used.</summary>
    private static string StartModeOf(JsonElement element) =>
        TryProperty(element, "StartType", out var startType) && startType.ValueKind == JsonValueKind.String
            ? startType.GetString() ?? string.Empty
            : Str(element, "StartMode");

    private static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value)) return true;
        value = default;
        return false;
    }

    private static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
