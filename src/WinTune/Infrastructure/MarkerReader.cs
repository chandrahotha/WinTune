namespace WinTune.Infrastructure;

/// <summary>
/// Reads the <c>WINKKIT-*-EXIT=&lt;value&gt;</c> markers that WinTune's batched elevated scripts emit.
/// </summary>
/// <remarks>
/// Windows offers no way to batch UAC approvals, so several commands that each used to be their own
/// elevated process now run inside one elevated PowerShell session. That keeps an operation at a single
/// administrator approval, but it also means the individual results have to be recovered from the
/// combined output instead of from one process exit code per command.
/// </remarks>
internal static class MarkerReader
{
    /// <summary>Prefix shared by every marker so a marker line is recognisable at a glance in a log.</summary>
    internal const string Prefix = "WINKKIT-";

    /// <summary>Returns the integer that follows <paramref name="marker"/>, or -1 when it is absent or unparsable.</summary>
    internal static int ReadInt(string output, string marker)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(marker, StringComparison.Ordinal)) continue;
            if (int.TryParse(line[marker.Length..], out var value)) return value;
        }
        return -1;
    }

    /// <summary>Returns the 64-bit integer that follows <paramref name="marker"/>, or -1 when it is absent or unparsable.</summary>
    internal static long ReadLong(string output, string marker)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(marker, StringComparison.Ordinal)) continue;
            if (long.TryParse(line[marker.Length..], out var value)) return value;
        }
        return -1;
    }

    /// <summary>Returns every trimmed line that starts with <paramref name="marker"/>, or an empty list.</summary>
    internal static IReadOnlyList<string> ReadLines(string output, string marker) =>
        output.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith(marker, StringComparison.Ordinal))
            .ToArray();
}
