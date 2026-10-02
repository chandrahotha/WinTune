using WinTune.ViewModels;

namespace WinTune.Tests;

/// <summary>
/// Windows cannot batch UAC approvals, so WinTune batches the work and then states the remaining number of
/// approvals up front. These tests keep that promise honest: the dialog must name the exact count rather
/// than leaving the user to discover it one prompt at a time.
/// </summary>
public sealed class MaintenancePromptTests
{
    [Fact]
    public void Approvals_NamesTheExactNumberOfAdministratorApprovals()
    {
        var none = MainViewModel.Approvals(0, "body");
        var one = MainViewModel.Approvals(1, "body");
        var four = MainViewModel.Approvals(4, "body");

        Assert.Contains("No administrator approval is needed", none, StringComparison.Ordinal);
        Assert.Contains("1 administrator approval (one UAC prompt)", one, StringComparison.Ordinal);
        Assert.Contains("4 administrator approvals (UAC prompts)", four, StringComparison.Ordinal);
    }

    [Fact]
    public void Approvals_KeepsTheOriginalExplanationAndAddsTheApprovalNote()
    {
        var text = MainViewModel.Approvals(2, "Remove queued print jobs.");

        Assert.StartsWith("Remove queued print jobs.", text, StringComparison.Ordinal);
        Assert.Contains("2 administrator approvals", text, StringComparison.Ordinal);
    }
}
