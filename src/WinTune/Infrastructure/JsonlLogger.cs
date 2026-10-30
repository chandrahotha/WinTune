using System.Diagnostics;
using System.Text.Json;

namespace WinTune.Infrastructure;

public sealed class JsonlLogger
{
    private readonly string _file;
    private readonly object _gate = new();
    private const int MaxLogBytes = 8 * 1024 * 1024;
    private int _writeFailures;

    public JsonlLogger(string file) => _file = file;

    /// <summary>True once at least one audit line could not be written.</summary>
    /// <remarks>
    /// Logging must never crash the application, but silently losing the audit trail is not acceptable either.
    /// The interface surfaces this flag so the user knows the record is incomplete.
    /// </remarks>
    public bool HasWriteFailures => Volatile.Read(ref _writeFailures) > 0;

    /// <summary>The most recent write failure, for the warning shown to the user.</summary>
    public string? LastWriteFailure { get; private set; }

    public void Info(string message, object? data = null) => Write("info", message, data);
    public void Warn(string message, object? data = null) => Write("warn", message, data);
    public void Error(string message, Exception? ex = null, object? data = null) =>
        Write("error", message, new { exception = ex?.ToString(), data });

    private void Write(string level, string message, object? data)
    {
        try
        {
            lock (_gate)
            {
                RotateIfNeeded();
                var line = JsonSerializer.Serialize(new
                {
                    timestamp = DateTimeOffset.Now,
                    level,
                    message,
                    data
                });
                File.AppendAllText(_file, line + Environment.NewLine);
            }
        }
        catch (Exception ex)
        {
            // Logging must never crash the application, but the failure is still recorded somewhere and
            // exposed through HasWriteFailures rather than disappearing.
            Interlocked.Increment(ref _writeFailures);
            LastWriteFailure = ex.Message;
            Trace.TraceWarning("WinTune audit log write failed: {0}", ex.Message);
        }
    }

    private void RotateIfNeeded()
    {
        try
        {
            if (!File.Exists(_file) || new FileInfo(_file).Length < MaxLogBytes)
                return;
            var rotated = _file + ".1";
            if (File.Exists(rotated)) File.Delete(rotated);
            File.Move(_file, rotated);
        }
        catch (Exception ex)
        {
            // Rotation is best effort, but a failure here is why the next write may also fail.
            Trace.TraceWarning("WinTune audit log rotation failed: {0}", ex.Message);
        }
    }
}
