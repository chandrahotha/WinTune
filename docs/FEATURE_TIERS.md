# WinTune — Editions and Feature Status

Source of truth for what each edition contains and what has actually been built.

**Governing document:** [`../WinTune_Master_Product_Feature_Tier_Plan.md`](../WinTune_Master_Product_Feature_Tier_Plan.md)

This file records **reality**, not intention. Where the plan describes a capability that is not built, this
document says so.

> **Current build note (2026-10-30):** `main` includes the production-hardening pass. The operation counts and
> edition status below are current, but the Windows test suite and `QA_MATRIX.md` have not been executed after
> that pass. Verification evidence and remaining gates are in [`../PROJECT_STATUS.md`](../PROJECT_STATUS.md).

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
| 2 | **WinTune Pro** | Power user, developer | [TO CONFIRM] one-time, current major generation | **Shipping** (core complete) |
| 3 | **WinTune Technician** | IT technician, consultant, repair shop, MSP | [TO CONFIRM] | **Implemented; not sold** — 14 operations and the license gate exist |
| 4 | **WinTune Enterprise** | IT department, multi-site | Annual, endpoint/site based | **Not built** — design only |

The progression is **one PC → one power user → many customer PCs → organisational fleet**.

---

## Edition 1 — WinTune Community

### Built and verified

| Area | Operations |
|---|---|
| Diagnostic | Full system check, system health, performance bottlenecks, hardware and PnP, network, Windows services, recent errors, startup inventory, Defender and firewall, power and battery, peripherals, **bug check and application crash history**, **WHEA hardware error history**, **Windows Update health**, **Windows build support status**, **BitLocker/Secure Boot/TPM/UAC posture**, **scheduled task inventory**, **service inventory**, **proxy and WinHTTP configuration**, **malware definition freshness**, **security-relevant events**, **battery charge history**, **sleep and Fast Startup configuration**, **CPU thermal readings** |
| Cleanup | Safe cache cleanup, deep component cleanup, Recycle Bin, browser caches, developer caches, Docker safe prune |
| Repair | DISM + SFC, Windows Update store repair, DNS/DHCP internet repair, audio, Bluetooth, print spooler |
| Storage | Drive capacity analysis, media-aware drive optimization, **disk health indicators and system storage footprint**, **volume, folder size and free-space pressure** |
| System | Battery report |
| Pro — reporting | **analytics-trends** (metric trends, recurring faults, storage growth) |
| Pro — applications | **app-inventory, app-update-scan, app-removal-list, app-uninstall-plan, app-uninstall** |
| Pro — automation | **maintenance-policy-show, maintenance-policy-set, reboot-status, deferred-work-clear** |
| Pro — privacy | **browser-privacy, data-posture** |
| Pro — recovery | **recovery-readiness, repair-dependencies, repair-journal** |
| Pro — evidence | **evidence-explain, evidence-corpus-report** |
| Technician — security | **package-verify, publisher-list, signed-runbook-list** |
| Technician — machines and templates | **machine-inventory, machine-selection** |
| Technician — fleet and batches | **fleet-aggregate, fleet-compare, batch-plan** |
| Technician — client reporting | **remediation-certificate** |
| Technician — governance | **operation-governance, approval-policy** |
| Technician — evidence and visits | **support-bundle-inventory, checklist-inventory** |
| Technician — hardware lifecycle | **hardware-lifecycle** |

**46 Community operations**, all invokable from the cockpit and the CLI. One of them — `reset-network` — is
escalation-only, so the CLI and a runbook refuse it and it can run only as a level on the repair ladder after a
diagnosis justifies it. That is the one exception to the rule above, and it is the rule, not a defect: a system
reset is the strongest repair in the catalog and must never be first-line.

The four crash and support diagnostics distinguish a kernel bug check from an
application crash and from an unexpected shutdown, even though Windows records all
three under event id 1001. A single combined count would be a confident number
that means nothing. WHEA events are grouped by component so a repeated fault reads
as repeated, and are reported as fault evidence rather than a failure prediction.

### Not built

The master plan lists 67 Community capabilities. **63 are built.** The following 4 are specified but **not
implemented**, and are not counted anywhere:

