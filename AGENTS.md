# WinTune Agent Rules

## Mission

Build and maintain WinTune as a production-oriented native Windows maintenance and repair platform.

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

## The product promise

**DIAGNOSE → EXPLAIN → REMEDIATE → VERIFY → RECORD**

Every capability serves that chain. Anything that does not is out of scope.

## Sacred rules — never gate these

Permanent in every edition, enforced in code paths that no license check guards, and asserted by
`SafetyBoundaryTests` + `ServiceContainerIntegrationTests`. Putting any of them behind
`ProLicensingService.IsUnlocked` is a bug that must fail the build, not a feature request:

1. The safety engine: path allowlist, canonical path validation, reparse/junction protection, UAC boundary,
   elevated-executable allowlist.
2. Zero telemetry.
3. Core operation needs no cloud service and no account.
4. Every base diagnostic and repair operation.
5. JSON, HTML and TXT reporting, plus the five-question operation report at every redaction level.
6. No registry cleaning.
7. No nag screens.
8. No crippling of the Community edition.
9. No advertising.
10. No user accounts.

## The operation contract — do not bypass it

Every state-changing operation runs through `OperationEngine`. That is what makes the guarantees properties of the
engine rather than of each service:

- **Preconditions** are checked before execution. A precondition that throws is treated as unmet.
- **Preview is mandatory above `OperationRisk.Safe`.** An operation classified `Destructive` or `Critical` that
  has no preview implementation must be **refused, not run**. Adding a destructive operation without a preview
  is a build-breaking defect, not a missing nicety.
- **Verification gates the word "fix".** A result claiming `OperationResultKind.Fixed` without a registered
  verification step is downgraded to `PartialSuccess`. Do not paper over this.
- **`RollbackSupport.None` must be stated before the operation runs**, not discovered afterwards.
- **Approval and governance are not conditional on a preview.** The engine evaluates the second-approval policy
  and `RestrictToApproved` for every operation, including one with no preview. A policy that only applies to
  operations that happen to have a preview is a fail-open.

Register previews in `PreviewService.RegisterAll` and verifiers in `VerifyService.RegisterAll`.

## Hardening invariants added 2026-10-30

These were introduced by the production-hardening audit and must not be regressed:

1. **Registry uninstall strings are untrusted input.** They are parsed by `UninstallCommandPolicy`, never passed
   to PowerShell elevated. Only a machine-wide MSI addressed by product code may be elevated; vendor EXEs,
   per-user MSIs and MSIX run with the user's current rights. Interpreters, relative or ambiguous paths, shell
   metacharacters and invalid MSIX identities are refused with a reason. `ProcessRunner` additionally accepts
   only the canonical `msiexec.exe /x {GUID} /qn /norestart` argument shape.
2. **`CatalogOperation.ReadOnly` must equal `(Risk == OperationRisk.ReadOnly)`.** `OperationCatalog.Build` and
   `WithProOperations` throw on a mismatch. Do not "temporarily" label a writing operation read-only.
3. **Escalation-only means escalation-only.** `reset-network` is refused by `--run`, `--profile` and runbook
   steps; the cockpit ladder is the only route, and it must continue to execute each level through
   `OperationEngine` with the reset preview shown.
4. **Deletion re-checks the path at the point of deletion.** `DeleteFilesUnder` verifies the file and its parent
   chain for reparse/offline attributes immediately before deleting and fails closed. `ProgramFilesX86` is a
   protected root. Do not remove either check.
5. **Themes are dynamic.** Structural colours live in `Resources/Themes/{Dark,Light,HighContrast}.xaml` and are
   referenced with `DynamicResource`; do not add literal structural colours or `StaticResource` brush references
   to views. Every new theme key must be added to all three dictionaries.
6. **The window remains usable at 880×480 DIP.** Keep PerMonitorV2 DPI awareness, adapt the layout rather than
   widening the window, and keep destructive confirmations defaulting to No.
7. **Windows verification is a separate gate.** The test host targets `net10.0-windows` and cannot execute on
   Linux. A successful `dotnet build` is not a test run, and a published `.exe` is not a runtime verification.
   Record exactly what was run and on which Windows build in `PROJECT_STATUS.md` / `docs/QA_MATRIX.md`.
8. **User-facing confirmations go through `IDialogService`.** Do not add a `MessageBox` call in the cockpit; the
   native fallback is reserved for the app-level crash path. The themed dialog must keep destructive
   confirmations defaulting to No.

