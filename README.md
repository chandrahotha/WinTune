# WinTune by Digi Tracks- Native Windows Diagnostics & Maintenance Suite


<p align="center">
  <strong>A high-performance, local-first Windows maintenance center engineered with C#, .NET 10, and WPF.</strong><br />
  Enterprise diagnostics, lightning-fast disk analysis, component remediation, and live telemetry — no cloud dependency for core operation, and verifiable.
</p>

<p align="center">
  <a href="https://github.com/chandrahotha/WinTune/releases"><img src="https://img.shields.io/github/v/release/chandrahotha/WinTune?style=for-the-badge&logo=windows&logoColor=white&color=0078D4&label=Latest%20Release" alt="Latest Release" /></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-0078D4?style=for-the-badge&logo=windows11&logoColor=white" alt="Platform" />
  <img src="https://img.shields.io/badge/Tests-405%20Passing-5BD38D?style=for-the-badge&logo=checkmarx&logoColor=white" alt="Tests" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-blue?style=for-the-badge" alt="License" /></a>
</p>

---

## 📑 Executive Overview

**WinTune by Digi Tracks** is a native Windows system maintenance and repair center engineered for system administrators, enterprise IT teams, and power users who demand deterministic, trustworthy machine maintenance. Unlike generic "cleaner" or "booster" software that runs opaque scripts, modifies sensitive registries, or sells telemetry data, WinTune operates on a strict **zero-trust safety model**:

1. **Diagnose Before Remediation:** Every action starts with a read-only analysis phase so you inspect what exists before deciding to act.
2. **Show The Change, Then Make It:** Any operation classified destructive or critical enumerates its real targets and shows exactly what it would affect — file count, bytes, paths — before anything is removed. The engine refuses to run one that cannot show its targets.
3. **Deterministic Verification:** Operations re-read real Windows service states, CIM instances and filesystem records after acting. A result is only reported as a fix when WinTune confirmed it; an unverified change is reported as partial.
4. **Never The Strongest Repair First:** Repairs escalate from read-only diagnosis through non-destructive and targeted repair up to a system reset. A Winsock/TCP-IP reset is escalation level 4 and is only reached when a diagnosis actually justifies it.
5. **Per-Operation Least Privilege:** WinTune runs as a standard non-elevated user. Administrator elevation via Windows UAC is prompted only when an individual operation requires it, with the exact approval count stated in advance.
6. **No Cloud Service, No Account:** Core operation needs no cloud service and no account. No analytics, no tracking, no background daemons, and no outbound call beyond an optional connectivity probe during network diagnostics.
7. **Sacred Data Boundaries:** WinTune never touches user documents, browser cookies/passwords/history, saved credentials, or Docker volumes.
8. **No Invented Scores:** There is no "your PC is 87/100 healthy" number. The interface shows a status band — Healthy, Attention, Warning, Critical — with the evidence behind it.

## 🔄 The operation contract

Every operation declares the same things, and the interface, the CLI, runbooks and scheduled tasks all read that
one declaration:

| | |
|---|---|
| **Risk** | Read-only · Safe · Destructive · Critical |
| **Privilege** | Standard · Administrator · Administrator with recovery |
| **Escalation** | Level 0–5, weakest first |
| **Preview** | Whether it can enumerate what it would change |
| **Verification** | Whether it re-reads state to confirm the change |
| **Rollback** | Supported · Limited · None — stated before, not after |
| **Reboot** | None · Possible · Required |

```powershell
# Ask what an operation is before running it
wintune.exe --describe reset-network

# See exactly what would change, then change nothing
wintune.exe --dry-run --run cleanup-deep
```

### The repair escalation ladder

```
0  Read-only diagnosis        3  Recovery-assisted repair
1  Non-destructive repair     4  System reset  (Winsock, TCP/IP, component store)
2  Targeted repair            5  Recovery guidance (WinTune explains; it does not perform this)
```

WinTune walks this ladder in order, diagnosing after each step. A working weak repair stops the walk entirely, so
the common case never touches the strong operations.

<p align="center">

</p>

---

## ⚖️ WinTune vs. Commercial "PC Optimizers"

