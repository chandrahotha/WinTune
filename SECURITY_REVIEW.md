# WinTune — Security Review

**Method:** source reading only. Nothing was executed. Windows-only behaviour is unverified.

Severity: **Critical** = can destroy user data or silently disable a safeguard · **High** = a promise the product
makes is not enforced · **Medium** = exploitable residual or a correctness defect · **Low** = hygiene.

---

## A. Safety boundaries — verified present and enforced

These were checked in code, not inferred from documentation.

| Boundary | Evidence | Verdict |
|---|---|---|
| Approved cleanup-root allowlist, fail-closed | `FileSafety.cs:50-89`, checked at `:353-354`; unreadable path ⇒ **refuse** (`:98-102`, `:168-172`) | **Holds** |
| Protected roots incl. `ProgramFilesX86`, Documents, Downloads, Desktop, media | `FileSafety.cs:18-41`, `:154-173` | **Holds** |
| Browser-profile guard | `:122-134`, fail-closed (`:129-133`) | **Holds** |
| Protected file names (credentials, NTUSER.DAT) | `:7-15`, re-checked inside deletion at `:365` | **Holds** |
| Reparse + offline re-check **immediately before delete** | `:370-374` via `:398-410` (`IsReparseOrOfflineOrUnknown`, added by in-flight work, fail-closed) | **Holds** |
| Parent-chain re-walk before delete | `:424-447` (cached per run — residual R6) | **Holds** |
| Deletion requires an approved root, always | `:349-387`; every caller passes through it (`CleanupService.cs:49,73`, `BrowserCleanupService.cs:56`, `DeveloperCleanupService.cs:83`, `CustomCleanupService.cs:180`) | **Holds** |
| Elevated-executable allowlist | `ProcessRunner.cs:47-48`, enforced `:236-237` | **Holds** |
| `msiexec` canonical shape only | `:58-60`, `:245-248` | **Holds** |
| Shell metacharacters / line breaks refused, not escaped | `:67`, `:239-243` | **Holds** |
| Command-line cap 7000 (cmd truncates 8191) | `:83-87`, `:177-178`, `:214-215` | **Holds** |
| Payload always an **argument to an allowlisted tool**, never a script file | `:212-213`, `:217`; the `%TEMP%` `.cmd` design is documented as removed at `:149-159` and pinned by `ProcessRunnerElevationTests.cs:32,58-59` | **Holds** |
| Working directory pinned to `SystemDirectory` | `:277-288`, `:365-374` | **Holds** |
| Capture never in `%TEMP%` | `:445-447` | **Holds** |
| Capture name claimed with `FileMode.CreateNew` | `:466-470` | **Holds** |
| Capture re-checked for reparse before being trusted, discarded if it became a link | `:472-492` | **Holds** |
| Elevation only for machine-wide MSI by product code | `UninstallCommandPolicy.cs:175`; vendor EXE forced unelevated `:149`, MSIX `:193`; Win32 740 → next action, not escalation (`ServiceContainer.cs:637-643`) | **Holds** |
| Interpreter / host executables refused from registry strings | `:77-81`, `:129-131` | **Holds** |
| Destructive/Critical without preview is **refused, not run** | `OperationEngine.cs:153-165` | **Holds** |
| Approval evaluated even without a preview | `:177-199` — not fail-open | **Holds** |
| A `Fixed` claim without a verifier is downgraded | `:279-291` | **Holds** (never fires today; all `Fixed`-returning ops have verifiers) |
| `reset-network` escalation-only | `OperationCatalog.cs:157` + `RepairEscalationService.cs:58-82,167-214` + three CLI/runbook refusals | **Holds** |
| Sacred rules never gated | No safety type takes a `ProLicensingService` (`SafetyService.cs:11`, `FileSafety` static, `ProcessEngine.cs:31-43`, `ProcessRunner`, `FileSafety`, `UninstallCommandPolicy.cs:63`); asserted by `SafetyBoundaryTests.cs:259-284`, `ServiceContainerIntegrationTests.cs:53-144` | **Holds** |
| No registry cleaning | registry writes exist only for JSON-backed settings/governance/licence under `%LOCALAPPDATA%\WinTune`; the only in-`src` registry read of services is `PreconditionService.cs:135` | **Holds** |
| No `MessageBox` outside the crash path | the only `MessageBox.Show` is in `App.xaml.cs:135-139` inside the dispatcher-exception handler | **Holds** |
| No reflection/PowerShell resolution of user operation ids | `RunbookService.cs:242-249` refuses unknown ids against the catalog | **Holds** |
| Elevated transport never regressed | the pipe path re-runs the same `ValidateElevatedRequest` (in-flight work, `ProcessRunner.cs:203`, `:250-259`) and is **off by default** | **Holds** |

**Conclusion: the safety engine is the strongest part of this product.** Nothing in this audit proposes
weakening any of it. The findings below are about what is *not* covered by these boundaries.

---

## B. Critical findings

### C1 — A user-selectable directory is wiped of `.json`/`.html`/`.txt`/`.log` on every report save

