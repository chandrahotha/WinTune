# WinTune Architecture

## Layers

```text
WPF UI
  |
ViewModels / Commands
  |
Service orchestration
  |
Diagnostics / Remediation / Verification
  |
Windows platform adapters
  |
Windows APIs / CIM / Services / PowerShell / native commands
```

## Principle

The UI does not execute operating-system commands directly. It calls a service operation. Operations create an `OperationContext`, emit structured diagnostic events, collect findings, execute changes, verify outcomes, and return an `OperationResult`.

## Main abstractions

- `OperationContext`: operation ID, events, findings, duration.
- `OperationResult`: normalized outcome returned to the UI/reporting layer.
- `IProcessExecutor` / `ProcessRunner`: controlled process execution with timeouts and optional UAC elevation. Services depend on the interface so tests can use a scripted executor.
- `PowerShellRunner`: non-interactive PowerShell wrapper using encoded commands.
- `FileSafety`: path-safe enumeration, size calculation and deletion. `DeleteFilesUnder` refuses roots outside `ApprovedCleanupRoots` (temp, rebuildable Windows caches, known browser/dev cache roots).
- `SafetyService`: restore-point best effort before selected change operations. The outcome is recorded in the operation's own `OperationContext` when supplied.
- `ReportService`: JSON and HTML operation reports.
- `BrandAssets`: brand mark drawn from geometry by `scripts\brand-assets.ps1`, embedded as base64 and decoded once into a frozen `ImageSource` consumed by XAML, so no external image file is required at runtime. The same script emits the multi-size `assets\WinTune.ico` used by the executable, the Start Menu shortcut and the installer.

## Dependency policy

Prefer built-in .NET and Windows capabilities. Do not introduce external infrastructure merely to implement local Windows functionality.

## Error model

Operations should prefer explicit user-action findings over false success. A failed verification means the result must not be reported as fixed.
