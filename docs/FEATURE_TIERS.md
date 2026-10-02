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
| Diagnostic | Full system check, system health, performance bottlenecks, hardware and PnP, network, Windows services, recent errors, startup inventory, Defender and firewall, power and battery, peripherals, **bug check and application crash history**, **WHEA hardware error history**, **Windows Update health**, **Windows build support status** |
| Cleanup | Safe cache cleanup, deep component cleanup, Recycle Bin, browser caches, developer caches, Docker safe prune |
| Repair | DISM + SFC, Windows Update store repair, DNS/DHCP internet repair, audio, Bluetooth, print spooler |
| Storage | Drive capacity analysis, media-aware drive optimization, **disk health indicators and system storage footprint** |
| System | Battery report |

**39 Community operations**, all invokable from the cockpit, the CLI and a runbook.

The four crash and support diagnostics distinguish a kernel bug check from an
application crash and from an unexpected shutdown, even though Windows records all
three under event id 1001. A single combined count would be a confident number
that means nothing. WHEA events are grouped by component so a repeated fault reads
as repeated, and are reported as fault evidence rather than a failure prediction.

### Not built

The master plan lists 67 Community capabilities. **52 are built.** The following 15 are specified but **not
implemented**, and are not counted anywhere:

| Plan item | Note |
|---|---|
| Volume / filesystem information | Capacity is reported; filesystem-level detail is not |
| Folder size analysis | Per-folder totals, as distinct from the large-file and duplicate scans |
| Free-space threshold detection | Capacity is reported; no user-configurable threshold fires a finding |
| Storage pressure alerts | Follows from threshold detection |
| Delivery Optimization cache cleanup | The update cache is handled; the DO store is not |
| Proxy diagnostics | Network repair covers DNS/DHCP; proxy and WinHTTP are not inspected |
| WinHTTP diagnostics | As above |
| Microsoft Defender signature age | Defender on/off is reported; the age of the last signature update is not |
| Important security exceptions | Control states are reported; a curated exception list is not |
| Security-related Event Log findings | The general error log is read; security events are not filtered separately |
| Charge/discharge history | Battery health and wear are reported; the history is not |
| Sleep / hibernate configuration | The hibernation file's size is reported; the sleep configuration is not |
| `powercfg` diagnostic report | The power plan is reported; a full sleep-study report is not produced |
| CPU power-related warnings | Not implemented |
| Thermal information where available | Disk temperature is reported; CPU and GPU thermal data is not |

Every one of these is an inventory query except the Delivery Optimization cleanup. None is a safety-relevant
change, so none is blocking a release.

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

## How the operation contract is enforced

Every state-changing operation runs through `OperationEngine`, from the cockpit, the CLI and runbooks alike.
The guarantees are properties of the engine rather than of each service:

1. **Preconditions** are checked before execution, and a check that throws counts as unmet. Real environment
   checks are registered for the destructive operations — Docker installed, a browser profile present, a
   developer cache detected, custom targets registered, the update cache and spooler service present, and no
   pending reboot before a deep cleanup. Each refuses the operation up front rather than letting it start and
   report a confusing partial result.
2. **Preview is mandatory above `Safe`.** A `Destructive` or `Critical` operation with no preview implementation is
   refused, not run. The preview the user approves is passed into the engine, so consent attaches to the exact set
   of paths that was shown rather than a second enumeration taken moments later.
3. **Verification gates the word "fix".** A result claiming `Fixed` without a registered verification step is
   downgraded to `PartialSuccess`.
4. **Rollback support is declared before the operation runs**, not discovered afterwards.

The cockpit resolves operations by catalog id. It previously matched on-screen labels against catalog display
names, and a label that had drifted made the lookup fail into "nothing to confirm, continue" — which left deep
cleanup, DISM/SFC repair, Windows Update store repair and print spooler reset reachable with no confirmation
against a real enumeration. `reset-network` is declared escalation-only and is not offered as a direct action.

Preview measurement is capped so a large cache tree cannot outlast the interface. When the cap is reached the
preview says the size is a lower bound; a truncated count is never presented as a total.

---

## Deliberate deviations from the plan

| Plan | Shipped | Why |
|---|---|---|
| Local SQLite operation history (Pro #13) | Append-only JSONL plus CSV/JSON export and diff | A database introduces a binary format to migrate and back up, and the dataset is small enough that a linear read is not the bottleneck. The capability is delivered; the storage engine is not. |
| Pro pricing "current major generation" | `Version` 0.1.0 | Version scheme is per-edition and the commercial page states the generation explicitly. |
| Report signing via asymmetric keys (Technician #36) | HMAC-SHA256 | An asymmetric key is required before a customer's own tooling can verify a report. Until then the documentation says **tamper-evident**, not third-party verifiable. |
| License issuance as an operator tool | Internal `LicenseKeyIssuer` | The shipped product's public API exposes no way to mint a key. The signing secret still ships and verification is still symmetric, so a key is tamper-evident rather than tamper-proof. The upgrade to asymmetric signing — product carries a public key, issuance moves to a tool that is not shipped — is confined to that one type and is required before Technician or Enterprise sales. |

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