using System.Text.Json;
using WinTune.Infrastructure;

namespace WinTune.Tests;

/// <summary>
/// The append-only audit log, under hostile input.
/// </summary>
/// <remarks>
/// The log records strings that came from this machine: file names, process names, raw command output.
/// A name crafted to break the line structure - an embedded newline, a fake JSON object, a NUL byte -
/// must not be able to forge a second log entry or corrupt an existing one, because the log is the
/// evidence trail the product's trust model leans on.
/// </remarks>
public sealed class JsonlLoggerTests
{
    [Fact]
    public void HostileMessagesCannotForgeOrBreakEntries()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"wintune-logger-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "log.jsonl");
        try
        {
            var logger = new JsonlLogger(path);
            logger.Info("first honest entry");
            logger.Warn("injected newline\r\n{\"timestamp\":\"2099-01-01\",\"level\":\"info\",\"message\":\"forged entry");
            logger.Info("quote attack \" unescaped-brace { level: error } \u0000 nul");
            logger.Error("exception text with } and \" and \\ and newline\n", new InvalidOperationException("boom\nsecond line"));

            var lines = File.ReadAllLines(path);

            // Every physical line is one parseable JSON object with a timestamp and a level; nothing hostile
            // can add, split or corrupt an entry.
            Assert.Equal(4, lines.Length);
            Assert.All(lines, line =>
            {
                using var document = JsonDocument.Parse(line);
                Assert.True(document.RootElement.TryGetProperty("timestamp", out _), "each entry carries a timestamp");
                Assert.True(document.RootElement.TryGetProperty("level", out var level), "each entry carries a level");
                Assert.False(string.IsNullOrWhiteSpace(level.GetString()));
            });

            // The forged timestamp must not exist anywhere in the file.
            Assert.DoesNotContain("2099-01-01", File.ReadAllText(path), StringComparison.Ordinal);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TheAuditLogSurvivesLoggingFailures()
    {
        // A path that cannot be written (a file where a directory should be) must not throw into the caller:
        // logging must never crash the application, and the product's own rule is that no error is swallowed
        // silently in the *product* code paths - the logger's contract is the documented exception.
        var blocker = Path.Combine(Path.GetTempPath(), $"wintune-logger-block-{Guid.NewGuid():N}.txt");
        File.WriteAllText(blocker, "this file blocks the directory path");
        try
        {
            var logger = new JsonlLogger(blocker + "\\nested\\log.jsonl");
            var exception = Record.Exception(() => logger.Info("must not throw"));
            Assert.Null(exception);
        }
        finally
        {
            try { File.Delete(blocker); } catch { }
        }
    }
}
