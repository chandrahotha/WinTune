# WinTune — Improvement Roadmap

Priorities: **P0** critical security/data-loss/correctness · **P1** reliability, compatibility, function ·
**P2** high-value features and UX · **P3** advanced Pro/Technician · **P4** long-term/strategic.

Every item carries: current status · why it matters · user benefit · complexity · risk · dependencies ·
affected files · approach · required tests · edition recommendation. **No feature bloat** — items exist because
they make the chain diagnose → explain → remediate → verify → record complete.

---

## P0 — Must fix before this tree is trusted

### P0-1. Stop `PrunePreviousReports` deleting anything it did not write

| | |
|---|---|
| **Current status** | **Live defect, introduced by in-flight work.** Prune deletes all `.json/.html/.txt/.log` in a now user-selectable directory (`ReportService.cs:45-67`, `SettingsService.cs:171-234`). Also silently destroys `report-manifest.json` and `evidence-*.txt`. |
| **Why it matters** | User data loss. A settings feature must never widen a destructive path. |
| **User benefit** | Pointing reports at `Documents` stops erasing notes and config. |
| **Complexity / risk** | Low / Low. Deleting code is the safest change available. |
| **Dependencies** | none |
| **Affected files** | `Services/ReportService.cs`; `Services/SettingsService.cs`; `MainViewModel.cs:1278` |
| **Approach** | Prune only files WinTune wrote, identified by an internal naming convention, and only inside a WinTune-owned subdirectory of the configured location. Refuse a reports directory that is populated and foreign. |
| **Required tests** | A seeded foreign file survives a save; a signed manifest survives a later save; the refuse path reports a next action. |
| **Edition** | Community — a safety defect is never gated. |

### P0-2. Make the history import transactional and resumable

| | |
|---|---|
| **Current status** | Non-transactional per-row import; a partial failure permanently strands the rest (`HistoryService.cs:177-221`, `Repository.cs:368-392`). |
| **Why it matters** | Permanent silent history loss on a one-time upgrade path. |
| **User benefit** | An upgrade never loses past maintenance records. |
| **Complexity / risk** | Medium / Low — additive. |
| **Dependencies** | none |
| **Affected files** | `Services/HistoryService.cs`; `Data/Repository.cs` |
| **Approach** | One transaction for the whole import; persist the last-imported offset in the `settings` table so a relaunch resumes rather than skips. |
| **Required tests** | Inject a mid-import failure; relaunch; assert the remainder is imported and no row is duplicated. |
| **Edition** | Community. |

### P0-3. Fix "query failure reads as a machine finding" in seven services

| | |
|---|---|
| **Current status** | 8 sites where a failed query is indistinguishable from "nothing found" (`StorageHealthService.cs:247`, `StorageService.cs:26,77`, `CrashDiagnosticsService.cs:222`, `RecoveryService.cs:191`, `UpdateHealthService.cs:220`, `DockerService.cs:53`, `StartupService.cs:166`, `SecurityPostureService.cs:349`). |
| **Why it matters** | The BUG-001/BUG-021 inversion, which the product already fixed twice and still has eight times over. |
| **User benefit** | "Not running" becomes true; "could not be read" stops lying. |
| **Complexity / risk** | Medium / Low. |
| **Dependencies** | none |
| **Affected files** | the eight files above; `Services/VerifyService.cs:200-201` (reports a pass it did not measure) |
| **Approach** | Distinguish `Failed` from `Empty` at every site using the `QueryOutputStatus` vocabulary `PowerShellJson` already provides; emit an `unknown` finding rather than a negative one. |
| **Required tests** | A static guard per service, mirroring `PowerShellParsingTests`, asserting each read has a failure branch; a source scan for the specific `if (!result.Success) return 0` shape. |
| **Edition** | Community. |

### P0-4. Decide, in code, about the integrity-check claim

| | |
|---|---|
| **Current status** | `Database.cs:24-26` claims the file is integrity-checked; no check exists. |
| **Why it matters** | A durability claim the code cannot back is exactly what `AGENTS.md` forbids. |
| **Complexity / risk** | Low / Low (delete the comment) or Medium / Medium (add `quick_check` and decide the consequence). |
| **Approach** | Prefer removing the claim in this pass; a check is a separate, designed decision. |
| **Required tests** | whichever branch is chosen, an assertion that the comment matches the code. |
| **Edition** | Community. |

---

## P1 — Wire what was built, and fix the records that lie

### P1-1. Give `evidence-explain` an input path

| | |
|---|---|
| **Why it matters** | A finished, ungated, tested feature with no way to be asked. `SetQuestion` has no caller (`EvidenceExplainService.cs:39`). |
| **Complexity / risk** | Low / Low |
| **Approach** | Add `--ask "<question>"` to the CLI and an ASK panel in the FINDINGS tab; route through the existing operation so the contract, preview rules and audit still apply. |
| **Tests** | the 30-case harness's questions become reachable from the surface; refusal still names unaccounted terms. |
| **Edition** | **Pro** — but the first 10 local questions free, because refusing to explain your own machine is crippling. |

### P1-2. Invoke the five-question report on every completed run

| | |
|---|---|
| **Why it matters** | Named a never-gated sacred rule in `AGENTS.md:41`; `ReportNarrativeService.Compose` has no caller. |
| **Approach** | Compose after `ReportService.Save`; render into the HTML report and the TXT summary at every redaction level already supported. |
| **Tests** | a run produces all five questions answered; redaction levels asserted; no gate consults the licence. |
| **Edition** | Community — sacred rule. |

