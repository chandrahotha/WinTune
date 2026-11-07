# WinTune — Master Audit Report

**Date:** 2026-11-07
**Audited tree:** working tree, HEAD `bbcc289` plus uncommitted work (see §1.3)
**Method:** source reading and static analysis only. No build artifact was produced by this audit beyond a
Release compile of the tree; no test was executed; nothing was run on a Windows machine.
**Machine:** Linux. **The test host cannot execute here** — `dotnet test` aborts with
`Framework 'Microsoft.WindowsDesktop.App', version '10.0.0' (x64) … No frameworks were found`. Every statement
below about runtime behaviour on Windows is therefore marked *unverified*, not assumed.

---

## 1. Executive summary

WinTune is a genuinely substantial, safety-first Windows maintenance product. Its safety architecture is real
and, unusually for this product category, it is *enforced by the engine rather than by each call site*: the
operation contract, the elevation allowlist, the deletion allowlist and the repair ladder are all properties of
shared types that callers route through, and there are source-scanning tests that fail the build if a service
starts to hand-roll PowerShell JSON parsing or bypass the reader.

The audit found **one new critical defect introduced by the in-flight changes in this working tree**, a small
number of latent data-integrity defects, a systemic honesty problem of a specific and fixable shape, and a
large body of **implemented-but-unreachable** code that the documentation counts as shipped capability.

The dominant product-level finding is **not** a safety gap. It is that roughly a dozen advertised capabilities
exist as complete, tested, ungated code with **no caller anywhere in production** — a signature evidence
feature among them. That is a reachability defect, and it is the single highest-value thing to fix here.

| Dimension | Verdict |
|---|---|
| Safety engine / contract | **Strong.** All stated invariants verified in code. |
| Security posture | **Strong where enforced**; two named residuals; one new critical (in-flight work). |
| Reliability | **Mixed.** One data-loss defect, one permanent-history-loss defect, several "query failure reads as a machine finding" shapes. |
| Architecture | **Good.** Real separation; a handful of divergences from it. |
| Documentation honesty | **Weak and fixable.** Contradictions are all correctable without changing behaviour. |
| UI/UX | **Competent and thematically complete**; accessibility and DPI coverage are partial and entirely unverified at runtime. |
| Release readiness | **Not ready.** 50 manual QA items unchecked; desktop never launched. |

### 1.1 The three things that matter most

1. **CRITICAL, and mine:** the in-flight settings work made the reports directory user-selectable, and
   `ReportService.PrunePreviousReports` then deletes every `.json`/`.html`/`.txt`/`.log` in it on the next
   report save. See [SECURITY_REVIEW.md](SECURITY_REVIEW.md) §C1. **Must be fixed before anything else in
   this tree is trusted.**
2. **CRITICAL, pre-existing:** `HistoryService.ImportExistingFile` performs a per-row, non-transactional,
   non-resumable one-way import; a partial failure silently and permanently strands the rest of a user's
   history.
3. **Highest-value product work:** `EvidenceExplainService`, `ReportNarrativeService`, `AdvancedDedupService`
   and five other implemented capabilities have no production caller. One of them is named a *never-gated
   sacred rule* in `AGENTS.md`.

### 1.2 What this audit could not verify

- Any runtime behaviour on Windows 10/11, at any DPI, as standard user or administrator. `docs/QA_MATRIX.md`
  has **50 unchecked items**; every UI, elevation, uninstall, installer and DPI claim is unverified.
- The green CI suite. Run ids and counts are quoted from `PROJECT_STATUS.md`, not re-derived here.
- Cross-machine publish reproducibility, artifact hashes, LFS contents, MSIX packaging, installer behaviour.
- `release.yml` execution — it has never run.

### 1.3 Tree state during this audit

The working tree contains uncommitted work from the immediately preceding task (a doc-consistency pass plus a
settings surface, an opt-in named-pipe capture transport and a Firefox extension reader). It builds clean:
`dotnet build WinTune.sln -c Release` → **0 warnings, 0 errors** with SDK 10.0.403. This audit covers that tree
and flags its consequences honestly, including the defect in §1.1. All new test code is counted in §4.

New and in-flight (not previously in `PROJECT_STATUS.md`): `Services/SettingsService.cs`,
`Infrastructure/ProcessRunner.cs` pipe transport, `MainWindow.xaml` SETTINGS tab,
`BrowserPrivacyService` Firefox register reader, `docs/FEATURE_TIERS.md` truth corrections,
`tests/SettingsServiceTests.cs`, `tests/PipeCapturePlanTests.cs`.

---

## 2. Actual architecture

