using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class OperationContextTests
{
    [Fact]
    public void Id_UsesFullTimestampAndGuid()
    {
        var ctx = NewContext();
        Assert.Matches(@"^OP-\d{8}-\d{6}-[0-9a-f]{32}$", ctx.Id);
    }

    [Fact]
    public void Log_RecordsEventsFromMultipleThreads()
    {
        var ctx = NewContext();
        Parallel.For(0, 500, i => ctx.Log(DiagnosticSeverity.Info, $"message {i}"));
        Assert.Equal(500, ctx.Events.Count);
    }

    [Fact]
    public void Find_RecordsFindingsFromMultipleThreads()
    {
        var ctx = NewContext();
        Parallel.For(0, 200, i => ctx.Find(DiagnosticSeverity.Warning, $"title {i}", $"detail {i}"));
        Assert.Equal(200, ctx.Findings.Count);
        Assert.Equal(200, ctx.Events.Count(e => e.Message.StartsWith("title ")));
    }

    [Fact]
    public void Complete_CapturesConsistentSnapshot()
    {
        var ctx = NewContext();
        ctx.Log(DiagnosticSeverity.Info, "before");
        var result = ctx.Complete(OperationResultKind.Information, "done");
        ctx.Log(DiagnosticSeverity.Info, "after");
        Assert.Single(result.Events);
        Assert.Equal("before", result.Events[0].Message);
        Assert.Equal(51, result.OperationId.Length);
    }

    private static OperationContext NewContext()
    {
        var logger = new JsonlLogger(Path.Combine(Path.GetTempPath(), $"wintune-test-ctx-{Guid.NewGuid():N}.jsonl"));
        return new OperationContext("test operation", logger);
    }
}
