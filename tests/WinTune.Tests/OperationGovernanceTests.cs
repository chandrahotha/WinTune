using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// The approved operation library and organization exclusions.
/// </summary>
/// <remarks>
/// The failure mode this guards against is an allowlist that looks authoritative and changes nothing.
/// </remarks>
public sealed class OperationGovernanceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-gov-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;
    private readonly OperationGovernanceService _service;

    public OperationGovernanceTests()
    {
        Directory.CreateDirectory(_root);
        _log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
        _service = new OperationGovernanceService(_root, _log);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private OperationContext NewContext() => new("governance", _log);

    private OperationCatalog Catalog => ServiceContainer.Create(_root).Catalog;

    // --- Exclusions ---------------------------------------------------------

    [Fact]
    public void AnExcludedOperationIsNotAvailable()
    {
        var governance = new OperationGovernance { Excluded = ["docker-prune"] };

        Assert.False(governance.IsAvailable("docker-prune", Catalog));
        Assert.True(governance.IsAvailable("storage-analyze", Catalog));
    }

    [Fact]
    public void AnOperationThatIsNotInTheCatalogIsNeverAvailable()
    {
        Assert.False(new OperationGovernance().IsAvailable("not-a-real-operation", Catalog));
    }

    [Fact]
    public void ExclusionBeatsApprovalWhenAnOperationIsOnBothLists()
    {
        // A governance list that can be defeated by adding an operation to a second list is not a control.
        var governance = new OperationGovernance { Approved = ["docker-prune"], Excluded = ["docker-prune"] };

        Assert.True(governance.IsApproved("docker-prune"));
        Assert.True(governance.IsExcluded("docker-prune"));
        Assert.False(governance.IsAvailable("docker-prune", Catalog));
    }

    [Fact]
    public void ExclusionsAndApprovalsAreMatchedRegardlessOfCase()
    {
        var governance = new OperationGovernance { Approved = ["Docker-Analyze"], Excluded = ["DOCKER-PRUNE"] };

        Assert.True(governance.IsApproved("docker-analyze"));
        Assert.True(governance.IsExcluded("docker-prune"));
    }

    // --- Enforcement is opt-in and stated -----------------------------------

    [Fact]
    public void ByDefaultAnApprovedListDoesNotRestrictAnything()
    {
        var governance = new OperationGovernance { Approved = ["storage-analyze"] };

        Assert.True(governance.IsAvailable("recycle-bin", Catalog));
    }

    [Fact]
    public void RestrictingToApprovedMeansOnlyApprovedOperationsAreAvailable()
    {
        var governance = new OperationGovernance { Approved = ["storage-analyze"], RestrictToApproved = true };

        Assert.True(governance.IsAvailable("storage-analyze", Catalog));
        Assert.False(governance.IsAvailable("recycle-bin", Catalog));
    }

    [Fact]
    public void AnEmptyApprovedListWithRestrictionMeansNothingIsPermitted()
    {
        // The correct reading of an allowlist, and the reason RestrictToApproved is stated in the report rather
        // than left for someone to discover.
        var governance = new OperationGovernance { RestrictToApproved = true };

        Assert.False(governance.IsAvailable("storage-analyze", Catalog));
    }

    [Fact]
    public async Task TheReportSaysWhenAnApprovedListIsNotActuallyEnforced()
    {
        // An owner who believes they have locked things down may not have.
        _service.Save(new OperationGovernance { Approved = ["storage-analyze"] }, Catalog, NewContext());

        var ctx = NewContext();
        var result = await _service.ReportAsync(ctx, Catalog);

        Assert.Contains(ctx.Findings, f => f.Title.Contains("recorded but not enforced", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("not restricting to approved", result.Summary);
    }

    [Fact]
    public async Task TheReportSaysThatEnforcementIsLocalOnly()
    {
        _service.Save(new OperationGovernance { Excluded = ["docker-prune"] }, Catalog, NewContext());

        var ctx = NewContext();
        await _service.ReportAsync(ctx, Catalog);

        Assert.Contains(ctx.Events, e => e.Message.Contains("enforced by this machine only", StringComparison.OrdinalIgnoreCase));
    }

    // --- Validation ---------------------------------------------------------

    [Fact]
    public void ValidationNamesEveryProblemRatherThanOnlyTheFirst()
    {
        var governance = new OperationGovernance { Excluded = ["docker-prune"] };

        var problems = governance.Validate(["docker-prune", "not-real", "storage-analyze"], Catalog);

        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("docker-prune"));
        Assert.Contains(problems, p => p.Contains("not-real"));
    }

    [Fact]
    public void ValidationAlsoReportsOrderingConflicts()
    {
        var problems = new OperationGovernance().Validate(["repair-network", "reset-network"], Catalog);

        Assert.Contains(problems, p => p.Contains("repair-network") && p.Contains("reset-network"));
    }

    [Fact]
    public void AnExcludedOperationIsReportedAsExcludedRatherThanAsUnavailable()
    {
        var problems = new OperationGovernance { Excluded = ["docker-prune"] }.Validate(["docker-prune"], Catalog);

        Assert.Contains("excluded by this machine's governance list", Assert.Single(problems));
    }

    // --- Persistence --------------------------------------------------------

    [Fact]
    public void GovernanceSurvivesANewServiceInstance()
    {
        _service.Save(new OperationGovernance { Approved = ["storage-analyze"], Excluded = ["docker-prune"] },
            Catalog, NewContext());

        var reopened = new OperationGovernanceService(_root, _log);
        Assert.True(reopened.Load(NewContext()));

        Assert.True(reopened.Current.IsApproved("storage-analyze"));
        Assert.True(reopened.Current.IsExcluded("docker-prune"));
    }

    [Fact]
    public void SavingGovernanceNamingAnUnknownOperationIsRefusedRatherThanSilentlyDroppingIt()
    {
        // Quietly discarding an entry someone wrote is how a governance list stops matching its owner's beliefs.
        var result = _service.Save(new OperationGovernance { Approved = ["not-a-real-operation"] }, Catalog, NewContext());

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Contains("not-a-real-operation", result.Summary);
        Assert.False(File.Exists(_service.GovernanceFile));
    }

    [Fact]
    public void AnUnreadableGovernanceFileIsReportedBecauseSilenceWouldLookLikeNoGovernance()
    {
        File.WriteAllText(_service.GovernanceFile, "{ corrupt");

        var ctx = NewContext();
        var ok = _service.Load(ctx);

        Assert.False(ok);
        Assert.Contains(ctx.Events,
            e => e.Message.Contains("not the same as no governance", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, _service.Current.ApprovedCount);
        Assert.Equal(0, _service.Current.ExcludedCount);
    }

    [Fact]
    public void NoGovernanceFileMeansNothingApprovedAndNothingExcludedAndThatIsStated()
    {
        var ctx = NewContext();
        Assert.True(_service.Load(ctx));

        Assert.Contains(ctx.Events, e => e.Message.Contains("nothing is approved, nothing is excluded", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AGoveranceFileCannotIntroduceACapabilityOutsideTheCatalog()
    {
        // The list selects from what this build offers; it cannot add to it.
        var governance = new OperationGovernance { Approved = ["storage-analyze"] };

        Assert.True(governance.IsAvailable("storage-analyze", Catalog));
        Assert.False(governance.IsAvailable("something-new", Catalog));
    }
}