```
src/WinTune/                      (WPF, net10.0-windows, self-contained publish)
  App.xaml(.cs)                   headless detection (any argument), console attach, crash MessageBox fallback
  MainWindow.xaml(.cs)            the only cockpit; 6 review tabs; DPI re-fit here
  AdvancedToolsWindow             fixed allowlist of 14 MMC consoles
  UI/WinTuneDialog                the single themed modal; No defaults on destructive
  ViewModels/MainViewModel        1,597 lines, 60 commands, 49 action tiles
  Services/                       85 service types + the engine, catalog and contract registry
  Infrastructure/                 ProcessRunner, FileSafety, JsonStore, JsonlLogger, AppDataPaths, ServiceContainer
  Data/Database.cs, Repository.cs  SQLite: 30 tables, 2 migrations, PRAGMA user_version
tests/WinTune.Tests/              1,034 [Fact] + 44 [Theory] methods
```

### 2.1 The engine is the aggregate root — verified

Every state-changing path funnels through `OperationEngine.ExecuteAsync`
(`Services/OperationEngine.cs:118-224`). Gate order, in code:

| # | Gate | Evidence | On failure |
|---|---|---|---|
| 1 | Governance: exclusion, then `RestrictToApproved` | `OperationEngine.cs:136-137`, `:54-79` | `UserActionRequired`; exclusion beats a valid approval (`:60-67`) |
| 2 | Preconditions | `:140-142`, `:250-271` | A check that **throws counts as unmet** (`:259-264`) |
| 3 | Preview enumeration above `Safe` | `:147-151` | see gate 4 |
| 4 | Preview presence | `:153-165` | **Refused, not run**: `Failed`, nothing executed |
| 5 | Second approval | `:177-199` | Evaluated even with **no preview** — not fail-open |
| 6 | Execution | `:202-203` | Exception → `Failed` with findings |
| 7 | Verification | `:207-209`, `:273-309` | A `Fixed` claim with no verifier is **downgraded to `PartialSuccess`** (`:286-288`) |
| 8 | Reboot state | `Models/OperationModels.cs:72-89` | `RequiresReboot` outranks the success kinds **by order**, before them |

Automation cannot skip it: `RunbookService.cs:378-381` states the rule and
`RunbookService.cs:381` calls `_engine.ExecuteAsync(operation, ct)`. Signed runbooks route through the same
call (`SignedRunbookRunner.cs:166`). Scheduled tasks launch `WinTune.exe --profile … --quiet`
(`ScheduleService.cs:74-75`) → `ProCliService` → the engine. The cockpit's escalation ladder runs each level
through the engine and shows the reset preview before running it (`MainViewModel.cs:583-631`).

### 2.2 The catalog census (counted from source)

| Measure | Count | Evidence |
|---|---|---|
| Community | **46** | `OperationCatalog.cs:169-276` |
| Pro | **25** | `ServiceContainer.cs:245-336` |
| Technician | **14** | `ServiceContainer.cs:343-392` |
| **Total** | **85** | matches `PROJECT_STATUS.md:12` |
| Destructive | 6 | `OperationCatalog.cs:240,243,252,265`; `ServiceContainer.cs:247` |
| Critical | 3 | `OperationCatalog.cs:259,262,267` |
| Previews registered | 12 | `PreviewService.cs:52-62` (11) + `AppPreviewService.cs:35` (1) |
| Destructive/Critical **with** preview | **9 of 9** | complete |
| Verifiers registered | 8 | `VerifyService.cs:36-43` |
| Destructive/Critical **without** verifier | 5 | none of the five ever claims `Fixed`, so the downgrade never fires today |

The `ReadOnly == (Risk == ReadOnly)` invariant throws at build time (`OperationCatalog.cs:321-328`, called
from `:284` and `:302`), and the tier check precedes classification so a paywall refusal is reachable.

### 2.3 Divergences from the architecture

- `CleanupService`'s parameterless ctor builds a **private** `ProcessRunner` (`CleanupService.cs:17-18`), so
  the shared runner's settings never reach `cleanup-deep`'s elevated DISM call (`CleanupService.cs:79`). The
  3-parameter ctor exists (`:21`) and is not used by the composition root.
- `MainViewModel` does OS work directly: HKLM reads at `:516-530`, `DriveInfo.GetDrives()` at `:644`, clipboard
  at `:1392`, `:1520`. This violates the "OS behaviour in services, not XAML code-behind" rule in spirit.
- `MainViewModel.cs:778-804` `RunLocalActionAsync` deliberately bypasses the engine for read-only/diagnostic
  work. Documented as safe, but `battery-report` is also a catalog operation, so the same work has two
  identities.

---