**Severity: Critical. Introduced by the in-flight work in this tree.**

`ReportService.PrunePreviousReports` (`ReportService.cs:45-67`) deletes **every** file with those four
extensions in the reports directory before each save — no ownership check, no allowlist, no "only files WinTune
wrote" filter. `SettingsService.SetReportsDirectory` (`SettingsService.cs:171-234`) validates only invalid
characters, fully-qualified shape, not-a-file, not-a-reparse-point and writability. It does **not** check that
the folder is WinTune-owned.

Consequence: point the reports directory at `Documents`, at a shared folder holding notes, or at any directory
containing application config JSON, and the **next report save deletes those files**. `MainViewModel.cs:1278`
tells the user "Reports WinTune writes from now on go there."

The same prune also destroys two of WinTune's own artifacts: `report-manifest.json` written by
`ReportSigningService.cs:80,99` and `evidence-*.txt` written by `EvidenceExplainService.cs:171`. So signing a
bundle and then running any operation silently breaks the next `Verify` ("No manifest").

**Blast radius:** user data loss, plus a silently broken feature the product advertises.

**Fix:** scope the prune to a WinTune-owned subdirectory, or (simpler and safer) refuse a reports directory that
is not empty and not already WinTune-owned, and prune only by an internal naming convention. Test with a
directory containing a pre-existing `notes.json`.

### C2 — A partial one-way history import silently and permanently strands the rest of a user's history

**Severity: Critical.**

`HistoryService.ImportExistingFile` (`HistoryService.cs:177-221`) is called from the constructor (`:57`) and
inserts each JSONL line **individually with no surrounding transaction** (`Repository.cs:368-392`). Its guard is
`RunCount() > 0` (`:183`) — i.e. "already imported, skip". A failure part-way (full disk, permission change, kill)
leaves a partial import; the next launch sees `RunCount() > 0`, returns 0, and the remainder is never imported.
`Read` prefers the DB (`:118-134`), so the data is invisible. `:216-220` logs a warning only. There is no record
of how many rows were imported, so it is not resumable.

This contradicts the class remark at `:24-27` ("Nothing is lost upgrading"), and `HistoryDatabaseTests.cs:135-155`
covers only the success path.

**Fix:** wrap the import in one transaction, and record the last-imported line offset (or row count) so it is
resumable and idempotent. Test the mid-import failure path.

### C3 — Audit-log write failures are invisible in every headless run

**Severity: High.**

`JsonlLogger` counts write failures and exposes `HasWriteFailures` (`JsonlLogger.cs:47-54`, `:20`). Exactly one
production caller exists: `MainViewModel.cs:932`. `ProCliService` and `App.xaml.cs` never consult it, so
`--quiet`, scheduled and runbook runs can lose the entire audit trail with **no user-visible indication** —
including the exit-code envelope. Rotation failures do not even set the flag (`:67-71`).

`AGENTS.md` states `--quiet` must never suppress the audit log, and the honesty rules forbid silent degradation.

### C4 — A comment claims integrity checking that no code performs

**Severity: High (truthfulness).**

`Database.cs:24-26` claims the SQLite file is integrity-checked. There is no
`PRAGMA integrity_check`/`quick_check` anywhere in `src/`. A local-first product whose persistence layer makes
an unbacked durability claim is exactly what `AGENTS.md` forbids.

**Fix:** run `quick_check` on open and put the outcome in a finding, **or** delete the claim. Do not add the
check without also deciding what a failed check means for a repair product.

---

## C. Residual risks — named, bounded, not closed

| ID | Residual | Status |
|---|---|---|
| R1 | Elevated output capture: a program already running as the **same user** could still connect to the capture pipe and alter the diagnostic text. .NET 10 offers no way to set a `PipeSecurity` on a named-pipe server, so no per-user DACL is applied. | Documented in code at `ProcessRunner.cs:322-331`; the file transport stays the default; the pipe stays opt-in. A native `CreateNamedPipe` with an explicit SDDL would close it and is deliberately not added (an unverifiable primitive inside the elevation path is worse than a named residual). |
| R2 | `FileSafety` caches verified parent directories per run (`:357-359`), so a same-user process that swaps a parent **after** verification is not detected. | Documented at `docs/KNOWN_LIMITATIONS.md:75-77`. |
| R3 | Licensing is **tamper-resistant, not tamper-proof**: `ProLicensingService.cs:82` carries the HMAC secret as a plaintext literal in the assembly; no machine binding; `seats` is stored but never counted; no revocation. | Documented at `docs/LICENSING.md:119-127`, `README.md:338-341`. Honesty maintained. |
| R4 | Report signing reuses the licensing secret (`ReportSigningService.cs:196`) and is described as tamper-evident, locally verified only. | Correct; never described as third-party verifiable. |
| R5 | Governance file unreadable ⇒ fail-open to "everything permitted", with the read failure's findings **discarded** at the composition root (`ServiceContainer.cs:190`) and only a log entry surviving. | Documented in `OperationGovernanceService.cs:120-125` and tested at `OperationGovernanceTests.cs:184`. Deliberate, but a corrupt governance file permits everything with no visible signal until someone reads the log. |
| R6 | `HistoryExportService.DiffReports` parses operator-chosen report files with bare `JsonSerializer` — no envelope, no version, no allowlist. | Display/diff only, no trust decision taken from it. |
| R7 | `CustomCleanupService.cs:68` reads `custom-targets.json` outside `JsonStore`, so a corrupt read becomes `[]` **with no failure flag**. It feeds deletion decisions (bounded by the allowlist). | Not fail-loud. |
| R8 | 14 JSON write sites bypass `JsonStore`'s atomic write, including `custom-targets.json` and both history exports. `JsonStore.cs:56-61` claims "roughly thirty". | Real count 14. |