### P1-3. Surface the ten unreachable capabilities

Dedup catalog entry · `FleetAggregationService.{Serialize,Redact,CompareAsync}` · `SupportBundleService.BuildAsync`
· certificate write · report diff · signed-report verification · runbook conditions & deferral.
Complexity Low each; risk Low; approach "wire the existing method through a catalog operation". Edition varies:
**verification, certificate and audit surfaces Pro/Technician; runbook conditions Pro.**

### P1-4. Report-prune retention policy

| | |
|---|---|
| **Why it matters** | 10 unbounded stores, including `repair-journal.jsonl`, four report families and `SoftwareDistribution.failed-*`. |
| **Approach** | One retention object: keep N most recent per family, a max age, and a documented default; apply to the report directory, journal, certificates, evidence answers and the failed-store backups. |
| **Tests** | growth is bounded; a prune never touches a foreign file. |
| **Edition** | Community. |

### P1-5. Make `CustomCleanupService`'s persistence fail-loud and atomic

| | |
|---|---|
| **Why it matters** | A corrupt `custom-targets.json` reads as an empty list with no failure flag, and it drives deletion decisions. |
| **Approach** | Move to `JsonStore`; surface `ReadFailed` as a finding. |
| **Edition** | Community. |

### P1-6. Close the two verification asymmetries

`VerifyService.cs:51-55` runs DISM verification unelevated while the repair ran elevated; `:200-201` reports a
pass it did not measure. Approach: match the elevation of the thing being verified, and return
`NotConfirmed` when a measurement could not be taken. Edition Community.

---

## P2 — High-value features and UX

### P2-1. System Snapshot and comparison — the recommended signature feature

| | |
|---|---|
| **Why it matters** | Completes `record` in the product promise; "ran maintenance" becomes "here is what changed". |
| **Complexity / risk** | Medium / Low — every input already exists (`DeviceService`, `SystemInventoryService`, `WindowsServiceHealthService`, `StartupService`, `AppInventoryService`, `StorageService`, `StorageHealthService`, `NetworkConfigurationService`, findings). |
| **Approach** | `SnapshotService` composing those into one record; `snapshot-capture` and `snapshot-compare` **read-only** catalog operations; storage beside history with the P1-4 policy. State explicitly that a snapshot is an observation, not a restore promise. |
| **Tests** | two captures produce a diff; a missing subsystem is reported unknown, not "unchanged"; nothing in the path can delete. |
| **Edition** | **Pro** — compare across machines Technician. Capture free. |

### P2-2. Accessibility and DPI completion

Access keys on all six tabs and the five unnamed buttons; keyboard focus on the activity feed and search boxes;
live regions on lists and empty states; `FitToWorkingArea` on both secondary windows. Complexity Low; risk Low;
unverified until Windows QA. Edition Community.

### P2-3. Style consolidation and the type scale

One button template with a `Chrome` parameter; shared tone converter; consolidate 82 font sizes onto the 5-value
scale; remove the one literal colour in a view (`MainWindow.xaml:702`); delete the dead VM properties and the
`ConsoleLines` collection that nothing binds. Complexity Medium; risk Low.

### P2-4. Window geometry persistence

Persist size, position and splitter in `ui-preferences.json`. Complexity Low. Edition Community.

### P2-5. Recycle-bin analysis and thumbnail-cache review

Both are plan items; both inventory-only; both must stay read-only until a preview and verifier exist.

---

## P3 — Advanced capability

### P3-1. Runbook conditional execution and reboot deferral, actually reachable
Parse `conditions` and `deferIfRebootPending` (`RunbookService.cs:162` currently drops them) and expose them in
the schema and `--describe`. Complexity Low; risk Low (fail-closed today); edition Pro.

### P3-2. Technician: machine profile → snapshot → certificate chain
Join the three unreachable Technician pieces into one workflow: capture a snapshot, run a profile, write the
certificate, verify it. Complexity Medium; edition **Technician**.

### P3-3. Signed-report verification in the cockpit
Complexity Low; edition Pro.

---

## P4 — Strategic / long-term

| Item | Note |
|---|---|
| Localization | Recommended decision: record "not implemented, revisit on first local demand" rather than build. A truthfulness-first product should not ship a half-translated string table. |
| Remote/fleet execution | `docs/FEATURE_TIERS.md:157` records WinRM/remote repair as not built. Correct decision — it would move the product off local-first. |
| Enterprise edition | Design only today (`FEATURE_TIERS.md:234`). Fine. |
| MSIX / Store | Unvalidated (`docs/MSIX.md`). Only pursue after desktop QA. |
| Cross-machine publish reproducibility | Not claimed today; leave it that way. |

---

## Recommended sequence

```
week 1   P0-1 … P0-4                     (safety and truthfulness; all testable on Linux)
week 2   P1-1 … P1-3                     (wire what exists; no new architecture)
week 3   P1-4 … P1-6, P2-2 … P2-4        (retention, verification, accessibility, style)
week 4-5 P2-1 System Snapshot            (the signature feature)
week 6   Windows desktop QA              (docs/QA_MATRIX.md, 50 items, Win10 + Win11)
week 7   release.yml first execution, watched
```

**Rule for every item above:** inspect the existing code first, reuse `OperationEngine`, the catalog and the
safety engine, and add a test. No parallel operation engine, no destructive path from the UI, CLI or scheduler
that bypasses the contract, and no weakening of approval, governance, verification or rollback.
