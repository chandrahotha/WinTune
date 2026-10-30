# WinTune Architecture

## Layers

```text
WPF UI
  |
ViewModels / Commands
  |
OperationEngine (catalog contract: preconditions, preview, verification, rollback, escalation)
  |
Service orchestration
  |
Diagnostics / Remediation / Verification
  |
Windows platform adapters (PowerShellJson / ServiceStatusQuery / PowerShellTable / MarkerReader)
  |
Windows APIs / CIM / Services / PowerShell / native commands
```

## Principle

The UI does not execute operating-system commands directly. It calls a service operation, always resolved
through `OperationCatalog` and executed by `OperationEngine`. Operations create an `OperationContext`, emit
structured diagnostic events, collect findings, execute changes, verify outcomes, and return an
`OperationResult`. A state-changing operation cannot bypass the engine: previews are mandatory above
`OperationRisk.Safe`, a `Fixed` verdict requires a registered verification step, and a destructive
operation without a preview is refused rather than run. Approval and governance are checked by the engine for
every entry point, including operations with no preview. An escalation-only operation (`reset-network`) cannot be
invoked directly by the CLI or a runbook; only the repair ladder can reach it.

## Main abstractions

- `OperationContext`: run id, catalog operation id, events, findings, steps, duration.
- `OperationResult`: normalized outcome returned to the UI/reporting layer, with state label and next action.
- `OperationCatalog` / `OperationEngine` / `ContractRegistry`: the operation contract — risk, privilege,
  escalation, preconditions, previews, verification, rollback, approval and governance, enforced by the engine
  rather than by each service. Approval and governance apply even when an operation has no preview.
- `IProcessExecutor` / `ProcessRunner`: controlled process execution with timeouts and optional UAC elevation. Services depend on the interface so tests can use a scripted executor.
- `PowerShellRunner`: non-interactive PowerShell wrapper using encoded commands.
- `PowerShellJson` / `ServiceStatusQuery` / `JsonRows` / `PowerShellTable`: the careful readers for
  PowerShell query output. They distinguish "nothing found" from "output could not be parsed", which a
  hand-rolled parser cannot, and a static guard fails the build if a service hand-rolls its own.
- `MarkerReader`: reads the `WINTUNE-*` result markers emitted by batched elevated scripts, with the script
  ↔ reader contract pinned by a round-trip test.
- `FileSafety`: path-safe enumeration, size calculation and deletion. `DeleteFilesUnder` refuses roots outside
  `ApprovedCleanupRoots` (temp, rebuildable Windows caches, known browser/dev cache roots), re-checks reparse and
  offline attributes immediately before deleting, and fails closed when attributes cannot be read.
- `UninstallCommandPolicy`: parses user-writable registry uninstall strings into a validated command or a stated
  refusal. Only a machine-wide MSI addressed by product code is elevated; vendor EXEs, per-user MSIs and MSIX run
  with current rights; interpreters, relative paths and shell metacharacters are refused.
- `ThemeManager`: resolves the saved/system/high-contrast palette, swaps one of three `ResourceDictionary`
  palettes, and persists the choice in `ui-preferences.json`. All control styles reference brushes with
  `DynamicResource`, so a theme swap updates the running window.
- `IDialogService` / `WpfDialogService` / `WinTuneDialog`: themed confirmations and notices. The view model depends
  on the interface, so tests can decline a confirmation headlessly; destructive confirmations default to No.
- `SafetyService`: restore-point best effort before selected change operations. The outcome is recorded in the operation's own `OperationContext` when supplied.
- `JsonStore`: versioned, atomic JSON persistence for policy, trust state and the theme preference (temp file +
  `File.Replace`), distinguishing "missing", "corrupt" and "written by a newer build" so a corrupt file can never
  disable a safeguard by reading as absent.
- `JsonlLogger`: local JSONL audit log. A failed write is recorded to `Trace` and exposed through
  `HasWriteFailures`, and the UI surfaces it once rather than silently losing the audit trail.
- `Database` / `Repository` (SQLite, WAL): operational history, machine records, governance, and the
  evidence corpus. Numbered migrations recorded in `user_version`; foreign keys on. Concurrent opens are handled
  by private cache, no pooling and `busy_timeout` issued as the first statement, with a bounded retry on the open
  itself - a double launch or a scheduled run starting beside an open cockpit must not crash at startup. Asserted
  by a four-way race test that repeats rather than samples.
- `EvidenceService` / `EvidenceExplainService`: the local documentation corpus. Retrieval is extraction of
  verbatim stored passages with citations, or `UNKNOWN` — never generation; instruction-like text is quoted
  and flagged rather than dropped. A passage is only evidence if it accounts for the question: the closest match
  must share at least two of its terms, or at least half of them, otherwise the answer is `UNKNOWN` and names the
  terms it could not account for. Scoring alone measures how *surprising* a match is, and one rare shared word is a
  coincidence, not an answer.
- `ReportService`: JSON, HTML and TXT operation reports (plus PDF executive reports in the Pro tier).
- `HistoryService`: SQLite-first history with a JSONL mirror and one-time legacy import.
- `BrandAssets`: brand mark drawn from geometry by `scripts\brand-assets.ps1`, embedded as base64 and decoded once into a frozen `ImageSource` consumed by XAML, so no external image file is required at runtime. The same script emits the multi-size `assets\WinTune.ico` used by the executable, the Start Menu shortcut and the installer.

## Dependency policy

Prefer built-in .NET and Windows capabilities. Do not introduce external infrastructure merely to implement local Windows functionality.

## Error model

Operations should prefer explicit user-action findings over false success. A failed verification means the result must not be reported as fixed. A query that could not be read is reported as exactly that — never as a machine with nothing wrong (see BUGVILLA: BUG-001, BUG-002, BUG-021).