| Plan item | Note |
|---|---|
| Important security exceptions | Control states are reported; a curated, ranked list of exceptions is not. Deliberately deferred — an exception list that ranks itself above its evidence would be a claim WinTune cannot support |
| `powercfg` diagnostic report | The power plan, sleep timeouts and thermal readings are reported; a full sleep-study report is not |
| CPU power-related warnings | Not implemented. No reliable source exists on most desktops, and this would otherwise duplicate the thermal reading |
| Thermal information where available | Disk temperature is reported; CPU temperature is reported from ACPI thermal zones when the firmware exposes one, advisory only above 85 °C. GPU thermal data is not |

Every one of these is an inventory query. None is a safety-relevant change, so none is blocking a release.

An earlier version of this file listed **Delivery Optimization cache cleanup** as the fifth unbuilt capability and
as "the only one of the five that changes anything". **It is built.** `cleanup-safe` and `cleanup-deep` both run the
`DELIVERY_CACHE` target — registered as `OperationRisk.Safe` in `CleanupService.GetSafeTargets`, executed by
`CleanSafeAsync` and by `DeepCleanupAsync`, with its root on `FileSafety`'s approved-cleanup allowlist. The earlier
entry was a claim about the code that the code had already overtaken.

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

**25 Pro operations and 14 Technician operations, all covered by the test suite.** The Windows execution of
that suite is still pending for the 2026-10-30 hardening pass.

### The evidence engine

`evidence-explain` answers a question from the documentation compiled into the build and writes the answer to a
report with a citation on every sentence — or refuses, in words, when no passage accounts for the terms asked. `evidence-corpus-report` reports what is in the corpus and checks that
every passage still hashes to the value recorded when it was ingested.

The design constraint that shapes it: **retrieval is not authority.** The engine can read and quote. It cannot run
an operation, choose one, or change what any operation declares about its own risk, privilege or rollback, and
tests fail if a method capable of any of those is added.

Three consequences worth stating plainly:

- **It cannot invent an answer.** Every sentence offered is a verbatim quotation of a stored passage, and a test
  asserts that across a range of questions. When nothing matches, the verdict is `UNKNOWN` and no sentences are
  offered at all — not a paraphrase, not a summary, not a plausible gap-filler.
- **Retrieved text is data, never instruction.** A passage that reads like a directive is quoted and *marked*
  `[FLAGGED]` rather than silently dropped. Dropping it would teach an attacker which words to avoid, and it would
  leave a reader unable to distinguish "absent" from "withheld".
- **Imported evidence is not first-party.** Trust is stored per passage and reported in the citation. The product's
  own documentation ships inside the executable, so it cannot be edited on disk between runs; anything imported
  from outside is recorded as untrusted and is never presented as the product speaking.

There is no generative model in the shipped path. Extraction is deterministic and offline, so the citation is a
promise rather than a hope.

### Specified but not built

Browser cleanup for extensions · remote execution (WinRM, remote inventory, remote repair jobs) · local
network discovery · multi-machine scanning and remote batch remediation · WSL footprint · a generative model.

**Application extension removal is a deliberate non-goal, not an unbuilt plan item.** The privacy inspector
enumerates and classifies extensions in Edge, Chrome, Brave and Firefox, and reports broad host access with the
evidence it read — permissions as recorded, never judged. It removes nothing, and that is a decision rather than a
gap: an extension directory is a browser's own state, not a rebuildable cache, so it sits outside `FileSafety`'s
approved cleanup roots; deleting one while the browser runs corrupts that profile; and a "disable" path would have
to write into each browser's private preferences store. A removal operation could not carry an honest verifier —
`OperationEngine` requires one before the word "fix" may be used — so the capability is declined rather than
shipped without proof. The user's next action names the browser's own extension settings, which is the surface that
actually owns this state.

Several items that once appeared in this list are now implemented and are listed under the Technician edition
below: the approved operation library, organization exclusions, incident attachments, fleet aggregation,
remediation certificates, policy templates, technician notes and the client-ready redacted certificate. The
deliberately unbuilt Enterprise set is recorded in the master plan.

---

## Edition 3 — Technician, partially built

`ProTier.Technician` is a real tier with real work behind it, not a placeholder. What exists:

| Area | Implementation |
|---|---|
| Signed operation packages | `PackageTrustService` — ECDSA P-256, SHA-256 |
| Trusted publisher list | `PackageTrustService.ReadStore` |
| Local trust store | `%LOCALAPPDATA%\WinTune\trusted-publishers.json` |
| Operation signature validation | `PackageTrustService.Verify` |
| Tamper detection | payload-hash binding plus signature check |
| Signed runbooks | `SignedRunbookRunner` |
| Machine labels and profiles | `MachineProfileService` |
| Reusable maintenance profiles and policy templates | `MachineProfileService.SaveTemplate` |
| Fleet JSON aggregation, machine comparison, offline export | `FleetAggregationService` |
| Remediation certificate, redacted customer report | `ReportingCertificateService` |
| Client-ready redaction | `FleetAggregationService.Redact` |
| Execution approval policy, privileged-operation audit, technician identity | `ExecutionApprovalService` |
| Approved operation library, organization exclusions | `OperationGovernanceService` |
| Support bundle, evidence timeline | `SupportBundleService` |
| Maintenance checklists, incident attachments | `IncidentService` |

**Fourteen operations: `package-verify`, `publisher-list`, `signed-runbook-list`, `machine-inventory`,
`fleet-aggregate`, `fleet-compare`, `remediation-certificate`, `operation-governance`,
`approval-policy`, `support-bundle-inventory`, `checklist-inventory`, `batch-plan`, `machine-selection`,
`hardware-lifecycle`.** All are read-only. The catalog is the authoritative count; see
[`OPERATION_CATALOG.md`](OPERATION_CATALOG.md).

A remediation certificate states what was observed and what was done, and prints what it
does **not** claim: not a health score, no prediction, no hardware-failure claim, not an
independent audit. There is no code path that produces "all clear". An operation waiting on a
restart is recorded as *not done* rather than as work with a footnote, because the operation
model already puts reboot ahead of the success kinds and a handover document must not
reintroduce that ambiguity in prose.

The approval gate is two-phase rather than two clicks: the preview is enumerated, its
fingerprint is approved, and the same fingerprint must return at execution. Approving by
operation name would let the set of paths shown differ from the set acted on. Grants are
single-use, expire, and are clamped to an hour whatever the policy file says — there is no
permission store here, so a reusable grant would be a standing permission with nothing to revoke
it. An unreadable policy **refuses** operations needing approval rather than degrading to "no
policy", and approval cannot be taken anonymously.

Governance excludes rather than merely approves: an operation on both lists is excluded, and
restricting use to approved operations is opt-in and stated rather than discovered — with an
empty approved list it means nothing is permitted. The engine enforces both the exclusion and
`RestrictToApproved` for every entry point (cockpit, CLI, runbook and scheduled task), including
operations that have no preview. Approval is therefore not conditional on a preview existing.

A support bundle is assembled from an explicit allowlist, never by copying the data folder,
and its manifest lists what was skipped as well as what was collected.

These use **asymmetric** signatures, which the plan requires for anything needing third-party verification. The
edition key cannot do this job: it is a shared secret that ships inside every binary, so anyone holding the binary
can mint a valid one. It is adequate for a licence, where WinTune is the only interested party. It is not adequate
for a runbook that arrives from a colleague and then runs as administrator.

What is **not** built: the parts that need a second machine at runtime. Remote execution, WinRM, remote
inventory, remote repair jobs, network discovery, and parallel batch remediation. Local data handling
for several machines is built; making WinTune *reach* those machines is not, and that needs identity and
trust between hosts, which is a different kind of software from a local-first desktop tool. Building it
speculatively would mean shipping something untested, or weakening the offline promise to make fleet work
convenient.

Adding trust or revoking a publisher is state-changing and needs arguments the catalog signature does not carry,
so it is exposed through the service rather than as a catalog operation. Those two methods are tested; they are
not yet wired to a command.

---

## Edition 4 — Enterprise, not built

`ProTier.Enterprise` exists so a key issued for it unlocks the tier ordering correctly. **No capability is
implemented for it.**