## Repair escalation — never perform the strongest repair first

`RepairEscalationService` owns the ladder (0 diagnose → 5 recovery guidance). A system reset at level 4 is
refused unless a diagnosis recommended at least that level. Do not expose a reset as a first-line action, and do
not add a shortcut that bypasses `EscalateAsync`.

## Honesty rules for user-facing text

The product must never claim more than it can show:

- **No invented health score.** Use `SystemStatusService` bands with evidence. There is no `/100` readout.
- **One shared word is not evidence.** `EvidenceService` answers only when the closest passage accounts for the
  question's terms (at least two of them, or at least half). A rare-word collision must be refused as `Unknown`,
  not quoted with a citation. Raising recall by loosening that gate is a truthfulness regression, not a fix.
- **No "Operation failed" on its own** — use `OperationResult.StateLabel` and `NextAction`.
- **Do not write "100% offline."** Write "core operation needs no cloud service and no account."
- **Do not describe HMAC signing as third-party verifiable.** It is tamper-evident, locally verified only.
- **Do not predict hardware failure.** Report health indicators and trends.
- **A reboot-pending fix is not a success.** `OperationResult.State` returns `RequiresReboot`, and that outranks
  the success kinds on purpose.
- **Do not count unimplemented capabilities as shipped.** `docs/FEATURE_TIERS.md` records reality; when a plan
  item is not built, it says so there.

## Automation and the operation catalog

Anything invokable from a runbook, schedule or CLI **must** be an entry in `OperationCatalog`. Never resolve a
user-supplied string by reflection, PowerShell, or a process launch. `OperationCatalog.WithProOperations` throws if
a paid entry is declared at a free tier, which is what stops automation from bypassing the license gate.

- A paid operation is a thin wrapper that checks the license and then calls the same service method the free UI
  uses. Do not reimplement behavior per tier; that is how the two drift apart.
- Runbook steps execute through `OperationEngine`, not straight at the service. Automation must not be the path
  that skips the contract.
- Guard against shell metacharacters in anything reaching a command line, elevated or not. `ScheduleService`
  refuses task names containing them rather than escaping.
- `--quiet` suppresses progress output only. It must never suppress the audit log, history or reports.

## Licensing honesty

`ProLicensingService` is **tamper-resistant, not tamper-proof** — the signing secret ships in the binary. Document
that limit rather than implying DRM. Never describe it as unbreakable.

## Code rules

- Keep OS behavior in services, not XAML code-behind.
- Use `OperationContext` for events/findings.
- Return `OperationResult` from significant operations.
- Add timeouts/cancellation to external processes.
- A read that a Windows API can answer must not shell out for it. A process launch inherits the machine's
  cold-start variance, so a budget sized for the query is spent on the boot instead: `BUG-046` was a 15-second
  PowerShell timeout guarding two `Test-Path` calls, and it took down Full Check on a loaded runner. Widening the
  number is not the fix; launching nothing is.
- Treat locked files and permission failures as expected operational conditions.
- Do not swallow errors without recording useful context.
- Keep user-facing messages understandable.

## Before merging

- `dotnet build WinTune.sln -c Release`
- `dotnet test WinTune.sln -c Release` **on Windows** (the test host cannot run on Linux)
- Run the app on supported Windows versions at 100%, 150% and 200% DPI.
- Exercise all destructive/review operations manually, including one uninstall of each class (machine MSI,
  per-user MSI, vendor EXE, MSIX) and the network escalation ladder.
- Validate installer and uninstall paths.
- Validate `WinTune.exe --help`, `--list-ops`, `--describe <id>`, `--dry-run --run <id>` and one headless run.
- Validate `WinTune.exe --run reset-network` is refused with exit code `2`.
- Validate exit codes `7` (partial) and `8` (restart required) against a real partial/reboot-pending result.
- Validate light, dark and high-contrast themes, keyboard-only operation and screen-reader labels.

## Release truthfulness

Do not mark Windows-specific functionality as verified until it has been executed on supported Windows builds.
Source-level completeness is not runtime verification.

The same applies to packaging: the Microsoft Store MSIX path in `docs/MSIX.md` has **not** been validated on a real
Store build. In particular, confirm that `%LOCALAPPDATA%\WinTune` data and `schtasks.exe` registration both work
inside the package identity before submitting.