## 3. Critical defects (detail in [SECURITY_REVIEW.md](SECURITY_REVIEW.md) and [RELEASE_READINESS.md](RELEASE_READINESS.md))

| ID | Sev | Finding | Evidence |
|---|---|---|---|
| C1 | **Critical** | User-selectable reports directory is wiped of all `.json/.html/.txt/.log` on every report save | `ReportService.cs:45-67` + `SettingsService.cs:171-234` — **introduced by in-flight work** |
| C2 | **Critical** | Partial one-way history import permanently strands the remainder, silently | `HistoryService.cs:183,207` + `Repository.cs:368-392` |
| C3 | **High** | Audit-log write failures are invisible in every CLI/headless/scheduled run | `JsonlLogger.cs:47-54` vs. only `MainViewModel.cs:932` |
| C4 | **High** | `Database.cs:24-26` claims integrity checking that no code performs | whole file |
| C5 | **High** | Query failure reads as a machine finding in 7 services | see SECURITY_REVIEW §R |
| C6 | **Medium** | Unbounded growth in 10 stores, none documented | see SECURITY_REVIEW §D |

---

## 4. Implementation inventory

Counted from source in this tree. Full detail in [FEATURE_GAP_ANALYSIS.md](FEATURE_GAP_ANALYSIS.md).

| Class | Count |
|---|---|
| Fully implemented and reachable | ~78 of 85 services; 85 operations |
| Implemented but **unreachable** | `EvidenceExplainService` (question path), `ReportNarrativeService`, `AdvancedDedupService`, `MachineProfileService.SaveTemplate`, `FleetAggregationService.{Serialize,Redact,CompareAsync}`, `SupportBundleService.BuildAsync`, `ReportingCertificateService.{Build,WriteCertificate}`, `HistoryExportService.DiffReports`, `ReportSigningService.Verify`, `ReportNarrativeService` |
| Tests | **1,034 `[Fact]` + 44 `[Theory]` = 1,078 methods** (`PROJECT_STATUS.md:14` claims 1,043 — stale, see §6) |
| Process launch sites | 84, all through `ProcessRunner`/`PowerShellRunner` with an explicit timeout; 2 exceptions that are user-initiated "open this" actions (`AdvancedToolsService.cs:34-41`, `ReportService.cs:85`) |
| SQLite | 30 tables, 2 migrations, `user_version` mechanism; ~18 tables have no application writer |
| XAML views | 4 (`MainWindow`, `AdvancedToolsWindow`, `UI/WinTuneDialog`, `App.xaml`) — no `UserControl`, no menu, no tray |

### 4.1 Real diagnostics (verified in code, reading actual Windows state)

CPU/memory (`PerformanceService.cs:13-14`), physical-disk SMART and reliability counters
(`StorageHealthService.cs:143-157`, `:172-190`), device health (`DeviceService.cs:19-20`), event-log error
analysis (`EventDiagnosticsService.cs:17`), crash/WHEA separation (`CrashDiagnosticsService.cs:155-158`,
`:389-392`), Update health + lifecycle table (`UpdateHealthService.cs:122,217-235`),
network via managed APIs with ping/DNS/HTTPS probes (`NetworkService.cs:23-29,38-40,51-54,65,124`), battery wear
(`PowerDiagnosticsService.cs:158-196`), ACPI thermal (`PowerDiagnosticsService.cs:349-354`, advisory at ≥85 °C),
startup registry + folders (`StartupService.cs:21-28`), Defender/firewall/BitLocker/Secure Boot/TPM/UAC
(`SecurityService.cs:13-15`, `SecurityPostureService.cs:152-270`), boot/recovery readiness
(`RecoveryService.cs:188-248`), DISM/SFC with verdict parsing (`RepairService.cs:20-35`, `:420-462`).

**Confirmed NOT implemented** (no code exists): GPU diagnostics, activation/licensing-product state, Windows
Search index health, corrupted-user-profile diagnosis, `powercfg /sleepstudy`, CPU/GPU power warnings.

---

## 5. Reliability and compatibility findings

Full treatment in [SECURITY_REVIEW.md](SECURITY_REVIEW.md) §R and [UX_REVIEW.md](UX_REVIEW.md). Summary:

- **Compatibility:** PerMonitorV2 in the manifest (`app.manifest:27-28`), 880×480 minimum, work-area re-fit on
  `SourceInitialized` and `DpiChanged` only (`MainWindow.xaml.cs:34-44`, `:123-174`). Two secondary windows
  (`AdvancedToolsWindow`, `WinTuneDialog`) have **no** fit logic, so at 200% scaling (540-DIP work height) an
  action row can fall outside the work area. Same-DPI smaller-monitor moves are not re-clamped.
