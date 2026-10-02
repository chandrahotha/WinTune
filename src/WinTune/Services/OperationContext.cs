using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class OperationContext
{
    private readonly object _gate = new();
    private readonly List<DiagnosticEvent> _events = [];
    private readonly List<DiagnosticFinding> _findings = [];
    private readonly DateTimeOffset _started = DateTimeOffset.Now;
    private readonly JsonlLogger _logger;
    private int _sequence;

    public string Id { get; } = $"OP-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
    public string Name { get; }
    public IReadOnlyList<DiagnosticEvent> Events { get { lock (_gate) return _events.ToArray(); } }
    public IReadOnlyList<DiagnosticFinding> Findings { get { lock (_gate) return _findings.ToArray(); } }
    public DateTimeOffset Started => _started;
    public event Action<DiagnosticEvent>? EventRaised;

    public OperationContext(string name, JsonlLogger logger)
    {
        Name = name;
        _logger = logger;
    }

    public void Log(DiagnosticSeverity severity, string message)
    {
        var item = new DiagnosticEvent(DateTimeOffset.Now, severity, message);
        Action<DiagnosticEvent>? handler;
        lock (_gate)
        {
            _events.Add(item);
            handler = EventRaised;
        }
        handler?.Invoke(item);
        switch (severity)
        {
            case DiagnosticSeverity.Error: _logger.Error($"[{Id}] {message}"); break;
            case DiagnosticSeverity.Warning: _logger.Warn($"[{Id}] {message}"); break;
            default: _logger.Info($"[{Id}] {message}"); break;
        }
    }

    public void Find(DiagnosticSeverity severity, string title, string detail, string? recommendation = null)
    {
        var finding = new DiagnosticFinding($"F-{Interlocked.Increment(ref _sequence):000}", severity, title, detail, recommendation);
        lock (_gate) _findings.Add(finding);
        Log(severity, $"{title}: {detail}");
    }

    public void Step(string message) => Log(DiagnosticSeverity.Info, $"→ {message}");
    /// <summary>
    /// Produces the result. The parameter order matches <see cref="OperationResult"/> so a caller cannot
    /// silently pass a reclaimed size where a reboot flag belongs.
    /// </summary>
    public OperationResult Complete(OperationResultKind kind, string summary, long? reclaimedBytes = null, bool rebootRequired = false) =>
        new(Id, Name, kind, summary, Findings, Events, Started, DateTimeOffset.Now, rebootRequired, reclaimedBytes);

    /// <summary>Completes with an explicit reboot requirement, for callers that care about that distinction.</summary>
    public OperationResult CompleteRequiringReboot(OperationResultKind kind, string summary, bool rebootRequired = true, long? reclaimedBytes = null) =>
        new(Id, Name, kind, summary, Findings, Events, Started, DateTimeOffset.Now, rebootRequired, reclaimedBytes);
}
