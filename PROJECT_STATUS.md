# Project Status — 2026-10-30

**Code history:** hardening commit `899e7ec` plus subsequent safety, UI and documentation commits. The
verification evidence below was collected on the combined tree. **Documentation sync:** 2026-10-31.

## Snapshot

- **Product:** WinTune, a local-first native Windows diagnostics, maintenance and repair application.
- **Stack:** C# / .NET 10 / WPF. One desktop project and one test project. No server, no cloud dependency for core
  operation, no user accounts and no telemetry.
- **Catalog:** 85 operations — 46 Community, 25 Pro, 14 Technician. The binary's catalog is authoritative;
  `WinTune.exe --list-ops --json` is the current answer.
- **Tests:** 1,040 test methods in `tests/WinTune.Tests`, covering the operation engine, governance, approvals,
  safety boundaries, licensing, runbooks, scheduling, reporting, the database and the view model.
- **Build state:** `dotnet build WinTune.sln -c Release` succeeds with **0 warnings and 0 errors** using the
  locally installed .NET SDK 10.0.403.
- **Published artifact:** `artifacts/publish/win-x64/WinTune.exe` — 70 MB, PE32+ x86-64 GUI, self-contained
  single-file bundle with the WindowsDesktop runtime. SHA-256
  `177a46f546a5a7b0386d79a8c0c2a234fc03a635f10ea744b6ddecd8cd3d8870`. The same hash is in
  `artifacts/publish/win-x64/WinTune.exe.sha256`.

## How this pass was scoped

The request was a generic full-project audit covering web frontends, server APIs, authentication, mobile
responsive design, CSRF/CORS and a database server. WinTune has none of those surfaces. Their local equivalents
were audited instead:

| Generic request | What was audited here |
|---|---|
| Frontend / pages / routes | WPF views, view models, command wiring, themes |
| Backend / APIs | Services, `OperationEngine`, catalog, runbooks, CLI |
| Authentication / sessions | Not applicable — the product deliberately has no accounts. Licensing is the access boundary |
| CSRF / CORS / SSRF / IDOR | Not applicable — no network listener, no web API |
| Database | Local SQLite: parameterisation, indexes, migrations, transactions, WAL |
| Mobile / tablet responsiveness | Window resizing, multi-monitor DPI, adaptive tile layout |
| Security | UAC boundary, untrusted registry input, path safety, approval/governance gates, secret handling |

## Completed in this pass

### Phase 0 — verification harness

- Installed the .NET 10 SDK into `~/.dotnet` (no system-wide change).
- Baseline Release build succeeds. It initially failed on a broken raw-string literal in
  `tests/WinTune.Tests/ReportServiceTests.cs`; that pre-existing compile defect was fixed.
- Confirmed `dotnet test` cannot execute on Linux: the test host requires `Microsoft.WindowsDesktop.App 10.0.0`.
- `dotnet list WinTune.sln package --vulnerable --include-transitive` reports no vulnerable packages.
- Prepared `.github/workflows/public-ci.yml` (Linux compile + Windows build/test/publish on push/PR/manual) and
  `.github/workflows/release.yml` (tag-driven executable, installer and hashes). Both jobs are gated on
  `!github.event.repository.private`, so they activate when the repository is made public. The weekly bounded
  workflow remains the private-repo safety net.

### Phase 1 — safety, contract and security

- **Uninstall commands are validated.** New `UninstallCommandPolicy` parses registry strings, canonicalises MSI
  product codes, rejects interpreters and ambiguous paths, validates MSIX identities, and only elevates a
  machine-wide MSI addressed by product code. Vendor EXEs and per-user MSIs run with current rights.
  `ProcessRunner` now also refuses any elevated `msiexec` argument string that is not the canonical product-code
  uninstall.
- **Risk classifications corrected.** `safe-maintenance`, `battery-report`, exports, benchmark/baseline capture,
  maintenance-policy writes and deferred-work clearing are no longer labelled ReadOnly; `custom-cleanup` is
  Destructive. A catalog invariant now throws when `ReadOnly` and `Risk` disagree.
