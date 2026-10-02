using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class DockerServiceTests
{
    [Fact]
    public async Task AnalyzeAsync_NeverClaimsFixed_AndAlwaysSummarizes()
    {
        var log = Path.Combine(Path.GetTempPath(), "WinTune-Docker-Test-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var logger = new JsonlLogger(log);
            var docker = new DockerService(new ProcessRunner(logger));
            var ctx = new OperationContext("Docker analysis test", logger);

            var result = await docker.AnalyzeAsync(ctx);

            Assert.NotEqual(OperationResultKind.Fixed, result.Kind);
            Assert.False(string.IsNullOrWhiteSpace(result.Summary));
            Assert.NotEmpty(result.Events);
        }
        finally
        {
            try { if (File.Exists(log)) File.Delete(log); } catch { }
        }
    }
}
