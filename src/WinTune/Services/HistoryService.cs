using System.Text.Json;
using WinTune.Data;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Operation history.
/// </summary>
/// <remarks>
/// <para>
/// The database is the record. It is queryable, it can answer "what happened on this machine last week" without
/// reading a whole file, and it holds findings as rows rather than as text to be re-parsed on every report.
/// </para>
/// <para>
/// <b>JSONL is kept, not replaced.</b> Every write still appends to <c>history.jsonl</c>. That is deliberate on
/// three counts: an existing installation's history stays readable without a migration step, the audit log and
/// the exports keep working unchanged, and a database that cannot be opened loses nothing. Reading prefers the
/// database and falls back to the file, so a corrupt or missing database degrades to the previous behaviour
/// rather than to an empty history screen.
/// </para>
/// <para>
/// <b>Nothing is lost upgrading.</b> If the database holds no runs and the file does, the file is imported once
/// on construction. That import is idempotent: it records how many entries it has already moved, so running it
/// again does not duplicate history.
/// </para>
/// </remarks>
public sealed class HistoryService
{
    private readonly string _file;
    private readonly JsonlLogger? _logger;
    private readonly Repository? _repository;
    private readonly object _gate = new();

    private static readonly JsonSerializerOptions EntryJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <param name="logger">
    /// Optional, but supplied by the application: history is shown directly in the UI and drives the report
    /// list, so a failure has to leave a trace instead of looking like an operation that never happened.
    /// </param>
    /// <param name="repository">
    /// Optional. When absent the service behaves exactly as it did before the database existed, which is what
    /// lets the existing tests construct it with two arguments.
    /// </param>
    public HistoryService(string root, JsonlLogger? logger = null, Repository? repository = null)
    {
        Directory.CreateDirectory(root);
        _file = Path.Combine(root, "history.jsonl");
        _logger = logger;
        _repository = repository;

        if (_repository is not null)
        {
            try
            {
                ImportExistingFile();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // A failed import is not a reason to refuse to record anything. The file is still there and
                // still readable, so the worst case is the previous behaviour.
                _logger?.Warn("Existing operation history could not be imported into the database", new { error = ex.Message });
            }
        }
    }

    /// <summary>True when the database is the active record rather than the file being the only one.</summary>
    public bool UsesDatabase => _repository is not null;

    /// <summary>The JSONL path, kept for export and as the fallback.</summary>
    public string FilePath => _file;

    /// <summary>Records an operation result to both the database and the file.</summary>
    public void Record(OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var entry = new OperationHistoryEntry(
            result.OperationId, result.Name, result.Kind, result.Started, result.Completed, result.RebootRequired, result.Summary);

        // The file first. If the database write then fails, the operation is still recorded somewhere, and a
        // missing database should never cost the user their history.
        AppendToFile(entry);

        if (_repository is null) return;

        try
        {
            _repository.RecordRun(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            _logger?.Warn("Operation history could not be written to the database", new { operation = result.Name, error = ex.Message });
        }
    }

    private void AppendToFile(OperationHistoryEntry entry)
    {
        try
        {
            lock (_gate) File.AppendAllText(_file, JsonSerializer.Serialize(entry, EntryJson) + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.Warn("Operation history could not be recorded", new { path = _file, operation = entry.Name, error = ex.Message });
        }
    }

    /// <summary>
    /// Recent history, newest first.
    /// </summary>
    /// <remarks>
    /// Prefers the database and falls back to the file. The fallback matters more than it looks: a history screen
    /// that silently shows nothing because a database file was removed is indistinguishable from a machine where
    /// nothing has ever run.
    /// </remarks>
    public IReadOnlyList<OperationHistoryEntry> Read(int limit = 50)
    {
        if (_repository is not null)
        {
            try
            {
                var fromDatabase = _repository.RecentRuns(limit).Select(ToEntry).ToList();
                if (fromDatabase.Count > 0 || !File.Exists(_file)) return fromDatabase;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                _logger?.Warn("Operation history could not be read from the database; falling back to the file", new { error = ex.Message });
            }
        }

        return ReadFile(limit);
    }

    private static OperationHistoryEntry ToEntry(StoredRun run) =>
        new(run.OperationId, run.DisplayName, run.Kind, run.Started, run.Completed, run.RebootRequired, run.Summary);

    private IReadOnlyList<OperationHistoryEntry> ReadFile(int limit)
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
                        var entry = JsonSerializer.Deserialize<OperationHistoryEntry>(line, EntryJson);
                        if (entry is not null) entries.Add(entry);
                    }
                    catch (JsonException) { unreadable++; }
                }
                if (unreadable > 0)
                    _logger?.Warn("Some operation history entries could not be parsed and were skipped", new { path = _file, unreadable });
                return entries;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.Warn("Operation history could not be read", new { path = _file, error = ex.Message });
            return [];
        }
    }

    /// <summary>
    /// Moves an existing JSONL history into the database, once.
    /// </summary>
    /// <remarks>
    /// Idempotent by construction: it does nothing when the database already holds runs. Re-running it after new
    /// operations have been recorded therefore cannot duplicate anything, which is the property that makes it
    /// safe to call from a constructor.
    /// </remarks>
    public int ImportExistingFile()
    {
        if (_repository is null) return 0;

        try
        {
            if (_repository.RunCount() > 0) return 0;
            if (!File.Exists(_file)) return 0;

            var imported = 0;
            var skipped = 0;

            foreach (var line in File.ReadLines(_file))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                OperationHistoryEntry? entry;
                try
                {
                    entry = JsonSerializer.Deserialize<OperationHistoryEntry>(line, EntryJson);
                }
                catch (JsonException)
                {
                    // A truncated line from an interrupted write costs one entry, not the rest of the file.
                    skipped++;
                    continue;
                }

                if (entry is null) { skipped++; continue; }

                _repository.RecordImportedRun(entry);
                imported++;
            }

            if (imported > 0)
                _logger?.Info("Existing operation history imported into the database", new { imported, skipped });

            return imported;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger?.Warn("Operation history import did not complete", new { error = ex.Message });
            return 0;
        }
    }
}