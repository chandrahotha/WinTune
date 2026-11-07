# WinTune

**Local-first Windows diagnostics, maintenance and repair.**

WinTune diagnoses what is actually wrong on a Windows machine, shows you exactly what it is about to change,
applies only what you approve, then re-reads the system to confirm the change worked.

Native C# / .NET 10 / WPF. No cloud service. No account. No telemetry. One bundled managed dependency
(`Microsoft.Data.Sqlite`); no separate runtime, service or account is required.

```
DIAGNOSE  →  EXPLAIN  →  REMEDIATE  →  VERIFY  →  RECORD
```

---

## Contents

- [Why this exists](#why-this-exists)
- [Quick start](#quick-start)
- [The operation contract](#the-operation-contract)
- [What it does](#what-it-does)
- [Command line](#command-line)
- [Reports](#reports)
- [Editions](#editions)
- [Build from source](#build-from-source)
- [Architecture](#architecture)
- [Safety model](#safety-model)
- [Documentation](#documentation)
- [Contributing](#contributing)
- [Licence](#licence)

---

## Why this exists

Most "PC optimisers" print a progress bar, report a number nobody can check, and clean a registry because they
have nothing useful to say. WinTune is built the other way round:

| | Typical optimiser | WinTune |
| :--- | :--- | :--- |
| **Before acting** | "Cleaning…" | Enumerates the exact files and bytes it would remove, then asks |
| **After acting** | "Done! 12 issues fixed" | Re-reads real service, CIM and filesystem state; reports *partial* if it cannot confirm |
| **Repair order** | Strongest action first | Escalation ladder, weakest first, evidence-gated |
| **Health readout** | "Your PC is 87/100 healthy" | A status band with the measured value behind it |
| **Registry** | Blind wiping | Never. It is a hard rule in the codebase |
| **Privacy** | Analytics and ad trackers | None. Core operation needs no cloud service and no account |

An early build of WinTune displayed `HEALTHY 80/100` on a machine whose system drive was 96% full. That single
number buried the only fact that mattered. It was removed, and this is the rule that replaced it:

> **No invented health score.** Show a band — Healthy, Attention, Warning, Critical — with the evidence visible.
> The band is always the worst thing found, never an average of healthy and unhealthy subsystems.

---

## Quick start

### 1. Get it

**[⬇ Download WinTune v0.1.0](https://github.com/chandrahotha/WinTune/releases/tag/v0.1.0)**

| Asset | What it is |
| :--- | :--- |
| `WinTune.exe` | Portable, self-contained, single file. No install, no .NET needed. |
| `WinTune_v0.1.0_Setup_x64.exe` | Inno Setup per-user installer. No admin rights required. |

> **Current `main` is ahead of the v0.1.0 release.** It includes the 2026-10-30/31 hardening pass: validated
> uninstall commands, engine-enforced approvals and governance, escalation-only network reset, themes,
> per-monitor DPI and accessibility, and the diagnosis, evidence and CLI-output fixes that followed. The `v0.1.0`
> assets are the older build and contain none of it.
>
> The current binary is available two ways, and neither is a published release:
>
> - **Git LFS in this repo** — `artifacts/publish/win-x64/WinTune.exe` is tracked through LFS, so
>   `git lfs install && git clone` brings the executable. Without git-lfs installed you get a 133-byte pointer,
>   not the binary.
> - **A draft GitHub Release** — `build-2026-10-31-main`, holding the same exe, its `.sha256` sidecar and the `.pdb`.
>   Draft means visible to collaborators only: [AGENTS.md](AGENTS.md) says no release is created until the Windows
>   suite **and** the manual QA matrix pass, and while the suite is green at 1,191 cases, nobody has run the desktop
>   gates. The tag deliberately does not match `v*`, so it does not trigger `release.yml`.
>
> The executable is **unsigned**, so SmartScreen will warn. SHA-256 of the current build:
> `4cbbdb12ebcb08934c15827091279b6003454c703fff3f06cd63c0a611c62b1c`. See
> [`PROJECT_STATUS.md`](PROJECT_STATUS.md) for exactly what has and has not been verified.

Verify before you run — WinTune ships **unsigned**, so SmartScreen will warn. Compare the hash with the value
published on the release page:

```powershell
Get-FileHash .\WinTune.exe -Algorithm SHA256
```

A mismatch means the file is not the one the release published. Stop and investigate.

### 2. Look before you leap

Launch with no arguments for the cockpit. Before running anything that changes state, ask what it does:

```powershell
# What is this operation, and what does it destroy?
WinTune.exe --describe reset-network

# What would it change right now? (Changes nothing.)
WinTune.exe --dry-run --run cleanup-deep

# Every operation, with its risk, escalation level and rollback support
WinTune.exe --list-ops
```

`--describe reset-network` prints:

```
Operation : Winsock and TCP/IP reset (v1)
Risk      : Critical
Privilege : Administrator rights will be requested
Reversible: Only partial recovery is possible. Windows may rebuild some of the affected state, but not all of it.
Restart   : Windows must be restarted before this change takes full effect.
Escalation: level 4 (System reset)
            weaker steps first: Read-only diagnosis → Non-destructive repair → Targeted repair → Recovery-assisted repair
```

### 3. Use it

The header's theme button cycles system, dark and light, and WinTune follows a Windows high-contrast scheme when
one is active. Operations and history can be searched in the cockpit; F5 refreshes and Escape cancels a running
operation. Confirmations and notices are themed, and destructive confirmations default to No.

In the cockpit, click **FULL CHECK** to diagnose. Read the findings. Then choose a remedy — WinTune will show you
what it is about to touch before it does.

### Where your data lives

Everything, and nothing leaves the machine:

```
%LOCALAPPDATA%\WinTune\
├── wintune.db                SQLite database: operation history, machine records, governance,
│                             evidence corpus (primary; migrations recorded in user_version)
├── logs\wintune.jsonl        append-only audit log
├── history.jsonl             operation history as a JSONL mirror of the database
├── reports\                  JSON, HTML, TXT, PDF per run
├── benchmarks\               performance snapshots
├── backups\                  restore-point staging and pre-change backups
├── elevated\                 captured elevated output
├── ui-preferences.json       theme choice only; no identifiers
└── license.key               licence, if one is installed
```

---

## The operation contract

Every operation declares the same things, and the cockpit, the CLI, runbooks and scheduled tasks all read that one
declaration. This is why an operation cannot be safe when clicked and reckless when scripted.

| Declared | Values |
| :--- | :--- |
| **Risk** | `Read-only` · `Safe` · `Destructive` · `Critical` |
| **Privilege** | `Standard` · `Administrator` · `Administrator with recovery` |
| **Escalation** | Level 0–5, weakest first |
| **Preview** | Whether it can enumerate its real targets |
| **Verification** | Whether it re-reads state to confirm the change |
| **Rollback** | `Supported` · `Limited` · `None` — stated **before**, not after |
| **Reboot** | `None` · `Possible` · `Required` |

Five rules the engine enforces, not the interface:

1. **A destructive operation without a preview is refused, not run.** If `cleanup-deep` could not enumerate its
   targets, WinTune would stop rather than delete something it could not describe. In the cockpit *and*
   headlessly.
2. **Verification gates the word "fix."** A result claiming a fix with no verifier registered is downgraded to
   *partially completed*.
3. **A reboot-pending fix is not a success.** It reports *restart required*, and that outranks the success states
   on purpose.
4. **`RollbackSupport.None` is stated before the operation runs.** Emptying the Recycle Bin tells you it cannot be
   undone *before* you confirm, not after.
5. **Approval and governance apply even without a preview.** A second-approval requirement, a prohibited
   operation or an approved-only governance list is enforced for preview-less operations too, not only for the
   ones that happen to enumerate targets.

### The escalation ladder

```
0  Read-only diagnosis      inspect and report. Changes nothing.
1  Non-destructive repair   flush a cache, renew a lease, restart a service.
2  Targeted repair          rebuild one specific component, cache or store.
3  Recovery-assisted repair create a restore point, then repair.
4  System reset             Winsock catalog, TCP/IP stack, component store.
5  Recovery guidance        WinTune explains WinRE. It does not perform this.
```

WinTune walks this ladder in order, diagnosing after each step. A working weak repair **stops the walk
entirely** — so the common case never touches the strong operations. A system reset at level 4 is refused
unless a diagnosis recommended at least that level.

This is why `NETWORK RESET` is not a button. `ESCALATE REPAIR` runs the ladder: diagnose, then DNS/DHCP, and only
reach the reset if the evidence warrants it. That matters because a Winsock reset destroys third-party filtering
that Windows will not restore.

---

## What it does

**46 base operations**, all free, in five domains.

### Diagnostic — read-only

| | |
| :--- | :--- |
| Full system check | Edition, build, CPU, RAM, board, firmware, drives, volumes, uptime, battery, virtualization |
| Performance bottlenecks | CPU and memory pressure, disk activity, high-resource processes, startup impact |
| Hardware & PnP | Devices with non-zero problem codes, disabled and unknown devices |
| Network | Adapter state, gateway reachability, DNS |
| Windows services | Critical service status and start types |
| Recent errors | System event log: crashes, service failures, driver warnings |
| Startup inventory | Run keys and startup folders, with publisher and impact |
| Security | Defender real-time protection, signature age, firewall profiles |
| Power & battery | Wear, discharge rate, `powercfg` HTML report |
| Peripherals | Audio, Bluetooth and printer health |

### Cleanup — path-guarded

| | |
| :--- | :--- |
| Safe cache cleanup | `%TEMP%`, user crash dumps, Delivery Optimization cache. Locked files tolerated. |
| Deep component cleanup | Restore point, then system temp, update cache, DISM `/StartComponentCleanup` |
| Recycle Bin | Across all fixed drives. **Cannot be undone** — stated before you confirm. |
| Browser caches | Edge, Chrome, Brave, Firefox. **Never** passwords, cookies, sessions, bookmarks, history. |
| Developer caches | npm, pnpm, Yarn, NuGet, pip, Gradle, Cargo, VS Code, JetBrains. Never source trees. |
| Docker safe prune | Stopped containers, unused networks, dangling images, build cache. **Never volumes.** |

### Repair — escalate, never jump

| | Escalation |
| :--- | :--- |
| DNS/DHCP internet repair | 2 |
| Restart Windows Audio / Bluetooth / Spooler | 1 |
| Clear print queue | 1 · queued documents are discarded |
| Windows Update store repair | 3 · store staged for rollback until verified |
| DISM `/RestoreHealth` + `sfc /scannow` | 4 · not individually reversible |
| Winsock / TCP-IP reset | 4 · destroys custom filtering, requires restart |

### Storage

Drive capacity and volume health · large file finder (> 1 GB, review only) · SHA-256 duplicate scanner
(review only) · media-aware drive optimization (TRIM for SSD, defrag for HDD).

### Automation and reporting — Pro

Silent CLI and headless mode · JSON runbook profiles and batch queues · Windows Task Scheduler integration ·
custom cleanup targets · cross-root duplicate scanning · PDF executive reports · performance baselines and anomaly
detection · history export and report diffing · signed report bundles. Full list in
[`docs/FEATURE_TIERS.md`](docs/FEATURE_TIERS.md).

---

## Command line

Any argument switches WinTune into headless mode: no window, documented exit codes, JSON on request. Same
binary, no service, no agent.

```powershell
# Diagnose and tidy, no window
WinTune.exe --profile safe --quiet

# Read-only diagnosis as JSON, for a dashboard or CI
WinTune.exe --run full-check --json --quiet

# Your own sequence of operations
WinTune.exe --profile-file .\nightly.json

# Nightly via Task Scheduler
schtasks /Create /TN "WinTune - nightly" `
  /TR "WinTune.exe --profile safe --quiet" /SC WEEKLY /D SUN /ST 03:00 /F
```

| Exit code | Meaning |
| :--- | :--- |
| `0` | Success |
| `2` | Usage error — unknown flag or operation name |
| `3` | A licence is required |
| `4` | An operation failed |
| `5` | Completed, but needs user action |
| `6` | Cancelled |
| `7` | Partially completed — review the findings |
| `8` | Completed, but a restart is required |
| `70` | Internal error |

`--run reset-network` is refused: the reset is reachable only through the cockpit's repair ladder after a
diagnosis justifies it. `--describe` and `--dry-run` remain available.

**`--quiet` is cosmetic.** It suppresses progress lines only. The audit log, history and reports are never
suppressed — a scheduled run is never silent about what it did.

Full reference, including runbook JSON: [`docs/CLI.md`](docs/CLI.md).

---

## Reports

Every run writes JSON, HTML and TXT locally. Pro adds PDF and a five-question narrative:

> 1. **What was wrong?**
> 2. **Why was it matter?**
> 3. **What did WinTune change?**
> 4. **Did it work?**
> 5. **What should happen next?**

Question four is answered from the outcome, never from the fact that a command ran. That is the whole point.

Reports have four audiences: **Full**, **Redacted** (no machine or user names), **Technician** (technical
evidence, no identity, still redacts paths in an executive view) and **Executive** (outcome and recommendation
only — no identifiers, no paths, no raw log). Redaction uses one stable placeholder per identifier, so a report
that mentions the same machine twice still reads coherently.

---

## Editions

| Edition | Price | Adds | Status |
| :--- | :---: | :--- | :--- |
| **Community** | $0 | Everything needed to diagnose, clean, repair and report | **Shipping** |
| **Pro** | [TO CONFIRM] one-time | Automation, reporting depth, and the extended operation set (app lifecycle, privacy posture, recovery planning) | **Shipping** |
| **Technician** | [TO CONFIRM] | Multi-machine, client-facing workflow (operation set implemented, edition not sold) | **Implemented; not sold** |
| **Enterprise** | [TO CONFIRM] | On-prem fleet governance | **Not built** |

Pro does not gate any repair, cleanup or diagnostic the Community edition ships, and it never gates safety
features — those are enforced in code paths no licence check guards. What Pro adds is described in
[`docs/FEATURE_TIERS.md`](docs/FEATURE_TIERS.md): the automation and reporting layer, and the extended
operation set. Prices are owner decisions tracked in [`LEGAL-INFO-REQUIRED.md`](LEGAL-INFO-REQUIRED.md).

### On licensing, precisely

Keys are HMAC-verified on your machine. No account, no activation server, no phone-home — so it works on an
air-gapped machine and no server outage can lock you out.

**The honest limit:** because there is no server, the signing secret ships inside the binary. That makes the gate
**tamper-resistant, not tamper-proof**. That is the deliberate cost of having no backend, and it is exactly why
the safety engine, the base operations and the report formats are enforced in code that no licence check
guards — and why the test suite fails the build if anyone puts one behind the gate.

Details: [`docs/LICENSING.md`](docs/LICENSING.md).

---

## Build from source

### Prerequisites

| Requirement | Version |
| :--- | :--- |
| Windows | 10/11 **x64**, build 19041 or later |
| .NET SDK | [10.0](https://dotnet.microsoft.com/download/dotnet/10.0) |
| Inno Setup | 6.x or later — optional, only for the installer |

### Clone and build

```powershell
git clone https://github.com/chandrahotha/WinTune.git
cd WinTune

dotnet restore .\WinTune.sln -p:Configuration=Release
dotnet build   .\WinTune.sln -c Release --no-restore
```

Or use the script, which restores, builds and tests in one pass:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

### Test

```powershell
dotnet test .\WinTune.sln -c Release --no-build
```

**More than 1,000 test methods.** They cover marker parsing, elevated-script injection prevention, the elevation
boundary, process handle disposal, licence verification, runbook validation, scheduler argument quoting, PDF
structure, baseline statistics, report redaction, the escalation ladder, the evidence engine's citation and
integrity rules, the PowerShell-JSON careful-reader guard, and the safety boundaries no paid edition may weaken.

The suite targets `net10.0-windows` and **must be run on Windows**. It has: `.github/workflows/public-ci.yml`
executed 1,188 cases on a Windows runner on 2026-10-31, alongside a 39-check Linux harness for the
platform-independent logic. That first run failed five cases — four over-strict assertions and one real
evidence-engine defect, all recorded in [`BUGVILLA.md`](BUGVILLA.md). The suite is green on the Windows runner —
`Failed: 0, Passed: 1189, Skipped: 0` on runs `41125512412` and `41126410100`. That is a Windows Server image, so the desktop gates below it — UAC
prompt counts, themes, DPI, screen reader, installer, MSIX — are still unexecuted and this project does not claim
them. See
[`PROJECT_STATUS.md`](PROJECT_STATUS.md) for the split between CI/harness evidence and the Windows-only gates.

`.github/workflows/public-ci.yml` runs the Linux compile and the full Windows build/test/publish on every push and
pull request; its jobs are gated on the repository being public and are skipped while it is private. `.github/workflows/release.yml` builds the executable, installer and SHA-256 sidecars
when a `v*` tag is pushed.

> A green suite is necessary, not sufficient. Windows-specific behaviour is only verified by running it — see
> "Release truthfulness" in [`AGENTS.md`](AGENTS.md).

### Publish

```powershell
# Self-contained single file → artifacts\publish\win-x64\WinTune.exe
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1 -Runtime win-x64 -Configuration Release

# Installer → installer\output\WinTune_v0.1.0_Setup_x64.exe
& "C:\Program Files\Inno Setup 6\ISCC.exe" .\installer\WinTune.iss
```

The publish step also cross-compiles on Linux with `EnableWindowsTargeting`; the current local artifact was
produced that way. The test suite and the application still require Windows, so a cross-published `.exe` is not
a substitute for the Windows QA matrix.

### Regenerate brand assets

The window mark and the `.ico` are drawn from geometry by a script, not hand-edited:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\brand-assets.ps1
```

### Smoke test the headless path

```powershell
WinTune.exe --help
WinTune.exe --list-ops
WinTune.exe --describe recycle-bin
WinTune.exe --dry-run --run recycle-bin      # safe: changes nothing
WinTune.exe --run full-check --json --quiet
```

---

## Architecture

```
┌──────────────────────────────────────────────────────────────┐
│                    WPF Operations Cockpit                    │
│         MainWindow.xaml  ·  AdvancedToolsWindow.xaml          │
└────────────────────────────┬─────────────────────────────────┘
                             │  INotifyPropertyChanged
┌────────────────────────────▼─────────────────────────────────┐
│                      MainViewModel                            │
│   batched dispatch · cancellation · Automation actions        │
└────────────────────────────┬─────────────────────────────────┘
                             │
┌────────────────────────────▼─────────────────────────────────┐
│   ┌──────────────┐   ┌──────────────────────────────────┐   │
│   │ Operation    │   │ ProCliService · RunbookService    │   │
│   │ Catalog      │   │ ScheduleService · BaselineService │   │
│   └──────┬───────┘   └──────────────────────────────────┘   │
│          │ resolves only catalog ids                         │
┌─────────▼────────────────────────────────────────────────────┐
│                   OperationEngine                            │
│  preconditions → preview → execute → verify → record           │
│  refuses a destructive operation that cannot preview itself   │
└─────────┬────────────────────────────────────────────────────┘
          │
┌─────────▼──────────────┐        ┌────────────────────────────┐
│      Safety Engine      │        │      Platform Adapters     │
│  FileSafety allowlist   │        │  CIM / WMI · Services      │
│  reparse & junction     │        │  PowerShell · Win32 APIs   │
│  elevation allowlist    │        │  schtasks · netsh · DISM    │
└────────────────────────┘        └────────────────────────────┘
```

- **Target:** .NET 10.0 (`net10.0-windows10.0.19041`)
- **Runtime dependencies:** one bundled managed package (`Microsoft.Data.Sqlite`); no external runtime or
  service. The PDF writer, CLI, JSON envelope and cryptography are BCL.
- **Release:** self-contained single file, embedded native libraries, compression

Key files:

| File | Role |
| :--- | :--- |
| [`OperationEngine.cs`](src/WinTune/Services/OperationEngine.cs) | Enforces preconditions, preview, verification |
| [`OperationContract.cs`](src/WinTune/Services/OperationContract.cs) | What every operation declares |
| [`RepairEscalationService.cs`](src/WinTune/Services/RepairEscalationService.cs) | The 0–5 ladder |
| [`PreviewService.cs`](src/WinTune/Services/PreviewService.cs) | Real target enumeration |
| [`VerifyService.cs`](src/WinTune/Services/VerifyService.cs) | Re-reads state to confirm |
| [`FileSafety.cs`](src/WinTune/Infrastructure/FileSafety.cs) | Path allowlist, reparse checks and deletion guard |
| [`UninstallCommandPolicy.cs`](src/WinTune/Services/UninstallCommandPolicy.cs) | Validates registry uninstall commands before anything runs |
| [`ThemeManager.cs`](src/WinTune/Theming/ThemeManager.cs) | Dark/Light/HighContrast palette and persisted preference |
| [`ProCliService.cs`](src/WinTune/Services/ProCliService.cs) | Headless front end |

---

## Safety model

1. **Path allowlist.** Deletion only happens under locations Windows or the owning application can rebuild.
   Anything else is refused even if it is merely "unprotected".
2. **Reparse and junction protection.** A path that is a link or junction is refused. Deletion re-checks the
   file and its parent chain immediately before deleting and fails closed if the attributes cannot be read.
3. **Canonical path validation.** Traversal is resolved before any check, so `..\..\Documents` cannot slip past.
4. **Elevation allowlist.** Only `DISM.exe`, `sfc.exe`, `netsh.exe`, `net.exe`, `defrag.exe`, `ipconfig.exe`,
   `powershell.exe` and a product-code-only `msiexec.exe` can be raised to High integrity. A registry uninstall
   string is parsed by `UninstallCommandPolicy`; vendor EXEs, per-user MSIs and MSIX run with current rights.
   Elevation cannot become arbitrary code execution.
5. **No write-back file.** Elevated payloads travel as command-line arguments to an allowlisted binary, so there
   is no script file on disk for anything to swap between the write and the elevation.
6. **Per-operation UAC.** WinTune runs as a standard user. Elevation is requested per operation, and the
   number of prompts you will see is stated in advance.
7. **Never deletes** documents, the desktop, downloads, pictures, browser passwords, cookies, sessions,
   bookmarks, history, or Docker volumes. Custom cleanup targets are refused if they *contain* any of those, a
   browser profile cannot be registered as a custom target, and browser credential filenames are protected.
8. **Structured logging.** Every step, every failure and every refusal lands in the local audit log.

Details: [`docs/SAFETY_MODEL.md`](docs/SAFETY_MODEL.md) · [`docs/KNOWN_LIMITATIONS.md`](docs/KNOWN_LIMITATIONS.md)

---

## Documentation

| Document | What it covers |
| :--- | :--- |
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | Layers, engine contract and main abstractions |
| [`docs/CLI.md`](docs/CLI.md) | Commands, runbook JSON, exit codes, JSON envelope |
| [`docs/FEATURE_SCOPE.md`](docs/FEATURE_SCOPE.md) | What is in scope, what is deliberately excluded |
| [`docs/FEATURE_TIERS.md`](docs/FEATURE_TIERS.md) | **What actually ships per edition, and what does not** |
| [`docs/LICENSING.md`](docs/LICENSING.md) | Offline verification, and its honest limits |
| [`docs/PRICING.md`](docs/PRICING.md) | Pricing and the permanent free-tier promises |
| [`docs/SAFETY_MODEL.md`](docs/SAFETY_MODEL.md) | UAC isolation, allowlists, process timeouts |
| [`docs/KNOWN_LIMITATIONS.md`](docs/KNOWN_LIMITATIONS.md) | What WinTune cannot do, stated plainly |
| [`docs/USER_GUIDE.md`](docs/USER_GUIDE.md) | Task-by-task usage |
| [`docs/SUPPORT_RUNBOOK.md`](docs/SUPPORT_RUNBOOK.md) | Support and escalation |
| [`docs/OPERATION_CATALOG.md`](docs/OPERATION_CATALOG.md) | Every operation reference |
| [`docs/QA_MATRIX.md`](docs/QA_MATRIX.md) | Windows build, safety, CLI and UI acceptance cases |
| [`docs/PRIVACY.md`](docs/PRIVACY.md) | The privacy contract |
| [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md) | Build, cross-publish and pre-release gates |
| [`docs/DISTRIBUTION.md`](docs/DISTRIBUTION.md) | Winget, Store, Chocolatey, Scoop |
| [`docs/END_TO_END_BUILD.md`](docs/END_TO_END_BUILD.md) | Full build, test, publish and acceptance procedure |
| [`docs/MSIX.md`](docs/MSIX.md) | Microsoft Store packaging (unvalidated) |
| [`docs/RELEASE_NOTES.md`](docs/RELEASE_NOTES.md) | Current hardening pass and v0.1.0 history |
| [`BUGVILLA.md`](BUGVILLA.md) | Defect register, including the hardening findings |
| [`SECURITY.md`](SECURITY.md) | Vulnerability disclosure |
| [`SECURITY_AUDIT.md`](SECURITY_AUDIT.md) | Threat model, audit findings and residual risks |
| [`PROJECT_STATUS.md`](PROJECT_STATUS.md) | Current build status, verification evidence and remaining work |
| [`AGENTS.md`](AGENTS.md) | Contribution rules and the engineering contract |

---

## Contributing

Issues and pull requests are welcome — especially from people who will tell you the safety model is wrong.

```powershell
git clone https://github.com/chandrahotha/WinTune.git
dotnet build .\WinTune.sln -c Release
dotnet test  .\WinTune.sln -c Release
```

Before opening a pull request, read [`AGENTS.md`](AGENTS.md). It is short and it is the difference between a
change that gets merged and one that gets argued about. In particular:

- Adding a `Destructive` or `Critical` operation without a preview is a **build-breaking defect**, not a
  missing nicety.
- Runbook steps execute through `OperationEngine`, never straight at a service.
- Never put a sacred rule behind `IsUnlocked`.

Please review [`CONTRIBUTING.md`](CONTRIBUTING.md), [`CODE_OF_CONDUCT.md`](CODE_OF_CONDUCT.md) and
[`SECURITY.md`](SECURITY.md).

---

## Licence

**Community edition: Apache License 2.0** — see [`LICENSE`](LICENSE) and [`NOTICE`](NOTICE).

<p align="center">
  <sub>Copyright &copy; 2026 Digi Tracks &amp; chandrahotha. Licensed under the Apache License, Version 2.0.</sub>
</p>
