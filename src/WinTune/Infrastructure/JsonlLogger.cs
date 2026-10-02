using System.Text.Json;

namespace WinTune.Infrastructure;

public sealed class JsonlLogger
{
    private readonly string _file;
    private readonly object _gate = new();
    private const int MaxLogBytes = 8 * 1024 * 1024;

    public JsonlLogger(string file) => _file = file;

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
        catch
        {
            // Logging must never crash the application.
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
        catch
        {
            // Best effort only.
        }
    }
}