### D — Data-integrity and "a query failure reads as a machine finding"

Both classes violate the product's own honesty rule and are cheap to fix.

**Query failure indistinguishable from "nothing found":**

| Site | Failure becomes | Should be |
|---|---|---|
| `StorageHealthService.cs:247` vssadmin | 0 bytes restore-point footprint | unknown |
| `StorageService.cs:26`, `:77` | whole health/media block silently skipped | a finding |
| `CrashDiagnosticsService.cs:222` | critical-event count 0 | unknown |
| `RecoveryService.cs:191` | "the Volume Shadow Copy service is **not running**" | could not be read |
| `UpdateHealthService.cs:220` | "Windows Update service is **not running**" | could not be read |
| `DockerService.cs:53` | "Docker daemon is not available" | could not be read |
| `StartupService.cs:166` | "~0 items" | unknown |
| `SecurityPostureService.cs:349` | 0 Defender exclusions, then never surfaced at all (`:28,147`) | either a finding or delete the field |

Each is the BUG-001/BUG-021 inversion the product already fixed twice elsewhere.

**Reported as a pass when it could not be measured:** `VerifyService.cs:200-201` returns
`Success("The Print Spooler is running. The printer queue could not be counted.")` on a queue-query failure.

**Elevation/verification asymmetry:** `VerifyService.cs:51-55` runs DISM `/CheckHealth` **non-elevated**
while the repair it verifies ran it elevated (`RepairService.cs:20`) — on an unelevated host the verification
fails regardless of the repair's outcome.

### D — Unbounded growth (10 stores, none documented as a limitation)

`history.jsonl`, `operation_runs`, `findings`, `evidence_retrievals`, `repair-journal.jsonl`,
`WinTune-Report-<id>.txt`, `WinTune-Baseline-<ts>.json`, `<label>-<ts>.txt` certificates,
`WinTune-PDF-<id>.pdf`, incident attachments, and `SoftwareDistribution.failed-*` in `%WINDIR%` —
`RepairService.cs:326` prunes only `SoftwareDistribution.wintune-*`.

### D — Test coverage that exists but does not bite

`PowerShellParsingTests.cs:96-116` is a whole-file substring test: a file containing one careful reader
anywhere passes even if a specific parse does not use it. `SilentSwallow` (`:199-201`) matches only
`catch { return []; }` shapes, so `catch (JsonException) { return null; }` at `IncidentService.cs:274` escapes.
`tests/ThemeManagerTests.cs:43-59` does not scan `UI/WinTuneDialog.xaml` and never asserts `DynamicResource`
over `StaticResource`.

---

## E. Licensing audit

Verified: verification is HMAC-SHA256 with a constant-time compare (`ProLicensingService.cs:172`, `:268-272`);
expiry is enforced locally and offline (`:194-197`); an unreadable key fails closed to Community (`:133-145`);
install verifies before writing (`:85-112`). `IsUnlocked` short-circuits to true for `ProTier.Community`
(`:214-218`), so base operations cannot be refused.

Two drifts: `history-export-csv`/`-json` are Pro-gated in the catalog (`ServiceContainer.cs:251-256`) but the
cockpit calls the service directly un-gated (`MainViewModel.cs:1453-1465`); and a read-only duplicate scan is
gated behind Pro (`AdvancedDedupService.cs:96`).

No Sacred rule sits behind any licence gate — verified by construction and asserted by
`SafetyBoundaryTests.cs:259-284` and `ServiceContainerIntegrationTests.cs:53-144`.

---

## F. Required tests for every finding above

| ID | Test to add |
|---|---|
| C1 | reports directory seeded with a user file survives a report save; the seeded file is **not** deleted |
| C2 | import fails mid-way → relaunch imports the remainder; no row recorded twice |
| C3 | headless run with an unwritable log reports the failure in the exit envelope/findings |
| C4 | `quick_check` outcome is surfaced; a corrupt DB fails loudly and is covered by a migration test |
| R1 | the pipe path is never selected unless opted in (assert `UsePipeCapture` default false) |
| D | every listed site distinguishes "query failed" from "nothing found", asserted structurally |
| D | `WriteAudit`/`AuditTrail` either gain a caller or the table is documented as reserved |
