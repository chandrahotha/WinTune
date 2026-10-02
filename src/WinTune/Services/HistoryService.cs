using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class HistoryService
{
    private readonly string _file;
    private readonly JsonlLogger? _logger;
    private readonly object _gate = new();

    /// <param name="logger">
    /// Optional, but supplied by the application: history is shown directly in the UI and drives the report
    /// list, so a failure has to leave a trace instead of looking like an operation that never happened.
    /// </param>
    public HistoryService(string root, JsonlLogger? logger = null)
    {
        Directory.CreateDirectory(root);
        _file = Path.Combine(root, "history.jsonl");
        _logger = logger;
    }

    public void Record(OperationResult result)
    {
        var entry = new OperationHistoryEntry(result.OperationId, result.Name, result.Kind, result.Started, result.Completed, result.RebootRequired, result.Summary);
        try
        {
            lock (_gate) File.AppendAllText(_file, JsonSerializer.Serialize(entry) + Environment.NewLine);
        }
        catch (Exception ex)
        {
            _logger?.Warn("Operation history could not be recorded", new { path = _file, operation = result.Name, error = ex.Message });
        }
    }

    public IReadOnlyList<OperationHistoryEntry> Read(int limit = 50)
    {
        try
        {
            if (!File.Exists(_file)) return [];
            lock (_gate)
            {
                var entries = new List<OperationHistoryEntry>();
                var unreadable = 0;
                foreach (var line in File.ReadLines(_file).Reverse().Take(limit))
                {
                    try
                    {
                        var entry = JsonSerializer.Deserialize<OperationHistoryEntry>(line);
                        if (entry is not null) entries.Add(entry);
                    }
                    catch (JsonException) { unreadable++; }
                }
                if (unreadable > 0)
                    _logger?.Warn("Some operation history entries could not be parsed and were skipped", new { path = _file, unreadable });
                return entries;
            }
        }
        catch (Exception ex)
        {
            _logger?.Warn("Operation history could not be read", new { path = _file, error = ex.Message });
            return [];
        }
    }
}