| Capability | Generic "PC Boosters" / Commercial Cleaners | WinTune Operations Cockpit |
| :--- | :---: | :---: |
| **Licensing** | Commercial, trialware, subscription nag screens | **Community edition is Apache-2.0 and free** |
| **Telemetry & Privacy** | Heavy background data collection & ad trackers | **Zero telemetry, no account, no cloud service for core work** |
| **Before it acts** | "Cleaning…" | Enumerates the exact files and bytes it would remove |
| **Verification Model** | Placebo counters, optimistic/fake "Issues Found" | Re-reads real service/CIM/filesystem state and reports partial when unconfirmed |
| **Repair ordering** | Strongest action first | Escalation ladder, weakest first, evidence-gated |
| **Health reporting** | "Your PC is 87/100 healthy" | A status band with the evidence shown |
| **Privilege Model** | Runs permanently as Administrator (elevated daemon) | **Runs as Standard User; Per-Operation UAC** |
| **Registry Cleaning** | Blind registry wipers that risk Windows bricking | **Strictly Prohibited; Uses Native Windows APIs** |
| **User Data Safety** | Often clears browser logins, cookies, and temp DBs | **Hard-Guarded: Never Deletes Documents, Passwords, or Volumes** |
| **Audit Trail** | None or proprietary binary logs | **JSON, HTML, TXT + a five-question operation report, at four redaction levels** |

---

## 🚀 Downloads & Quick Distribution

