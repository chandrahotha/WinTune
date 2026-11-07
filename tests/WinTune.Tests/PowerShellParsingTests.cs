using System.Text.Json;
using System.Text.RegularExpressions;
using WinTune.Infrastructure;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// A static guard over how services read PowerShell output.
/// </summary>
/// <remarks>
/// <para>
/// This exists because of a correction, not a confirmed defect. An earlier note in this repository claimed
/// Windows PowerShell 5.1 <c>ConvertTo-Json</c> drops escapes on large payloads. That could not be reproduced on
/// this machine: arrays to 20,000 items (1.9 MB of JSON) and single strings to 60 KB all round-tripped intact.
/// The claim has been withdrawn rather than left standing, because a documented phantom bug is worse than no
/// note - it justifies permanent workarounds nobody can test.
/// </para>
/// <para>
/// The real risk is not a known PowerShell bug. It is that scripts across the services embed ConvertTo-Json, and
/// a future edit to any of them can produce output that no longer parses - with no test noticing until a user's
/// diagnostic silently returns nothing. A bare <c>JsonSerializer.Deserialize</c> on malformed output throws, and
/// on valid-but-empty output returns null, and those two are indistinguishable at most call sites. So the rule
/// enforced here is: anything parsed from PowerShell goes through a reader that separates malformed from empty.
/// </para>
/// </remarks>
public sealed partial class PowerShellParsingTests
{
    private static string SourceDirectory { get; } = FindSourceDirectory();