- **Interruption:** the Windows Update repair journal has a real restore path with an independent CTS
  (`RepairService.cs:134-167`, `:215-243`) — the best-engineered recovery flow in the product.
- **Reboot:** `RebootCoordinator` defers and resumes with a 2-day staleness window, never initiating a restart.
- **No panic path deletes user data**, except the `SoftwareDistribution.failed-*` rename (Windows-owned
  download data, recoverable) and C1.

---

## 6. Documentation vs implementation — the contradictions that matter

All are doc-side fixes; none requires a behaviour change.

| # | Doc says | Code says |
|---|---|---|
| 1 | `README.md:226` safe cleanup covers "prefetch, thumbnails" | `CleanupService.cs:28-32` has USER_TEMP, CRASH_DUMPS, DELIVERY_CACHE only; `thumbnail`/`thumbcache`/`prefetch` appear nowhere in `src/` |
| 2 | `FEATURE_TIERS.md:81` "Thermal information where available — CPU and GPU thermal data is not [reported]" | `thermal` is a shipped Community op (`OperationCatalog.cs:223-225`) reading CPU temperature (`PowerDiagnosticsService.cs:349-354`) |
| 3 | `FEATURE_TIERS.md:63` all 46 Community ops "invokable from the cockpit, the CLI and a runbook" | `reset-network` is refused by all three (`ProCliService.cs:253-256`, `:273-277`, `RunbookService.cs:261-281`) |
| 4 | `FEATURE_TIERS.md:73-81` "4 not built" | Two more plan items are unbuilt and unlisted: Recycle Bin **analysis**, thumbnail-cache cleanup |
| 5 | `FEATURE_TIERS.md:294` names `SafetyBoundaryService.TryCreateRestorePointAsync` | the type is `SafetyService` (`Services/SafetyService.cs:6,19`) |
| 6 | `FEATURE_TIERS.md:119,123`, `README.md:253`, `MainViewModel.cs:1383` — cross-root duplicate scanning built | `AdvancedDedupService` has no catalog entry and no caller (`ServiceContainer.cs:223` only) |
| 7 | `AGENTS.md:41`, `FEATURE_TIERS.md:98`, `README.md:302` — the five-question report is a **never-gated sacred rule** | `ReportNarrativeService.Compose` has no production caller |
| 8 | `FEATURE_TIERS.md:130-153` — `evidence-explain` "answers a question from the documentation corpus" | `SetQuestion` has no production caller; the operation always returns `UserActionRequired` |
| 9 | `docs/CLI.md:42` exit `5` covers "a step skipped for licensing" | such a run is `Completed` → exit `0` (`RunbookService.cs:251-258`, `:413-419`) |
| 10 | `docs/CLI.md:13-22` command table | `--describe` and `--dry-run` exist but are not listed |
| 11 | `PROJECT_STATUS.md:14` 1,043 test methods | source has 1,078 attributed methods in this tree |
| 12 | `RepairEscalationService.cs:30-31` "the reset is one CLI flag away" | the CLI refuses it with exit 2 |
| 13 | `ScheduleService.cs:269-273` "the profile has been validated against the catalog" | validation happens only at execution (`RunbookService.cs:242-249`) |
| 14 | `JsonStore.cs:56-61` "roughly thirty places … bare `File.WriteAllText`" | 14 call sites across 13 files |

Two of these are AGENTS.md honesty-rule violations in their own right: #7 (a capability shipped as unreachable
while named as a sacred guarantee) and #6 (a capability counted as shipped that cannot be invoked).

---

## 7. Deliverables in this audit set

| Document | Contents |
|---|---|
| [AUDIT_REPORT.md](AUDIT_REPORT.md) | this file |
| [FEATURE_GAP_ANALYSIS.md](FEATURE_GAP_ANALYSIS.md) | implemented / unreachable / missing inventory, gap categories, candidates worth adding |
| [SECURITY_REVIEW.md](SECURITY_REVIEW.md) | safety-boundary evidence, threat findings with severity, the residuals |
| [UX_REVIEW.md](UX_REVIEW.md) | UI structure, defect list, recommended visual direction |
| [IMPROVEMENT_ROADMAP.md](IMPROVEMENT_ROADMAP.md) | P0–P4 roadmap with the fields requested |
| [RELEASE_READINESS.md](RELEASE_READINESS.md) | what is verified, what is not, and the gates to release |

---

## 8. Method note

Everything above was established by reading source. Where a claim could not be tested here it is marked
unverified rather than asserted. No existing source file was modified by this audit; the in-flight work in the
tree predates it and is reported on, including its defect.
