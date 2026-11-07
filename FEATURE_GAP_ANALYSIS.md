# WinTune — Feature Gap Analysis

**Method:** source reading only. A capability is *implemented* only where a caller exists in production code and
the code reads real system state. Nothing below is claimed from documentation.

---

## 1. Summary

| Bucket | Count | Meaning |
|---|---|---|
| Implemented **and reachable** | ~78 services, 85 operations, 12 previews, 8 verifiers | Works today |
| Implemented **but unreachable** | **10 capabilities** | Complete, ungated, tested code with **no production caller** |
| Partially implemented | 7 | Reachable but narrower, asymmetric, or with a known missing half |
| Documented but not implemented | 5 doc claims + 6 capability areas | Doc says shipped, no code |
| Missing, worth considering | 14 candidates | Ranked in [IMPROVEMENT_ROADMAP.md](IMPROVEMENT_ROADMAP.md) |

**The single most important number in this audit is 10.** These are not missing features; they are features
that were built and never wired. One of them — the five-question operation report — is named a *never-gated
sacred rule* in `AGENTS.md:41`.

---

## 2. Implemented but unreachable — the biggest gap in the product

| Capability | Where it lives | Evidence | Blocked by |
|---|---|---|---|
| **`evidence-explain` answering a question** | `EvidenceExplainService.Ask`, `EvidenceService.Ask` | `EvidenceExplainService.cs:39` `SetQuestion` has no caller; no UI surface, no CLI flag | No input path for the question |
| **The five-question operation report** (sacred rule) | `ReportNarrativeService.Compose` | `ReportNarrativeService.cs:52`; constructed at `ServiceContainer.cs:198`, called nowhere | Never invoked after a run |
| **Cross-root duplicate scanning** (advertised Pro) | `AdvancedDedupService` | `ServiceContainer.cs:223` only; no catalog id, no caller | No catalog entry |
| **Machine profile: save reusable maintenance template** | `MachineProfileService.SaveTemplate` | `MachineProfileService.cs:160`; no caller | Not wired |
| **Fleet: serialize / redact / compare** | `FleetAggregationService.{Serialize,Redact,CompareAsync}` | `:87`, `:144`, `:299` | Only aggregate/group wired |
| **Support bundle build** | `SupportBundleService.BuildAsync` | `SupportBundleService.cs:157` | Only `InventoryAsync` wired |
| **Remediation certificate build + write** | `ReportingCertificateService.{Build,WriteCertificate}` | `:112-159`, `:184-204` | Only the readiness diagnosis is a catalog op |
| **History export report diffing** | `HistoryExportService.DiffReports` | `:102-132` | `BuildDiff` tested, `DiffReports` not called |
| **Signed report verification** | `ReportSigningService.Verify` | `:116-181` | Only `Sign` is wired |
| **Runbook conditional execution + reboot deferral** | `RunbookService` `:287-345`, `:348-373` | `:162` never parses `conditions`/`deferIfRebootPending` | JSON schema drops the fields |

**Why this matters more than a missing feature.** Each of these is a *trust* capability: evidence, narrative,
certificate, signed verification, comparison. They are exactly what distinguishes a professional diagnostics
tool from a PC cleaner. Wiring them is days of work, not months, and requires no new architecture.

**Recommended order:** `evidence-explain` input path → five-question report on run completion → report
verification → dedup catalog entry → certificate write → runbook conditions.

---

## 3. Partially implemented — reachable but narrower than it looks

| Capability | What exists | The missing half |
|---|---|---|
| Extension inventory | Chromium `manifest.json` + the new Firefox `extensions.json` reader | Chromium always reports `Enabled: true` (`BrowserPrivacyService.cs:473`); Firefox permissions read only the `permissions` key, missing `optional_host_permissions`/content scripts; **no removal path by design** (recorded as a deliberate non-goal) |
| Firefox data classification | `ChromiumDataMap` applied to Firefox | Firefox profile discovery uses the Chromium rule (`:245-264`), which only matches `*.release*` — an ESR profile yields **no** cache/history/cookie categories at all |
| Printer spooler repair | Elevated script purge (`:250-267`) + verification (`:93-101`) | The in-process `ClearQueuedSpoolFiles` (`:109-152`) bypasses `DeleteFilesUnder`'s reparse re-check and is test-reachable only |
| Component repair verification | `VerifyService.cs:49-79` re-runs DISM `/CheckHealth`) | Runs **non-elevated through `PowerShellRunner`** while the repair ran it elevated — on an unelevated host the verification fails regardless of outcome |
| Spooler verification | `VerifyService.cs:200-201` | On a queue-query failure it returns **`Success`** with "the queue could not be counted" — a failed verification reported as a pass |
| Runbook scheduling | `ScheduleService` create/remove/list | The profile name is not catalog-validated at schedule time; `:240` writes the *schedule type* into the JSON's `Profile` field |
| Report signing | `Sign` wired | `Verify` has no caller, so a signed bundle can be produced but never checked |

---

## 4. Documented but not implemented

