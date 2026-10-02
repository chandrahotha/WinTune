# WinTune — Editions and Feature Status

Source of truth for what each edition contains and what has actually been built.

**Governing document:** [`../WinTune_Master_Product_Feature_Tier_Plan.md`](../WinTune_Master_Product_Feature_Tier_Plan.md)

This file records **reality**, not intention. Where the plan describes a capability that is not built, this
document says so.

---

## The product promise

> **DIAGNOSE → EXPLAIN → REMEDIATE → VERIFY → RECORD**

Every capability in every edition exists to serve that chain. Anything that does not is out of scope, which is why
WinTune has no registry cleaner, no "PC boost" mode and no miracle performance claims.

---

## Edition ladder

| Tier | Edition | User | Model | Status |
|---|---|---|---|---|
| 1 | **WinTune Community** | Individual, enthusiast, student | $0, Apache-2.0 | **Shipping** |
| 2 | **WinTune Pro** | Power user, developer | $49 one-time, current major generation | **Shipping** (core complete) |
| 3 | **WinTune Technician** | IT technician, consultant, repair shop, MSP | ~$149–249 per technician/year | **Not built** — license SKU defined |
| 4 | **WinTune Enterprise** | IT department, multi-site | Annual, endpoint/site based | **Not built** — design only |

The progression is **one PC → one power user → many customer PCs → organisational fleet**.

---

## Edition 1 — WinTune Community

### Built and verified

| Area | Operations |
|---|---|
| Diagnostic | Full system check, system health, performance bottlenecks, hardware and PnP, network, Windows services, recent errors, startup inventory, Defender and firewall, power and battery, peripherals |
| Cleanup | Safe cache cleanup, deep component cleanup, Recycle Bin, browser caches, developer caches, Docker safe prune |
| Repair | DISM + SFC, Windows Update store repair, DNS/DHCP internet repair, audio, Bluetooth, print spooler |
| Storage | Drive capacity analysis, media-aware drive optimization |
| System | Battery report |

**31 Community operations**, all invokable from the cockpit, the CLI and a runbook.

### Not built

The master plan lists ~67 Community capabilities. The following are specified but **not implemented**, and are
not counted anywhere:

BSOD and crash-dump diagnostics · WHEA hardware error diagnostics · Windows support/EOL status ·
Windows Update health detail · Scheduled task inventory · services inventory (running/stopped with publisher) ·
folder size analysis · storage reliability and SMART reporting · WSL footprint analysis · virtualization disk
analysis · hibernation-file and `Windows.old` analysis · Secure Boot / TPM / BitLocker / UAC posture ·
local administrator inventory · CPU power and thermal warnings.

These are genuine gaps. Most are inventory queries and are the natural next block of work.

### Never gated, in any edition

1. The safety engine: path allowlist, canonical path validation, reparse and junction protection, UAC boundary.
2. Zero telemetry. No analytics, no tracking, no advertising.
3. **Core operation requires no cloud service and no account.** Network-dependent functions are optional and
   explicitly visible.
4. All base diagnostic and repair operations.
5. JSON, HTML and TXT reporting, plus the five-question operation report.
6. The no-registry-cleaner philosophy.
7. No nag screens and no crippling of the Community edition.
8. Operation transparency — the user can always see what an operation would do before it does it.

These are enforced in code paths that no licence check guards. `SafetyBoundaryTests` and
`ServiceContainerIntegrationTests` assert it, so putting one behind the gate fails the build.

---

## Edition 2 — WinTune Pro

### Built and verified

| Capability | Where |
|---|---|
| Silent CLI and headless execution | `ProCliService`, `App.OnStartup` |
| Documented exit codes and JSON output | `ExitCodes`, `--json` |
| JSON runbook profiles and batch queues | `RunbookService`, `OperationCatalog` |
| Windows Task Scheduler integration | `ScheduleService` |
| Custom cleanup targets (guarded) | `CustomCleanupService` |
| Cross-root duplicate scanning | `AdvancedDedupService` |
| PDF executive reports | `PdfReportService`, `PdfDocument` |
| Performance snapshots | `BenchmarkService` |
| Machine baseline and anomaly detection | `BaselineService` |
| History export (CSV, JSON) and report diff | `HistoryExportService` |
| Report signing (tamper-evident) | `ReportSigningService` |
| Offline licence for four editions | `ProLicensingService` |

**8 Pro operations and 13 Pro platform capabilities**, all tested.

### Specified but not built

Conditional execution and maintenance windows · reboot coordination and resume-after-reboot workflows ·
configuration change detection · trend charts · recurring-error detection · application lifecycle
(inventory, updates, uninstall, leftovers — 16 features, the single largest gap in the product) ·
privacy inspection and cookie review · repair escalation persistence and rollback journal ·
recovery-environment and Safe Mode guidance · crash-dump triage · storage growth trends · WSL footprint.

---

## Editions 3 and 4 — not built

**Technician** and **Enterprise** exist as licence tiers in the code (`ProTier.Technician`, `ProTier.Enterprise`)
so a key issued for either unlocks the tier ordering correctly. **No capability is implemented for either.**

This is deliberate. Both are multi-machine products: they need identity, trust between hosts, and a control
plane, which is a different kind of software from a local-first desktop tool. Building them speculatively would
mean shipping something untested, or weakening the offline promise to make fleet work convenient.

See [`../plans/003-enterprise-tier.md`](../plans/003-enterprise-tier.md), including the list of features that
should **not** be built and why.

---

## Deliberate deviations from the plan

| Plan | Shipped | Why |
|---|---|---|
| Local SQLite operation history (Pro #13) | Append-only JSONL plus CSV/JSON export and diff | A database introduces a binary format to migrate and back up, and the dataset is small enough that a linear read is not the bottleneck. The capability is delivered; the storage engine is not. |
| Pro pricing "current major generation" | `Version` 0.1.0 | Version scheme is per-edition and the commercial page states the generation explicitly. |
| Report signing via asymmetric keys (Technician #36) | HMAC-SHA256 | An asymmetric key is required before a customer's own tooling can verify a report. Until then the documentation says **tamper-evident**, not third-party verifiable. |

---

## Terminology the product does not use

Per the master plan's honesty requirements:

| Do not say | Say |
|---|---|
| "100% offline" | "Core operation requires no cloud service and no account." |
| "Roadmap vote" as a feature | A customer benefit, not a feature slot. |
| "Extended legal indemnification" as a feature | A negotiated contract term, reviewed by counsel. |
| "Lifetime Enterprise updates" | "Annual Enterprise software entitlement and updates during an active subscription." |
| "HMAC report signing" | "Cryptographic report signature with local verification." Not suitable for third-party attestation. |
| "SMART failure prediction" | "Storage health indicators, historical trends and risk signals." |
| "Your PC is 87/100 healthy" | A status band — Healthy, Attention, Warning, Critical — with the evidence shown. The numeric health score was removed. |
| "Operation failed" | What failed, why, what changed, whether it rolled back, and the next action. |
| "makes your PC 40% faster" | The measured change, with the before and after values. |

---

## Licensing, honestly

Keys are HMAC-verified on the local machine. No account, no activation server, no phone-home, so activation
works on an air-gapped machine and no outage can lock a customer out.

**The signing secret ships in the binary, so the gate is tamper-resistant, not tamper-proof.** That is the
deliberate cost of having no server, and it is exactly why the sacred rules are enforced structurally rather
than left to the licence check to uphold.