Prebuilt signed release packages and standalone portable binaries are published on the [GitHub Releases](https://github.com/chandrahotha/WinTune/releases) page.

### Release artifacts (v0.1.0)

| Distribution Channel | Target File | Architecture | Description | SHA-256 Checksum |
| :--- | :--- | :---: | :--- | :--- |
| **Portable Executable** | `WinTune.exe` | `win-x64` | Standalone single-file self-contained executable. Runs without installation or a .NET runtime. | published on the release page |
| **Setup Installer** | `WinTune_v0.1.0_Setup_x64.exe` | `win-x64` | Inno Setup per-user installer (`PrivilegesRequired=lowest`). Start menu shortcut, bundled licence and third-party notices. | published on the release page |

Download both from the [GitHub Releases](https://github.com/chandrahotha/WinTune/releases) page.

> [!NOTE]
> WinTune ships **unsigned**, so Windows SmartScreen may show *"Windows protected your PC"* on first run. Click
> **More info → Run anyway**, or verify the binary against the SHA-256 above.

---

## 🎛️ Operations Cockpit & Feature Catalog

The cockpit groups 31 base Windows maintenance operations into 5 dedicated functional domains:

```mermaid
graph TD
    A[WinTune Cockpit] --> B(Diagnostic)
    A --> C(Cleanup)
    A --> D(Repair)
    A --> E(Storage)
    A --> F(System)

    B --> B1[Full System Check]
    B --> B2[PC Slow Bottlenecks]
    B --> B3[Hardware & PnP Devices]

    C --> C1[Safe Cache Cleanup]
    C --> C2[Deep Component Cleanup]
    C --> C3[Browser Caches Edge/Chrome/Firefox]
    C --> C4[Developer Package Stores npm/NuGet/pip/Cargo]
    C --> C5[Docker Safe Container & Cache Prune]

    D --> D1[Windows Component Repair DISM & SFC]
    D --> D2[Windows Update Store & Service Reset]
    D --> D3[Network Stack Repair DNS/DHCP]
    D --> D4[TCP/IP & Winsock Clean Reset]
    D --> D5[Audio, Bluetooth & Print Spooler Fixes]

    E --> E1[Drive Capacity & Fixed Storage]
    E --> E2[Large File Review > 1 GB]
    E --> E3[SHA-256 Duplicate File Finder]
    E --> E4[Media-Aware SSD Trim & HDD Defrag]

    F --> F1[Startup Program Inventory]
    F --> F2[Windows Defender & Firewall Security]
    F --> F3[System Error Event Diagnostics]
    F --> F4[Battery & Power Health Reporting]
```

### 1. Diagnostic Domain (Read-Only)
- **Full Check:** System hardware, CPU memory profile, drive allocation, uptime, and security state.
- **Performance Diagnostics:** Identifies high-consumption processes, memory exhaustion, and I/O bottlenecks.
- **Hardware & PnP Inspection:** Queries Plug and Play subsystems for hardware with non-zero problem codes.

### 2. Cleanup Domain (Safe & Path-Guarded)
- **Safe Maintenance:** Cleans Windows `%TEMP%`, prefetch, thumbnail caches, and error dumps with locked-file tolerance.
- **Deep Clean:** Prepares system restore point, executes safe cleanup, and runs DISM component cleanup (`/StartComponentCleanup`).
- **Recycle Bin:** Cleans recycle bins across all fixed logical drives.
- **Browser Cleanup:** Purges cache files for Edge, Chrome, Brave, and Firefox. Strictly preserves passwords, session cookies, and bookmarks.
- **Developer Caches:** Analyzes and cleans npm, pnpm, Yarn, NuGet, pip, Gradle, Cargo, VS Code, and JetBrains IDE caches (`caches`, `compile-server`, `log`). Never touches source code.
- **Docker Safe Prune:** Reclaims storage from stopped containers, unused networks, dangling images, and build caches. **Never touches Docker volumes.**

### 3. Repair & Remediation Domain
- **Windows Repair:** Executes elevated DISM component store restoration (`/RestoreHealth`) followed by System File Checker (`sfc /scannow`).
- **Windows Update Repair:** Safely halts update services, stages and resets `SoftwareDistribution` and `Catroot2`, and provides rollback safeguards.
- **Internet Repair:** Flushes DNS resolver cache, releases and renews DHCP leases, and validates gateway reachability.
- **Network Reset:** Completely resets Winsock catalog and TCP/IP stack configuration via native `netsh`.
- **Peripheral Repair:** Batches service restarts and queue cleanup for Windows Audio (`Audiosrv`), Bluetooth (`bthserv`), and the Print Spooler (`Spooler`).

### 4. Storage & Filesystem Domain
- **Drive Analysis:** Capacity assessment and volume health across all NTFS and ReFS filesystems.
- **Large Files Finder:** Rapidly discovers unindexed files exceeding 1 GB for user review.
- **Duplicate File Scanner:** Deterministic duplicate identification utilizing multi-stage byte sizing and cryptographic SHA-256 hashing.
- **Drive Optimization:** Detects storage media type and triggers native Windows optimization (TRIM for SSDs, defragmentation for HDDs).

### 5. System Health & Environment Domain
- **Startup Inventory:** Inspects Run registry keys and startup directories, displaying publisher validation and impact metrics.
- **Security Health:** Audits Microsoft Defender real-time protection, antivirus signature freshness, and Windows Firewall profiles.
- **Event Diagnostics:** Parses Windows System Event Log for critical errors, driver warnings, and kernel failures.
- **Power & Battery Health:** Evaluates battery wear, discharge rates, and generates official HTML battery reports via `powercfg`.

---

## 💠 Automation & Reporting (Pro)

Everything above stays free, forever, in every tier. Pro adds unattended operation and reporting depth — not more
maintenance power. Full comparison: [`docs/FEATURE_TIERS.md`](docs/FEATURE_TIERS.md).

| Capability | What it does |
| :--- | :--- |
| **Silent CLI / headless** | `WinTune.exe --profile safe --quiet`. No window, documented exit codes, works in CI. |
| **Runbook profiles** | JSON sequences: diagnose → clean → repair → report. Steps resolve only against a fixed operation catalog. |
| **Scheduled maintenance** | Registers a profile with Windows Task Scheduler; appears in the normal Task Scheduler UI. |
| **PDF executive reports** | Branded, printable cover, summary, findings and audit-stream appendix. |
| **Benchmark snapshots** | Before/after memory, process count and boot time, so a run can be shown to have helped. |
| **Signed report bundles** | SHA-256 per file plus an HMAC manifest, so an exported report set can be verified later. |
| **History export & diff** | CSV and JSON exports, plus a comparison of what resolved or regressed between two runs. |
| **Custom cleanup targets** | Register a cache folder you own — under the *same* safety guards, never a new loophole. |
| **Advanced dedup** | Scan extra roots, including network shares, with the same SHA-256 pipeline. |

**Free forever, in every tier:** all 22 base operations · the full safety model · JSON, HTML and TXT reports ·
zero telemetry · no cloud service for core work · no registry cleaning · no nag screens · no ads · no accounts. Those are
enforced in code that no licence check guards, and the test suite fails the build if anyone puts one behind the
gate. Full comparison: [`docs/FEATURE_TIERS.md`](docs/FEATURE_TIERS.md).

```powershell
# Nightly maintenance, no window, quiet, machine-readable on failure
WinTune.exe --profile safe --quiet

# One read-only diagnosis for a dashboard
WinTune.exe --run full-check --json --quiet

# See every operation and its tier
WinTune.exe --list-ops
```

Exit codes: `0` success · `2` usage error · `3` license required · `4` operation failed ·
`5` user action required · `6` cancelled · `70` internal error. Reference: [`docs/CLI.md`](docs/CLI.md).

**On licensing, precisely:** keys are verified entirely offline — no account, no activation server, no
phone-home. That also means the gate is tamper-*resistant*, not tamper-proof, since the signing secret ships in
the binary. It is why the safety model, the 22 base operations and the report formats are enforced in code that
no license check guards. See [`docs/LICENSING.md`](docs/LICENSING.md).

---

## 🏛️ Architecture & Technical Stack

WinTune is engineered in pure C# on .NET 10, utilizing Windows Presentation Foundation (WPF) with modern hardware-accelerated rendering.

```
┌─────────────────────────────────────────────────────────────┐
│                 WPF Operations Cockpit UI                   │
│        MainWindow.xaml (75% Workspace / 25% Side Panel)      │
└──────────────────────────────┬──────────────────────────────┘
                               │ Data Binding & INotifyPropertyChanged
┌──────────────────────────────▼──────────────────────────────┐
│                    MainViewModel Orchestrator               │
│  - Non-Blocking Batched UI Dispatch (DispatcherPriority.Bkg) │
│  - Observable Subsystem Telemetry Feeds                     │
│  - Action Gatekeeper & Cancellation Tokens                  │
└──────────────────────────────┬──────────────────────────────┘
                               │ Executes through
┌──────────────────────────────▼──────────────────────────────┐
│                      OperationContext                       │
│  - Emits LiveActivityEntry Structured Telemetry             │
│  - Collects DiagnosticSeverity Findings & Audits            │
│  - Enforces Timeout Boundaries & Deterministic Disposal     │
└──────────────┬───────────────────────────────┬──────────────┘
               │                               │
┌──────────────▼─────────────┐   ┌─────────────▼──────────────┐
│        Safety Layer        │   │    Platform Adapters       │
│  - FileSafety Allowlist    │   │  - Windows Native APIs     │
│  - Path Reparse Protection │   │  - CIM / WMI Providers     │
│  - AdminChecker Boundary   │   │  - ServiceController       │
│  - MarkerReader Protocol   │   │  - PowerShell Runner       │
└────────────────────────────┘   └────────────────────────────┘
```

- **Target Framework:** .NET 10.0 (`net10.0-windows10.0.19041.0`)
- **Zero Third-Party Runtime Dependencies:** No external NuGet bloat; relies solely on native BCL, WPF, and Windows system libraries.
- **Single-File Native Assembly:** Self-contained publish with embedded native libraries and compression.

---

## 🛠️ Building & Testing from Source

### Prerequisites
- Windows 10/11 x64 (Build 19041+)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Inno Setup 7.x (optional, for installer builds)

### 1. Clone & Build
```powershell
git clone https://github.com/chandrahotha/WinTune.git
cd WinTune

# Restore and build the solution in Release mode
dotnet restore .\WinTune.sln -p:Configuration=Release
dotnet build .\WinTune.sln -c Release --no-restore
```

### 2. Run Test Suite
```powershell
dotnet test .\WinTune.sln -c Release --no-restore
```
*The automated test suite runs 405 unit and integration tests covering marker parsing, script injection prevention, process handle disposal, elevation boundaries, ViewModel state transitions, licence verification, runbook validation, scheduler argument quoting, PDF structure, and the safety boundaries that no paid tier may weaken.*

### 3. Publish Portable Binary
```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1 -Runtime win-x64 -Configuration Release
```
*Publishes a single-file executable to `artifacts\publish\win-x64\WinTune.exe`.*

### 4. Build Setup Installer
```powershell
& "C:\Program Files\Inno Setup 7\ISCC.exe" .\installer\WinTune.iss
```
*Outputs the setup package to `installer\output\WinTune_Winx64_Setup.exe`.*

---

## 🛡️ Privacy, Security & Data Safety Model

1. **Local Data Isolation:** All operation history and diagnostic reports are persisted exclusively to `%LOCALAPPDATA%\WinTune\`.
2. **Network Integrity:** WinTune does not contain analytics or telemetry engines. The sole outbound network request is an optional HTTP connectivity probe to `www.microsoft.com` during network diagnostics.
3. **Protected Path Guards:** All file deletion operations are routed through [FileSafety.cs](src/WinTune/Infrastructure/FileSafety.cs), preventing path traversal, symlink redirection, or deletions outside vetted cache targets.
4. **Detailed Audit Reporting:** After every maintenance run, machine-readable JSON reports alongside styled HTML summaries are generated locally for full transparency. Older reports are automatically pruned, keeping only the latest report set.

### 📚 Legal & Compliance Documentation

| Document | Purpose & Scope |
| :--- | :--- |
| [**`LICENSE`**](LICENSE) | Official Apache License 2.0 open-source software license. |
| [**`NOTICE`**](NOTICE) | Copyright attribution, Digi Tracks authorship, and redistribution requirements. |
| [**`docs/SAFETY_MODEL.md`**](docs/SAFETY_MODEL.md) | In-depth engineering specifications for UAC isolation, path allowlisting, and process timeouts. |
| [**`docs/CLI.md`**](docs/CLI.md) | Headless and scripted operation: commands, runbook format, exit codes, JSON envelope. |
| [**`docs/FEATURE_TIERS.md``](docs/FEATURE_TIERS.md) | Exactly what ships in Free, Pro and Enterprise — and what is never gated. |
| [**`docs/LICENSING.md``](docs/LICENSING.md) | How offline licence verification works, and an honest account of its limits. |
| [**`docs/PRICING.md``](docs/PRICING.md) | Pricing, commercial terms, and the permanent free-tier promises. |
| [**`docs/DISTRIBUTION.md``](docs/DISTRIBUTION.md) | Winget, Microsoft Store MSIX, Chocolatey, Scoop and directory listings. |
| [**`docs/legal/DISCLAIMER.md`**](docs/legal/DISCLAIMER.md) | Comprehensive "AS IS" warranty disclaimers and limitation of liability for high-risk system operations. |
| [**`docs/legal/TERMS_OF_SERVICE.md``](docs/legal/TERMS_OF_SERVICE.md) | Terms of service, acceptable use boundaries, and corporate governance agreement. |
| [**`docs/legal/THIRD_PARTY_NOTICES.md``](docs/legal/THIRD_PARTY_NOTICES.md) | Third-party dependencies and runtime component licenses. |
| [**`TRADEMARK.md`**](TRADEMARK.md) | Digi Tracks brand guidelines, product name protection, and trademark reservation. |
| [**`SECURITY.md``](SECURITY.md) | Vulnerability disclosure policy, response SLAs, and security boundary claims. |
| [**`docs/PRIVACY.md``](docs/PRIVACY.md) | Complete privacy contract detailing zero telemetry and local-only data processing. |

---

## ❓ Frequently Asked Questions (FAQ)

<details>
<summary><strong>Is WinTune free?</strong></summary>
The maintenance product is. WinTune **Community** covers all 31 base operations, the safety engine, every report
format and the whole cockpit under Apache-2.0, and it stays that way permanently — see the sacred rules in
[`docs/FEATURE_TIERS.md`](docs/FEATURE_TIERS.md).

There are four editions:

| Edition | Price | What it adds |
| :--- | :---: | :--- |
| **Community** | $0 | Everything needed to diagnose, clean, repair and report |
| **Pro** | $49 once | **Automation and reporting only** — headless CLI, runbooks, scheduled runs, PDF, baselines, signed bundles, history export/diff, custom targets, cross-root dedup |
| **Technician** | per technician/year | **Not built** — multi-machine and client-facing workflow |
| **Enterprise** | annual, per endpoint/site | **Not built** — on-prem fleet governance |

Pro does not unlock any repair or cleanup capability the Community edition lacks. It does not unlock safety
features either — those are never gated.
</details>

<details>
<summary><strong>Why is there no health score?</strong></summary>
Because a single number invented by weighting a few thresholds tells you nothing you can act on and implies a
precision that does not exist. On a machine with a full system drive, an "80/100" reading reads as "mostly fine"
and buries the one fact that matters.

WinTune shows a status band instead — **Healthy, Attention, Warning, Critical** — with the underlying evidence
listed: the measured value, the threshold it crossed, and what to do about it. The band is always the worst thing
found, never an average of the healthy and unhealthy subsystems.
</details>

<details>
<summary><strong>What happens before a destructive operation?</strong></summary>
It enumerates its real targets first. Anything classified destructive or critical shows the exact file count, byte
total and paths it would affect, plus anything it would skip and why — before anything is removed. An operation
that cannot produce a preview is refused rather than run, in the cockpit and from a script alike.

You can do the same yourself without clicking anything:

```powershell
wintune.exe --dry-run --run cleanup-deep
```
</details>

<details>
<summary><strong>Does it phone home to check my licence?</strong></summary>
No. Licence keys are verified cryptographically on your machine. There is no account, no activation server and
no network call — so it works on an air-gapped machine, and no server outage can lock you out.

The honest caveat: because there is no server, the signing secret ships inside the binary. That makes the gate
tamper-*resistant* rather than tamper-proof — a determined person who patches the executable can bypass it. That
is precisely why the safety engine and the base operations are enforced in code that no licence check guards,
and why tests fail the build if anyone tries to put one behind the gate.
</details>

<details>
<summary><strong>Does WinTune touch my personal files, browser logins, or photos?</strong></summary>
Never. WinTune enforces strict safety boundaries. User documents, Desktop files, downloads, browser passwords, session cookies, saved forms, and Docker volumes are strictly excluded from all generic cleanup operations.

The paid **custom cleanup targets** feature does not relax this. A registered target is refused if it is a drive
root, your user profile, a protected folder, inside Windows, or any folder that *contains* documents, the
desktop, downloads or program files. It also refuses symlinks and junctions, and re-checks every target at
cleanup time in case it was replaced after registration.
</details>

<details>
<summary><strong>Is WinTune a registry cleaner?</strong></summary>
No. WinTune does not modify or "clean" the Windows registry. Modern Windows does not benefit from arbitrary registry deletions, which often cause system instability. WinTune focuses exclusively on real disk reclamation, service repairs, and component integrity.
</details>

<details>
<summary><strong>Why does WinTune require UAC for some operations?</strong></summary>
WinTune adheres to the principle of least privilege. It runs with standard user rights by default and only invokes Windows UAC when an elevated action (such as DISM repair or print spooler service restarts) requires administrative permissions.
</details>

<details>
<summary><strong>Can I run WinTune from a script or Task Scheduler?</strong></summary>
Yes. Supplying any command-line argument switches it to headless mode — no window, documented exit codes, JSON
output on request. Windows cannot batch UAC prompts, so an elevated step in a scheduled run will still need
approval; use the read-only and safe-cleanup operations for genuinely unattended jobs.

```powershell
WinTune.exe --profile safe --quiet     # nightly, no window
WinTune.exe --run full-check --json --quiet
```

Full reference, including runbook JSON and every exit code: [`docs/CLI.md`](docs/CLI.md).
</details>

<details>
<summary><strong>Why is the binary unsigned, and why does SmartScreen warn?</strong></summary>
Code signing costs money annually, and WinTune is free and open-source. So builds ship unsigned, SmartScreen warns
on first run, and the SHA-256 of every published asset is recorded on the release page and in this README. Verify
against that checksum, or click **More info → Run anyway**.
</details>

---

## 🤝 Contributing & Community

We welcome contributions from Windows developers, security researchers, and system administrators!
Please review our [Contributing Guidelines](CONTRIBUTING.md), [Code of Conduct](CODE_OF_CONDUCT.md), and [Security Policy](SECURITY.md) before submitting pull requests.

---

## 🏢 Engineered & Maintained by Digi Tracks

**WinTune** is designed, developed, and maintained by **Digi Tracks**.

<p align="center">
  <strong>Digi Tracks</strong><br />
  Enterprise Desktop Engineering &amp; Native Windows Solutions<br />
  🌐 <a href="https://digitracks.com">https://digitracks.com</a><br />
  📫 Inquiries &amp; Enterprise Support: <a href="mailto:contact@digitracks.com"><strong>contact@digitracks.com</strong></a><br />
  🛡️ Security Vulnerabilities: <a href="mailto:security@digitracks.com"><strong>security@digitracks.com</strong></a>
</p>

---

<p align="center">
  <sub>Copyright &copy; 2026 Digi Tracks &amp; chandrahotha. Licensed under the <a href="LICENSE">Apache License, Version 2.0</a>.</sub>
</p>