| Doc claim | Reality |
|---|---|
| `README.md:226` safe cleanup covers "prefetch, thumbnails" | `CleanupService.cs:28-32`: USER_TEMP, CRASH_DUMPS, DELIVERY_CACHE. No prefetch/thumbnail code exists |
| `docs/CLI.md:42` exit 5 = "step skipped for licensing" | That run is `Completed` → exit 0 |
| `docs/CLI.md:13-22` commands table | Omits `--describe` and `--dry-run` |
| `FEATURE_TIERS.md:294` `SafetyBoundaryService` | Type is `SafetyService` |
| `PROJECT_STATUS.md:14` 1,043 test methods | 1,078 attributed methods in this tree |

---

## 5. Not implemented at all (verified by absence of code)

| Area | Evidence of absence |
|---|---|
| GPU diagnostics | no `Win32_VideoController` / sensor query anywhere in `src/` |
| Windows activation / edition state | no `SoftwareLicensingProduct` / `slmgr` query; `EditionID` used only for lifecycle metadata |
| Windows Search index health | `WSearch` appears only in a hardcoded service-name list (`SystemInventoryService.cs:78`) |
| Corrupted user-profile diagnosis | no `ProfileList` / `ntuser.dat` health read |
| `powercfg /sleepstudy` full report | sleep config and thermal are read; no sleep-study |
| CPU/GPU power warnings | documented as deliberately not built |
| System snapshot / before-after comparison | **entirely absent** — see §7 |

---

## 6. Gap categories, audited against the product promise

| Category | Verdict |
|---|---|
| Advanced diagnostics | **Strong** except GPU, activation, Search, profile, sleep-study |
| Advanced repair center | **Strong.** Every repair produces evidence first and verifies after; the two exceptions above are honest |
| Performance intelligence | **Strong** (bottleneck analysis, baselines, anomaly detection, trends) — anchored on no fake score (`SystemStatusService` bands, `MainViewModel.cs:82-87`) |
| Windows management center | **Strong**: software inventory, uninstall policy, startup, services, scheduled tasks, drivers/PNP, features via options, network config, storage. Missing: environment-variable inspection, power-plan switch, firewall *management* (correctly read-only) |
| Storage intelligence | **Strong**; no folder-size *visualisation*, no recycle-bin analysis op |
| Privacy & security | **Strong as inspection**, correctly avoids pretending to be an EDR |
| Application management | **Strong** incl. the validated uninstall path |
| Automation | **Strong** and engine-bound; conditions/deferral unreachable from JSON |

---

## 7. Candidates worth adding (evidence-framed, no feature bloat)

Recommendation: build **one** signature capability rather than several small ones. WinTune's identity is
*diagnose → explain → remediate → verify → record*. The missing link in that chain is **record** — a
trustworthy before/after.

### 7.1 System Snapshot (recommended P1)

Capture a read-only observation of system state, then compare a second capture after maintenance:

- **Already available, no new plumbing:** hardware/driver inventory (`DeviceService`, `SystemInventoryService`),
  services (`WindowsServiceHealthService`), startup entries (`StartupService`), installed programs
  (`AppInventoryService`), storage (`StorageService`, `StorageHealthService`), network configuration
  (`NetworkConfigurationService`), health findings (every `OperationContext` finding is already recorded with
  the run in `operation_runs`/`findings`).
- **New work:** a `SnapshotService` that composes those into one record; a `snapshot-capture` **read-only**
  catalog operation; a `snapshot-compare` read-only operation that reports added/removed/changed with evidence
  per delta; storage beside history in `%LOCALAPPDATA%\WinTune\snapshots\`.
- **Must honour:** read-only, no promise that settings can be restored (state that explicitly), retention
  policy, and the existing report/verification machinery. No destructive path.
- **Value:** turns "ran maintenance" into "here is exactly what changed", which is the thing technicians
  actually pay for.

### 7.2 Other candidates, ranked by value-per-risk

| Candidate | Value | Risk | Why it fits |
|---|---|---|---|
| Wire `evidence-explain` (a question input) | High | Low | Feature complete; one UI/CLI input path |
| Wire the five-question report on run completion | High | Low | Sacred rule currently unreachable |
| Wire signed-report verification | High | Low | Completes the tamper-evidence story |
| Snapshot comparison (§7.1) | High | Medium | The product's identity |
| Recycle Bin analysis | Medium | Low | Plan item #16; mirror `recycle-bin`'s empty op |
| Repoint `AdvancedDedupService` at a catalog entry | Medium | Low | Code exists |
| Windows Search index health | Medium | Low | Real, common, evidence-based |
| `powercfg /sleepstudy` | Low | Low | Inventory-only |
| Folder-size visualisation | Low | Medium | UI-heavy; Storage tab already lists |
| Environment-variable inspection | Low | Low | Read-only inventory |
| GPU diagnostics | Medium | Medium | Vendor sensor coverage is unreliable — must report "unknown" honestly or omit |
| Portable mode / technician multi-PC | Medium | Medium | Must not weaken licensing honesty |
| Localization | Low | High | A written "not now, revisit on trigger" decision is recommended instead |

**Recommendation:** do not build new features until the ten unreachable ones are reachable and the doc
contradictions are corrected. The product already claims more than it executes; that is the gap.
