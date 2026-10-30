using WinTune.Infrastructure;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Command-line parsing and output guarantees that scripts depend on.
/// </summary>
public sealed class CliContractTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-cli-{Guid.NewGuid():N}");

    [Fact]
    public void LicenseInstallDoesNotConsumeTheFollowingSwitchAsItsKey()
    {
        var options = ProCliService.Parse(["--license-install", "--json"]);

        Assert.True(options.LicenseInstall);
        Assert.Null(options.LicenseKey);
        Assert.True(options.Json);
    }

    [Fact]
    public void LicenseInstallStillAcceptsAKeyFollowedByJson()
    {
        var options = ProCliService.Parse(["--license-install", "WT1-TESTKEY", "--json"]);

        Assert.Equal("WT1-TESTKEY", options.LicenseKey);
        Assert.True(options.Json);
    }

    [Fact]
    public async Task LicenseInstallWithoutAKeyIsAUsageError()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var outcome = await container.Cli.ExecuteAsync(ProCliService.Parse(["--license-install", "--json"]));

            Assert.Equal(ExitCodes.UsageError, outcome.ExitCode);
            Assert.Contains("needs the key", outcome.StandardError, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task QuietModeStillWritesTheAuditReport()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);

            var outcome = await container.Cli.ExecuteAsync(
                ProCliService.Parse(["--run", "storage-analyze", "--quiet"]));

            Assert.Equal(ExitCodes.Success, outcome.ExitCode);
            // --quiet suppresses progress only. History and reports are the audit trail and must survive it.
            Assert.Contains(container.History.Read(), entry => entry.OperationId == "storage-analyze");
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
    }
}
