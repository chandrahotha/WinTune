using Microsoft.Win32;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class StartupServiceTests
{
    [Fact]
    public async Task AnalyzeAsync_RunsRepeatedly_WithoutDisposingSharedRegistryHandles()
    {
        var logger = new JsonlLogger(Path.Combine(Path.GetTempPath(), $"wintune-test-startup-{Guid.NewGuid():N}.jsonl"));
        var service = new StartupService(new PowerShellRunner(new ProcessRunner(logger)));
        var first = await service.AnalyzeAsync(new OperationContext("startup", logger));
        var second = await service.AnalyzeAsync(new OperationContext("startup", logger));

        Assert.Equal(OperationResultKind.Information, first.Kind);
        Assert.Equal(OperationResultKind.Information, second.Kind);
        Assert.False(second.Events.Any(e => e.Severity == DiagnosticSeverity.Warning && e.Message.Contains("HKLM")),
            "The shared HKLM handle must stay usable for the whole process lifetime.");
        Assert.NotNull(Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion"));
    }
}
