using WinTune.Infrastructure;

namespace WinTune.Tests;

/// <summary>
/// Logging must never crash the product, but it must not pretend to have written a line it lost.
/// </summary>
public sealed class LoggingTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-log-{Guid.NewGuid():N}");

    [Fact]
    public void ALoggerThatCannotWriteExposesTheFailure()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            // A directory at the log path makes every append fail without depending on file permissions,
            // which differ between an elevated test host and a normal one.
            var unwritable = Path.Combine(root, "log-as-directory");
            Directory.CreateDirectory(unwritable);
            var logger = new JsonlLogger(unwritable);

            logger.Info("this line cannot be written");

            Assert.True(logger.HasWriteFailures);
            Assert.False(string.IsNullOrWhiteSpace(logger.LastWriteFailure));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ASuccessfulWriteDoesNotReportAFailure()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));

            logger.Info("written");

            Assert.False(logger.HasWriteFailures);
            Assert.Contains("written", File.ReadAllText(Path.Combine(root, "log.jsonl")));
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
    }
}