    private static string FindSourceDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src", "WinTune")))
        {
            directory = directory.Parent;
        }
        return directory is null ? string.Empty : Path.Combine(directory.FullName, "src", "WinTune");
    }

    private static IReadOnlyList<string> ServiceFiles() =>
        Directory.Exists(SourceDirectory)
            ? Directory.GetFiles(SourceDirectory, "*.cs", SearchOption.AllDirectories)
            : [];

    /// <summary>Files that read PowerShell output and therefore need the careful reader.</summary>
    private static IEnumerable<string> FilesThatParsePowerShellOutput() =>
        ServiceFiles().Where(f =>
            File.ReadAllText(f).Contains("ConvertTo-Json", StringComparison.Ordinal) &&
            File.ReadAllText(f).Contains("JsonSerializer.Deserialize", StringComparison.Ordinal));

    // --- The guard ----------------------------------------------------------

    [Fact]
    public void NoServiceDeserialisesPowerShellOutputDirectly()
    {
        // The precise anti-pattern: taking a process's stdout straight into a deserialiser. On malformed output
        // that throws; on legitimately empty output it returns null; and at most call sites the two are
        // indistinguishable, so a broken script reports as "nothing found" - which reads as a healthy machine.
        //
        // A coarser version of this check ("any service mentioning ConvertTo-Json must also use the careful
        // reader") was tried first and flagged BenchmarkService, a false positive: it deserialises its own
        // snapshot files, not stdout. Precision matters more than coverage for a guard people are meant to obey
        // rather than negotiate with.
        var offenders = ServiceFiles()
            .SelectMany(f => File.ReadLines(f).Select(line => (File: Path.GetFileName(f), Text: line)))
            .Where(x => RawProcessDeserialise().IsMatch(x.Text))
            .Select(x => $"{x.File}: {x.Text.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "these deserialise process output directly instead of via PowerShellJson.Read or JsonRows: "
            + string.Join(" | ", offenders));
    }

    /// <summary>
    /// Services known to parse a ConvertTo-Json script without the careful reader.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The migration BUG-012 recorded is complete: every service that runs a ConvertTo-Json script now reads
    /// its output through <c>PowerShellJson</c>, <c>JsonRows</c> or <c>PowerShellTable</c>. Thirteen services
    /// once parsed that output by hand, in thirteen different ways, none of which could tell a broken script
    /// from an empty result - the exact shape of BUG-001, where a healthy machine was reported as unreadable,
    /// and of BUG-021, where a healthy machine was reported as a query failure.
    /// </para>
    /// <para>
    /// The list is kept, empty, rather than deleted: a new service that hand-rolls its own PowerShell-JSON
    /// parsing fails this test on its first build, and the fix is to use the reader rather than to add a name
    /// here.
    /// </para>
    /// </remarks>
    private static readonly string[] KnownUnmigrated = [];

    [Fact]
    public void EveryServiceThatRunsAConvertToJsonScriptUsesACarefulReaderOrIsOnTheKnownList()
    {
        var offenders = ServiceFiles()
            .Where(f =>
            {
                var text = File.ReadAllText(f);
                if (!text.Contains("ConvertTo-Json", StringComparison.Ordinal)) return false;
                if (!text.Contains("RunAsync", StringComparison.Ordinal)) return false;

                return !text.Contains("PowerShellJson.Read", StringComparison.Ordinal)
                    && !text.Contains("PowerShellJson.Objects", StringComparison.Ordinal)
                    && !text.Contains("JsonRows.ForEachRow", StringComparison.Ordinal)
                    && !text.Contains("PowerShellTable.", StringComparison.Ordinal);
            })
            .Select(f => Path.GetFileName(f))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(KnownUnmigrated, offenders);
    }

    [Fact]
    public void TheKnownListOnlyEverShrinks()
    {
        // Named so the remaining debt is countable rather than indefinite. The migration is complete and the
        // list is pinned empty, so any new hand-rolled parser shows up here as well as in the test above.
        Assert.Empty(KnownUnmigrated);
        Assert.Empty(KnownUnmigrated.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    [Fact]
    public void NoServiceIsAllowedToSwallowAJsonParseFailureSilently()
    {
        // A catch that returns an empty list with no log turns a broken script into a diagnostic that reports
        // "nothing found", which reads as a healthy machine.
        var offenders = ServiceFiles()
            .Where(f => File.ReadAllText(f).Contains("ConvertTo-Json", StringComparison.Ordinal))
            .Where(f => SilentSwallow().IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetFileName(f))
            .ToList();

        Assert.True(offenders.Count == 0,
            "these services catch a JSON failure without logging it: " + string.Join(", ", offenders));
    }
    // --- The reader itself --------------------------------------------------

    [Fact]
    public void MalformedOutputIsDistinguishedFromEmptyOutput()
    {
        // The whole reason PowerShellJson exists. "The script failed" and "there is nothing to report" lead to
        // opposite advice, and collapsing them is how a fault gets reported as a healthy machine.
        var malformed = Read("{ this is not json");
        var empty = Read("");

        Assert.Equal(QueryOutputStatus.Malformed, malformed.Status);
        Assert.Equal(QueryOutputStatus.Empty, empty.Status);
        Assert.Empty(malformed.Items);
        Assert.Empty(empty.Items);
    }

    [Fact]
    public void ValidEmptyJsonIsNotReportedAsMalformed()
    {
        // An empty array is a legitimate answer meaning "nothing found".
        var parsed = Read("[]");

        Assert.Equal(QueryOutputStatus.Ok, parsed.Status);
        Assert.Empty(parsed.Items);
    }

    [Fact]
    public void WellFormedOutputIsParsedIntoRows()
    {
        var parsed = Read("""[{"n":1},{"n":2}]""");

        Assert.Equal(QueryOutputStatus.Ok, parsed.Status);
        Assert.Equal(2, parsed.Items.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ this is not json")]
    [InlineData("[{\"a\":1},")]
    public void RubbishInputNeverThrows(string input)
    {
        // Robustness is mostly the absence of exceptions on hostile input.
        var exception = Record.Exception(() => Read(input));
        Assert.Null(exception);
    }

    /// <summary>Reads a row of <c>{ "n": number }</c> through the careful reader.</summary>
    private static QueryResult<int?> Read(string stdout) =>
        PowerShellJson.Read<int?>(
            new ProcessResult(0, stdout, "", TimeSpan.Zero),
            row => row.TryGetProperty("n", out var n) && n.TryGetInt32(out var value) ? value : null,
            _ => true,
            "test");

    [GeneratedRegex(@"Deserialize<[^>]+>\(\s*\w*\.?Std(ardOutput|err)", RegexOptions.IgnoreCase)]
    private static partial Regex RawProcessDeserialise();

    [GeneratedRegex(@"catch\s*\([^)]*JsonException[^)]*\)\s*\{\s*(return\s+(\[\]|new\s+List|Array\.Empty)[^;]*;)?\s*\}",
        RegexOptions.Singleline)]
    private static partial Regex SilentSwallow();

    // --- The prune guard -----------------------------------------------------

    [Fact]
    public void NoReportPruneDeletesByExtensionAlone()
    {
        // The Critical defect this audit found: the reports directory became user-selectable, and the prune
        // deleted everything with a .json/.html/.txt/.log extension. Pointing the setting at a folder that
        // already held a user's own notes erased them on the next report save.
        //
        // Deleting by name family, not by extension, is the rule: a foreign file in a WinTune folder is the
        // user's business, and the prune only reclaims what WinTune itself wrote.
        var offenders = ServiceFiles()
            .SelectMany(f => File.ReadLines(f).Select(line => (File: Path.GetFileName(f), Text: line)))
            .Where(x => ExtensionOnlyPrune().IsMatch(x.Text))
            .Select(x => $"{x.File}: {x.Text.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "these prune by file extension, which deletes a user's own files from a directory they chose: "
            + string.Join(" | ", offenders));
    }

    [GeneratedRegex(@"File\.Delete\(\s*\w+\s*\)[^;\n]*;[^;\n]*;\s*if\s*\(\s*ext\s+is", RegexOptions.Singleline)]
    private static partial Regex ExtensionOnlyPrune();
}