- **Approval and governance gates closed.** Approval is evaluated even when an operation has no preview, and
  `RestrictToApproved` is enforced by the engine for every entry point.
- **`reset-network` is escalation-only.** Direct `--run`, `--profile` and runbook steps are refused; the cockpit
  ladder executes every level through `OperationEngine` and shows the engine-enumerated reset preview.
- **FileSafety hardened.** `ProgramFilesX86` is protected, and deletion re-checks the file and its parent chain for
  reparse/offline attributes immediately before deleting.
- **Browser profiles can no longer be custom cleanup targets.** Edge, Chrome, Brave and Firefox profile roots
  are refused before a scan, and browser credential filenames (`Cookies`, `Login Data`, `Web Data`, `History`,
  `Bookmarks`, `places.sqlite`, `cookies.sqlite`, `logins.json`, `key4.db`) are protected by name.
- **CLI contract fixed.** Exit codes `7` (partial success) and `8` (reboot required) added; restart outranks the
  success kinds but not failures. `--license-install --json` no longer consumes the flag as the key. A WinExe
  attaches to its parent console so `--dry-run` and status output are visible.
- **Smaller defects fixed.** `Repository.SaveMachine` returns a Failed result instead of rethrowing; audit-log write
  failures are recorded and surfaced; report-save failures appear in findings and live activity.

### Phase 2 — UI/UX

- Corrected the unreadable neutral verdict pill, the misleading `LICENSE` tile, and the busy state that omitted
  every Pro command.
- Bound the previously unreachable install/remove-license and JSON-export actions, and rendered the paid-feature
  list in a new **LICENSE & PRO** tab.
- Network and Security tiles now start "not checked" and only change after a real diagnosis.
- Added dark, light and high-contrast palettes with a runtime theme toggle and a persisted preference; every
  control style now uses `DynamicResource`.
- Per-monitor DPI awareness in the manifest; window fitting after the HWND exists and on DPI changes; minimum
  window 880×480; adaptive tile wrapping; wrapping category filters; a real `GridSplitter`.
- Replaced cockpit `MessageBox` calls with a themed `IDialogService`/`WinTuneDialog`; destructive confirmations
  default to No. The native fallback remains only for the app-level crash path.
- Accessibility: live regions for operation status/result, access keys, F5 refresh, Escape cancel, names on new
  controls, keyboard-visible focus retained.
- Search for operations and history, a "show more" history limit, and a themed **LICENSE & PRO** surface.
- Close-while-busy confirmation; destructive confirmations default to No; live-feed auto-scroll only while the
  user is already at the bottom.
- Removed "live telemetry" wording from the cockpit and report; WinTune collects no telemetry.

### Phase 3 — performance

- Live activity list virtualises with recycling; history remains virtualised; search filters in memory.
- Command refresh now iterates one explicit list instead of a hand-maintained subset.
- History and startup-inventory loads record elapsed milliseconds in the local audit log.
- No performance numbers are claimed: the build has not been benchmarked on Windows in this pass.

### Phase 4 — local data layer

- Verified parameterised SQL, foreign keys, WAL, busy timeout and numbered migrations.
- Fixed the `SaveMachine` error path.
- No schema change was necessary; the history "show more" control uses the existing `LIMIT` query.

### Phase 5 — tests

New suites: `UninstallCommandPolicyTests`, `ApprovalWithoutPreviewTests`, `RiskClassificationTests`,
`ResetReachabilityTests`, `CliContractTests`, `LoggingTests`, `ThemeManagerTests`. Extended `AppLifecycleTests`,
`BaselineServiceTests`, `ProCliServiceTests`, `FileSafetyTests`, `HistoryDatabaseTests`, `MainViewModelTests` and
repaired `ReportServiceTests`.

### Phase 6 — documentation

