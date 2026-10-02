# WinTune Agent Rules

## Mission

Build and maintain WinTune as a production-oriented native Windows maintenance center.

## Hard constraints

- C# / .NET / WPF.
- Local-first.
- No Docker/Kubernetes/backend server/database requirement for core functionality.
- No Rust/Cargo/Node/Python runtime requirement for the shipped application.
- Prefer Windows APIs, CIM/WMI, Services APIs and built-in Windows commands.
- UAC only for operations that need elevation.
- Diagnose before remediation where practical.
- Verify remediation before reporting FIXED.
- Never silently delete documents, passwords, browser credentials or Docker volumes.
- Do not build a registry-cleaner product.

## Sacred rules — never gate these

These are permanent in every tier. They are enforced in code paths that no license check guards, and
`SafetyBoundaryTests` + `ServiceContainerIntegrationTests` assert it. Putting any of them behind
`ProLicensingService.IsUnlocked` is a bug that must fail the build, not a feature request:

1. The safety model (path allowlist, UAC boundary, reparse protection, elevation allowlist).
2. Zero telemetry.
3. Core operation needs no cloud service and no account.
4. All 22 base maintenance operations.
5. JSON, HTML and TXT reports.
6. No registry cleaning.
7. No nag screens.
8. No crippling of the free tier.
9. No advertising.
10. No user accounts.

## Code rules

- Keep OS behavior in services, not XAML code-behind.
- Use `OperationContext` for events/findings.
- Return `OperationResult` from significant operations.
- Add timeouts/cancellation to external processes.
- Treat locked files and permission failures as expected operational conditions.
- Do not swallow errors without recording useful context.
- Keep user-facing messages understandable.

## Automation and the operation catalog

Anything invokable from a runbook, schedule or CLI **must** be an entry in `OperationCatalog`. Never resolve a
user-supplied string by reflection, PowerShell, or a process launch. `OperationCatalog.WithProOperations` throws if
a paid entry is declared at a free tier, which is what stops automation from bypassing the license gate.

- A paid operation is a thin wrapper that checks the license and then calls the same service method the free UI
  uses. Do not reimplement behaviour per tier; that is how the two drift apart.
- Guard against shell metacharacters in anything reaching a command line, elevated or not. `ScheduleService`
  refuses task names containing them rather than escaping.
- `--quiet` suppresses progress output only. It must never suppress the audit log, history or reports.

## Licensing honesty

`ProLicensingService` is **tamper-resistant, not tamper-proof** — the signing secret ships in the binary. Document
that limit rather than implying DRM. Never describe it as unbreakable.

## Before merging

- `dotnet build WinTune.sln -c Release`
- `dotnet test WinTune.sln -c Release`
- Run the app on supported Windows versions.
- Exercise all destructive/review operations manually.
- Validate installer and uninstall paths.
- Validate `WinTune.exe --help`, `--list-ops` and one headless run.

## Release truthfulness
Do not mark Windows-specific functionality as verified until it has been executed on supported Windows builds. Source-level completeness is not runtime verification.

The same applies to packaging: the Microsoft Store MSIX path in `docs/DISTRIBUTION.md` has **not** been validated
on a real Store build. In particular, confirm that `%LOCALAPPDATA%\WinTune` data and `schtasks.exe` registration
both work inside the package identity before submitting.