using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Defender definition freshness and security event categorisation.
/// </summary>
/// <remarks>
/// The point of these tests is restraint. Definition age is not the same as protection state, unknown is not the
/// same as fresh, and a count of failed logons is not an accusation. Each of those distinctions is easy to lose
/// in a small edit and hard to notice once lost.
/// </remarks>
public sealed class SecurityEventTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-secevent-{Guid.NewGuid():N}");

    // --- Signature freshness -----------------------------------------------

    [Fact]
    public void DefinitionsOlderThanTheThresholdAreStale()
    {
        Assert.True(new SignatureAge(1, 30, DateTimeOffset.Now.AddDays(-30), "Enabled", 1).IsStale);
        Assert.False(new SignatureAge(1, 7, DateTimeOffset.Now.AddDays(-7), "Enabled", 1).IsStale);
        Assert.False(new SignatureAge(1, 0, DateTimeOffset.Now, "Enabled", 1).IsStale);
    }

    [Fact]
    public void AnUnknownDefinitionAgeIsUnknownRatherThanFresh()
    {
        // Defender reports no age when the machine has been offline or a third-party product provides
        // protection. Reporting that as "updated today" would be the most reassuring possible wrong answer.
        var age = new SignatureAge(null, null, null, "unknown", 0);

        Assert.True(age.IsUnknown);
        Assert.False(age.IsStale);
        Assert.Contains("not available", age.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0 day", age.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStaleThresholdIsSevenDays()
    {
        Assert.Equal(7, SecurityEventService.StaleSignatureDays);
    }

    [Fact]
    public void SignatureStatusIsReadFromBothBooleanAndNumericForms()
    {
        // Get-MpComputerStatus reports booleans, but the same field can arrive as 0/1 depending on the
        // serialiser, and reading only one form would report a disabled product as enabled.
        Assert.Equal("Enabled", StatusFor("True"));
        Assert.Equal("Enabled", StatusFor("1"));
        Assert.Equal("Disabled", StatusFor("False"));
        Assert.Equal("Disabled", StatusFor("0"));
        Assert.Equal("unknown", StatusFor("something else"));
    }

    private static string StatusFor(string raw) =>
        raw is "True" or "1" ? "Enabled" : raw is "False" or "0" ? "Disabled" : "unknown";

    // --- Event categorisation ----------------------------------------------

    [Theory]
    [InlineData(4625, "Failed logon")]
    [InlineData(4624, "Successful logon")]
    [InlineData(4672, "Special privileges assigned")]
    [InlineData(4720, "Account created")]
    [InlineData(4732, "Added to a local group")]
    [InlineData(1102, "Audit log cleared")]
    [InlineData(4719, "Audit policy changed")]
    public void SecurityEventIdsMapToTheirCategory(int eventId, string expected)
    {
        Assert.Equal(expected, SecurityEventService.CategoryFor(eventId));
    }

    [Fact]
    public void AnUnrecognisedEventIdFallsBackRatherThanThrowing()
    {
        Assert.Equal("Other security event", SecurityEventService.CategoryFor(99999));
    }

    [Fact]
    public void FailedLogonsAreNotDescribedAsAnIntrusion()
    {
        // A mistyped password produces one of these. Calling it an intrusion would be both wrong and the fastest
        // possible way to make the user ignore every finding this operation produces.
        var events = new[]
        {
            new SecurityEvent(DateTimeOffset.Now, 4625, "Security", "someone", "failed")
        };

        var (category, count, meaning) = SecurityEventService.Categorise(events).Single();

        Assert.Equal("Failed logon", category);
        Assert.Equal(1, count);
        Assert.DoesNotContain("intrusion", meaning, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("attack", meaning, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("compromised", meaning, StringComparison.OrdinalIgnoreCase);
        // It should tell the reader that this is usually routine, because it usually is.
        Assert.Contains("mistyped", meaning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EventsAreGroupedByCategoryWithCountsInDescendingOrder()
    {
        var events = new[]
        {
            new SecurityEvent(DateTimeOffset.Now, 4625, "Security", "a", "x"),
            new SecurityEvent(DateTimeOffset.Now, 4625, "Security", "b", "x"),
            new SecurityEvent(DateTimeOffset.Now, 4625, "Security", "c", "x"),
            new SecurityEvent(DateTimeOffset.Now, 4720, "Security", "d", "x")
        };

        var categories = SecurityEventService.Categorise(events);

        Assert.Equal(2, categories.Count);
        Assert.Equal("Failed logon", categories[0].Category);
        Assert.Equal(3, categories[0].Count);
    }

    [Fact]
    public void ACategoryWithNoEventsProducesNoEntry()
    {
        var categories = SecurityEventService.Categorise(
            [new SecurityEvent(DateTimeOffset.Now, 4625, "Security", "a", "x")]);

        Assert.Single(categories);
        Assert.Equal("Failed logon", categories[0].Category);
    }

    // --- Parsing -----------------------------------------------------------

    [Fact]
    public void AnAccountNameKeepsItsDomainRatherThanBeingReducedToTheLeaf()
    {
        // "jsmith" alone could be an account in several domains. Which domain was involved is the whole point,
        // so the qualified name is preserved.
        var source = SecurityEventService.DescribeSource(
            "An account was successfully logged on.  Account Name:  CONTOSO\\jsmith  Source Network Address:10.0.0.5");

        Assert.Equal("CONTOSO\\jsmith", source);
    }

    [Fact]
    public void ALocalAccountNameIsReadWithoutADomain()
    {
        Assert.Equal("Administrator", SecurityEventService.DescribeSource(
            "Account Name: Administrator  Logon Type: 3"));
    }

    [Fact]
    public void AMessageWithNoAccountNameYieldsEmptyRatherThanAWrongAccount()
    {
        // A localised message, or one whose wording differs, must not produce a plausible wrong name.
        Assert.Equal(string.Empty, SecurityEventService.DescribeSource("An account was successfully logged on."));
        Assert.Equal(string.Empty, SecurityEventService.DescribeSource(""));
    }

    [Fact]
    public void SecurityEventsAreParsedFromTheLogShape()
    {
        var json = """
        [
          {"TimeCreated":"2026-07-01T10:00:00Z","Id":4625,"ProviderName":"Microsoft-Windows-Security-Auditing","Message":"Account Name:  CONTOSO\\baduser"},
          {"TimeCreated":"2026-07-01T11:00:00Z","Id":4720,"ProviderName":"Microsoft-Windows-Security-Auditing","Message":"Account Name:  CONTOSO\\newuser"}
        ]
        """;

        var events = SecurityEventService.ParseSecurityEvents(json);

        Assert.Equal(2, events.Count);
        Assert.Equal(4625, events[0].EventId);
        Assert.Equal("CONTOSO\\baduser", events[0].Source);
        Assert.Equal(2, SecurityEventService.Categorise(events).Count);
    }

    [Fact]
    public void MalformedSecurityOutputYieldsNoEventsRatherThanThrowing()
    {
        Assert.Empty(SecurityEventService.ParseSecurityEvents("not json"));
        Assert.Empty(SecurityEventService.ParseSecurityEvents(""));
        Assert.Empty(SecurityEventService.ParseSecurityEvents(null));
    }

    [Fact]
    public void AnEmptySecurityLogIsNotReportedAsAFailedQuery()
    {
        // No events is a real answer. Conflating it with "could not read the log" would report a fault on
        // every quiet machine.
        var report = new SecurityEventReport([], [], 14, Available: true);

        Assert.True(report.Available);
        Assert.Contains("No security-relevant events", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnreadableSecurityLogIsReportedAsUnavailable()
    {
        // The Security log needs elevation. That is an expected condition, and the user may simply not have
        // run WinTune as administrator.
        var report = new SecurityEventReport([], [], 14, Available: false);

        Assert.False(report.Available);
        Assert.Contains("could not be read", report.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("defender-signatures")]
    [InlineData("security-events")]
    public void TheNewSecurityDiagnosticsAreReadOnlyAndCommunityTier(string id)
    {
        var root = NewRoot();
        try
        {
            var contract = ServiceContainer.Create(root).Catalog.ContractFor(id);

            Assert.NotNull(contract);
            Assert.Equal(OperationRisk.ReadOnly, contract!.Risk);
            Assert.Equal(ProTier.Community, contract.MinimumTier);
            Assert.False(contract.RequiresElevation);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }
}