This file, [`SECURITY_AUDIT.md`](SECURITY_AUDIT.md), and truth-updates to `AGENTS.md`, `BUGVILLA.md`,
`CONTRIBUTING.md`, `SECURITY.md`, `README.md`, `WinTune_Master_Product_Feature_Tier_Plan.md`, `plans/README.md`,
and the docs under `docs/`: `ARCHITECTURE.md`, `CLI.md`, `DEPLOYMENT.md`, `DISTRIBUTION.md`,
`END_TO_END_BUILD.md`, `FEATURE_SCOPE.md`, `FEATURE_TIERS.md`, `KNOWN_LIMITATIONS.md`, `LICENSING.md`,
`OPERATION_CATALOG.md`, `PRICING.md`, `PRIVACY.md`, `QA_MATRIX.md`, `RELEASE_NOTES.md`, `SAFETY_MODEL.md`,
`SUPPORT_RUNBOOK.md` and `USER_GUIDE.md`.

## Verification evidence

| Check | Result |
|---|---|
| `dotnet build WinTune.sln -c Release` | **Pass** — 0 warnings, 0 errors |
| `dotnet publish` (self-contained win-x64 single file) | **Pass** — `WinTune.exe`, 70 MB, PE32+ x86-64; bundle signature and WindowsDesktop runtime present |
| `dotnet test WinTune.sln -c Release` | **Not executable on Linux** — test host needs `Microsoft.WindowsDesktop.App 10.0.0` |
| Comprehensive Linux harness (39 checks) | **Pass** — catalog/risk, preview coverage, uninstall policy, CLI refusal/exit codes, approval without preview, `RestrictToApproved`, audit-log failure, `SaveMachine`, theme cycle, browser-profile protection |
| Catalog invariant | **Pass** — 85 operations, 0 `ReadOnly`/`Risk` mismatches, 0 Destructive/Critical operations without a preview |
| Theme dictionaries | **Pass** — 29 keys in each of Dark/Light/HighContrast; 28 used; none missing |
| Themed dialogs | **Compile-verified** — headless regression test added; Windows run and visual QA pending |
| Public CI/release workflows | **Prepared** — gated on the repository being public; skipped while private |
| NuGet vulnerability audit | **Pass** — no vulnerable packages |

The harness is not part of the repository and is not a substitute for the Windows test suite. The published
executable was **not run** on Windows in this environment.

## Not verified / remaining

1. **The Windows test suite has not been executed after these changes.** Run
   `dotnet test WinTune.sln -c Release` on Windows 10 and Windows 11 before treating this pass as verified.
2. **Manual QA is pending.** UAC prompt counts, real uninstall classes, reparse-point behaviour, DPI at
   100/150/200%, themes, screen-reader labels, close-while-busy and installer/MSIX behaviour are in
   `docs/QA_MATRIX.md` and have not been run on Windows in this pass.
3. **MSIX/Store packaging remains unvalidated** — see `docs/MSIX.md`.
4. **Minimum window is 880×480 DIP.** A 1366×768 display at 150% scaling now fits, but the cockpit is compact at
   that size and its visual layout has not been checked on Windows.
5. **Themed dialogs are compile- and headless-tested, not visually verified on Windows.** The only native
   `MessageBox` left is the app-level crash fallback.
6. **Localization is not implemented.** All strings remain inline English; this is a deliberate later phase.
7. **Performance is not measured on Windows.** The instrumentation is in the local log; no benchmark claim is made.
8. The duplicated service-status *messaging* in `RepairService` and `VerifyService` was reviewed. Both share
   `ServiceStatusQuery` and `RepairService.ServicesRunning`; the remaining differences are context-specific
   wording, and extracting them further would add indirection without changing behaviour.

## Next priorities

1. Run the Windows suite and the manual QA matrix; fix every failure.
2. Validate the Store/MSIX path and the installer/uninstaller.
3. Decide whether a themed dialog service and localization are worth the next iteration.
4. Only then describe the build as runtime-verified.