This is deliberate, for the same reason as the multi-machine part of Technician.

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
| Report signing via asymmetric keys (Technician #36) | HMAC-SHA256 | An asymmetric key is required before a customer's own tooling can verify a report. Until then the documentation says **tamper-evident**, not third-party verifiable. Signed *operation packages* already use ECDSA P-256, so the pattern exists; report signing is the one place still on the shared secret. |
| License issuance as an operator tool | Internal `LicenseKeyIssuer` | The shipped product's public API exposes no way to mint a key. The signing secret still ships and verification is still symmetric, so a key is tamper-evident rather than tamper-proof. The upgrade to asymmetric signing — product carries a public key, issuance moves to a tool that is not shipped — is confined to that one type and is required before Technician or Enterprise sales. |
| Restore point creation before destructive operations | Best-effort, reported when it fails | `SafetyService.TryCreateRestorePointAsync` does not block the operation when a restore point cannot be made. Blocking would turn a working cleanup into a refusal on a machine with System Restore switched off, so the failure is surfaced instead. |
| Restore point enumeration in recovery readiness | Needs elevation; reported as unknown | `Get-ComputerRestorePoint` returns nothing rather than failing when it lacks rights. Counting that silence reported "no restore points" on a machine that may have several, so the count now carries a readability flag and the unreadable case says it cannot say. |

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
---

## Robustness

### Persisted state is versioned and written atomically

Every JSON file this product writes goes through `JsonStore`, which wraps the document in an envelope carrying a
schema version, writes to a temporary file in the same directory and then moves it into place. A reader
therefore sees either the old file or the new one, never a half-written mixture, and an interrupted write cannot
leave a file that reads as corrupt forever.

Three read outcomes are distinguished, and the third matters most for safety:

| Outcome | Meaning |
|---|---|
| **Missing** | No file. For a policy this means defaults are a defensible answer. |
| **Corrupt** | Present and unparseable. Never treated as missing. |
| **Unsupported schema** | Written by a newer build. **Refused, not ignored** — silently discarding a file a newer version wrote would let a downgrade erase a trust store or an approval policy. |

Files written before the envelope existed are still read, so an upgrade cannot strand a trust store over a
wrapper. Enums are persisted by name, because several of these files are meant to be legible and hand-editable,
and a file of bare integers silently changes meaning if an enum is ever reordered.

### Fail-closed reads, audited

An unreadable file must not degrade to a permissive default. Two corrections came out of this work:

- The maintenance policy returned `Unrestricted` on an unreadable file — the **permissive** default — where it
  should have returned `Closed`. A corrupt policy would have waved automated work through.
- The resume journal read an empty file as "nothing deferred". An empty journal means an interrupted write, so
  that loses the record of a run that was deferred and never resumed.

### Governance and approval are enforced in the engine

The exclusion list and the second-approval policy are checked by `OperationEngine`, not by each caller. Governance
is checked **before** preconditions and before any preview is enumerated: an excluded operation must be refused
for the reason it is excluded, and enumerating a deep-cleanup preview means walking a large part of the disk.
Approval is checked **after** the preview exists, because the grant is bound to a fingerprint of what was
actually shown — approving before enumerating would approve a name rather than a set of paths.

### PowerShell output parsing — a withdrawn claim

An earlier version of this document repeated a claim that Windows PowerShell 5.1's `ConvertTo-Json` emits
malformed JSON on large payloads. **That claim could not be reproduced.** Arrays to 20,000 items (1.9 MB of JSON)
and single strings to 60 KB all round-tripped intact on the machine it was tested on, with escaping correct
throughout. The claim is withdrawn rather than left standing.

What is guarded instead is the real risk: 21 script occurrences across 15 services embed `ConvertTo-Json`, and
nothing checked that their output still parses. Static tests now assert that no service deserialises process output
directly, that no service swallows a JSON failure silently, and that every service running a `ConvertTo-Json` script
uses the careful reader — which distinguishes malformed output from empty output, since a broken script otherwise
reports as a machine with nothing wrong.

**The migration is complete, and the ratchet is pinned empty.** Thirteen services once parsed that output by hand,
in thirteen different ways, none of which could tell a broken script from an empty result — the exact shape of
BUG-001, where a healthy machine was reported as unreadable, and of BUG-021, where a healthy machine was reported
as a query failure. Every service that runs a `ConvertTo-Json` script now reads its output through
`PowerShellJson.Read`, `PowerShellJson.Objects`, `JsonRows.ForEachRow` or `PowerShellTable`. The offenders are named
in `PowerShellParsingTests.KnownUnmigrated`, which is empty and asserted exactly: a new hand-rolled parser fails the
build on its first run, and the fix is to use the reader rather than to add a name to the list.
`StorageService.ParseJsonObjects` was the last duplicate implementation and now delegates to `PowerShellJson.Objects`.
**Known gap, closed:** none. The list above is the record of a debt that was paid, kept rather than deleted so the
guard keeps working.