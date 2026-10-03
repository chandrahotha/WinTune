using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>Where an unattended run is in its lifecycle.</summary>
public enum RunPhase
{
    /// <summary>Nothing is pending.</summary>
    Idle = 0,

    /// <summary>Steps remain to be run.</summary>
    ReadyToResume = 1,

    /// <summary>The run was abandoned deliberately.</summary>
    Cancelled = 2,

    /// <summary>The run finished.</summary>
    Completed = 3
}

/// <summary>What an unattended run still has to do.</summary>
/// <remarks>
/// Persisted so it survives the restart the run is waiting for. A resume record that lives in memory would be
/// lost by the very event it exists to survive.
/// </remarks>
public sealed record ResumeJournal(
    string RunId,
    string RunbookName,
    IReadOnlyList<string> RemainingOperationIds,
    string Reason,
    DateTimeOffset RecordedUtc,
    RunPhase Phase = RunPhase.ReadyToResume,
    int Attempt = 1)
{
    /// <summary>
    /// True when the record is old enough that resuming it would be surprising.
    /// </summary>
    /// <remarks>
    /// A resume record with no expiry would eventually run a week-old cleanup at 3am because someone rebooted
    /// for an unrelated reason. Anything older than the window is reported as stale rather than run.
    /// </remarks>
    public bool IsStale(DateTimeOffset now, TimeSpan maxAge) => now - RecordedUtc > maxAge;

    public string Summary =>
        $"{RemainingOperationIds.Count} step(s) remaining from '{RunbookName}' (attempt {Attempt}), recorded {RecordedUtc.ToLocalTime():yyyy-MM-dd HH:mm}: {Reason}";
}

/// <summary>
/// Reboot coordination and resume-after-reboot for unattended runs.
/// </summary>
/// <remarks>
/// The problem this solves is specific to unattended operation. A cleanup that needs a restart, run from a
/// scheduled task with nobody watching, has three possible endings: it stops at the restart, it forces a
/// restart at an awkward hour, or it continues and the change it made is not actually applied. This makes the
/// third impossible — the run records what is left and the next invocation picks it up.
/// <para>
/// <b>WinTune never initiates a restart on its own.</b> It can report that one is needed and it can record work
/// to resume; deciding when to restart the machine belongs to the operator or to their own scheduling policy.
/// Forcing one from a background task is exactly the behaviour that makes maintenance tools untrustworthy.
/// </para>
/// </remarks>
public sealed class RebootCoordinator
{
    /// <summary>How long a resume record stays actionable.</summary>
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(2);

    private const string JournalKind = "resume-journal";

    private readonly string _journalFile;
    private readonly JsonlLogger _logger;

    public RebootCoordinator(string appDataRoot, JsonlLogger logger)
    {
        _journalFile = Path.Combine(appDataRoot, "resume-journal.json");
        _logger = logger;
    }

    public string JournalFile => _journalFile;

    /// <summary>True when Windows has a restart queued from any source.</summary>
    public static bool IsRebootPending() => UpdateHealthService.IsRebootPending();

    /// <summary>
    /// Decides whether a run should stop now and continue later.
    /// </summary>
    /// <returns>
    /// True to stop. A stop is recorded so the next invocation can finish the work.
    /// </returns>
    public bool ShouldDeferForReboot(string runId, string runbookName, IReadOnlyList<string> remaining, string reason)
    {
        if (!IsRebootPending()) return false;
        Record(new ResumeJournal(runId, runbookName, remaining, reason, DateTimeOffset.UtcNow));
        return true;
    }

    /// <summary>Writes the resume record.</summary>
    public void Record(ResumeJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        try
        {
            // Atomic. This journal is the only record that a deferred run exists at all; a truncated write would lose
            // the run silently, and the machine would come back from the restart having done nothing.
            JsonStore.Write(_journalFile, journal, JournalKind);
            JsonStore.ClearBackup(_journalFile);
            _logger.Info("Run deferred for restart", new { runId = journal.RunId, remaining = journal.RemainingOperationIds.Count, reason = journal.Reason });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A resume record that cannot be written means the run will not resume, which the caller has to know
            // about. It is not swallowed.
            _logger.Error("Resume record could not be written", ex, new { runId = journal.RunId });
            throw;
        }
    }

    /// <summary>
    /// Reads the resume record.
    /// </summary>
    /// <returns>The record and whether one was found. A missing file is not a failure, but a corrupt one is.</returns>
    public (ResumeJournal? Journal, bool ReadFailed) Peek()
    {
        // An empty file used to read as "nothing deferred". That is the wrong direction: an empty journal means a
        // write was interrupted, and treating it as "no run pending" loses the record of a run that was deferred
        // and never resumed.
        var read = JsonStore.Read<ResumeJournal>(_journalFile, JournalKind);
        if (read.Status == StoreStatus.Missing) return (null, false);

        if (!read.HasValue)
        {
            _logger.Warn("Resume record could not be read", new { path = _journalFile, status = read.Status.ToString(), detail = read.Detail });
            return (null, true);
        }

        return (read.Value, false);
    }

    /// <summary>
    /// Takes the resume record if it is still actionable.
    /// </summary>
    /// <remarks>
    /// Taking it clears the file, so a run that crashes midway cannot be resumed twice. A stale record is
    /// discarded and reported rather than run, because resuming week-old maintenance at an arbitrary moment is
    /// not what anybody asked for.
    /// </remarks>
    public (ResumeJournal? Journal, bool ReadFailed, bool WasStale) Take(TimeSpan? maxAge = null)
    {
        var (journal, readFailed) = Peek();
        if (readFailed) return (null, true, false);
        if (journal is null) return (null, false, false);
        if (journal.Phase == RunPhase.Cancelled || journal.Phase == RunPhase.Completed) return (null, false, false);

        if (journal.IsStale(DateTimeOffset.UtcNow, maxAge ?? DefaultMaxAge))
        {
            Clear();
            _logger.Info("Discarded a stale resume record", new { runId = journal.RunId, recorded = journal.RecordedUtc });
            return (null, false, WasStale: true);
        }

        Clear();
        return (journal, false, false);
    }

    /// <summary>
    /// Records the same work again with an incremented attempt, after a resumed run stopped for another reason.
    /// </summary>
    public void DeferAgain(ResumeJournal journal, string reason)
    {
        ArgumentNullException.ThrowIfNull(journal);
        Record(journal with { Reason = reason, RecordedUtc = DateTimeOffset.UtcNow, Attempt = journal.Attempt + 1 });
    }

    /// <summary>Removes the resume record.</summary>
    public void Clear()
    {
        try
        {
            if (File.Exists(_journalFile)) File.Delete(_journalFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warn("Resume record could not be cleared", new { error = ex.Message });
        }
    }

    /// <summary>
    /// Reports whether a restart is pending and what work is waiting, without changing anything.
    /// </summary>
    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var pending = IsRebootPending();
        var (journal, readFailed) = Peek();

        ctx.Log(DiagnosticSeverity.Info, pending
            ? "Windows has a restart queued from a previous operation."
            : "No restart is pending.");

        if (readFailed)
        {
            ctx.Find(DiagnosticSeverity.Error, "The resume record could not be read",
                "WinTune cannot tell whether an unattended run has work left to finish.",
                "Delete resume-journal.json under %LOCALAPPDATA%\\WinTune if it is corrupt.");
            return ctx.Complete(OperationResultKind.Failed, "The resume record could not be read.");
        }

        if (journal is null)
        {
            ctx.Log(DiagnosticSeverity.Info, "No unattended run is waiting to resume.");
            // The summary has to agree with the line logged above it. Reporting "no restart is pending" while
            // having just said a restart is queued is a contradiction the user would have to resolve.
            var summary = pending
                ? "A restart is pending, but no unattended run is waiting to resume."
                : "No restart is pending and no run is waiting.";
            return ctx.Complete(OperationResultKind.Information, summary);
        }

        var stale = journal.IsStale(DateTimeOffset.UtcNow, DefaultMaxAge);
        ctx.Find(stale ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info,
            stale ? "A stale resume record is waiting" : "An unattended run is waiting to resume",
            journal.Summary + (pending ? " A restart is also pending." : string.Empty),
            stale
                ? $"Older than {DefaultMaxAge.TotalDays:N0} day(s). It will be discarded rather than run. Re-nominate the work if it is still wanted."
                : "The next scheduled run will continue from the recorded point. WinTune does not restart the machine by itself.");

        if (pending && !stale)
        {
            ctx.Find(DiagnosticSeverity.Info, "Finish the restart to let the deferred work continue",
                "Windows is waiting for a restart before the deferred steps can take effect.",
                "Restart when convenient. WinTune will not schedule a restart on your behalf.");
        }

        return ctx.Complete(OperationResultKind.Information, journal.Summary);
    }
}
