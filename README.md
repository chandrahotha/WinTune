# WinTune by Digi Tracks- Native Windows Diagnostics & Maintenance Suite

<p align="center">
  <img src="assets/WinTune-Cockpit.png" alt="WinTune by Digi Tracks — Operations Cockpit" width="940" />
</p>

<p align="center">
  <strong>A high-performance, local-first Windows maintenance center engineered with C#, .NET 10, and WPF.</strong><br />
  Enterprise diagnostics, lightning-fast disk analysis, component remediation, and live telemetry — zero cloud dependencies, 100% offline and verifiable.
</p>

<p align="center">
  <a href="https://github.com/chandrahotha/WinTune/releases"><img src="https://img.shields.io/github/v/release/chandrahotha/WinTune?style=for-the-badge&logo=windows&logoColor=white&color=0078D4&label=Latest%20Release" alt="Latest Release" /></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-0078D4?style=for-the-badge&logo=windows11&logoColor=white" alt="Platform" />
  <img src="https://img.shields.io/badge/Tests-173%20Passing-5BD38D?style=for-the-badge&logo=checkmarx&logoColor=white" alt="Tests" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-blue?style=for-the-badge" alt="License" /></a>
</p>

---

## 📑 Executive Overview

**WinTune by Digi Tracks** is a native Windows system maintenance and repair center engineered for system administrators, enterprise IT teams, and power users who demand deterministic, trustworthy machine maintenance. Unlike generic "cleaner" or "booster" software that runs opaque scripts, modifies sensitive registries, or sells telemetry data, WinTune operates on a strict **zero-trust safety model**:

1. **Diagnose Before Remediation:** Every action starts with a read-only analysis phase so you inspect what exists before deciding to act.
2. **Deterministic Verification:** Operations re-read real Windows service states, CIM instances, and filesystem records to verify that a repair succeeded — never claiming fake success.
3. **Per-Operation Least Privilege:** WinTune runs as a standard non-elevated user. Administrator elevation via Windows UAC is prompted only when an individual operation requires it, with the exact approval count stated in advance.
4. **Zero Cloud, Zero Backend:** 100% offline and local-first. No user accounts, no analytics tracking, no background daemons, and zero network calls beyond standard Windows diagnostic probes.
5. **Sacred Data Boundaries:** WinTune never touches user documents, browser cookies/passwords/history, saved credentials, or Docker volumes.

<p align="center">

</p>

---

## ⚖️ WinTune vs. Commercial "PC Optimizers"

| Capability | Generic "PC Boosters" / Commercial Cleaners | WinTune Operations Cockpit |
| :--- | :---: | :---: |
| **Licensing** | Commercial, trialware, subscription nag screens | **100% Free & Open-Source (Apache-2.0)** |
| **Telemetry & Privacy** | Heavy background data collection & ad trackers | **Zero Telemetry — 100% Local-First** |
| **Verification Model** | Placebo counters, optimistic/fake "Issues Found" | **Verifiable CIM / API / Service Inspection** |
| **Privilege Model** | Runs permanently as Administrator (elevated daemon) | **Runs as Standard User; Per-Operation UAC** |
| **Registry Cleaning** | Blind registry wipers that risk Windows bricking | **Strictly Prohibited; Uses Native Windows APIs** |
| **User Data Safety** | Often clears browser logins, cookies, and temp DBs | **Hard-Guarded: Never Deletes Documents, Passwords, or Volumes** |
| **Audit Trail** | None or proprietary binary logs | **Detailed Machine-Readable JSON, HTML & TXT Reports** |

---

## 🚀 Downloads & Quick Distribution

Prebuilt signed release packages and standalone portable binaries are published on the [GitHub Releases](https://github.com/chandrahotha/WinTune/releases) page.

### Verified Release Artifacts (v2.0.1)

| Distribution Channel | Target File | Architecture | Description | SHA-256 Checksum |
| :--- | :--- | :---: | :--- | :--- |
| **Portable Executable** | [`WinTune-win-x64.exe`](artifacts/portable/WinTune-win-x64.exe) | `win-x64` | Standalone single-file executable. Runs directly without installation or .NET dependencies. | `9DEE55589A567928956762B6CBEA6E92E0876E17C1602D927F01E224166DFA5B` |
| **Setup Installer** | [`WinTune_v2.0.1_Setup_x64.exe`](installer/output/WinTune_v2.0.1_Setup_x64.exe) | `win-x64` | Inno Setup per-user installer (`PrivilegesRequired=lowest`). Adds Start menu shortcut, bundled license, and third-party notices. | `18E53DEE45F753F4060EA493B5B4ACC9227C162339F084B86FDE2684754A7CF2` |

> [!NOTE]
> Unsigned community builds may display Windows SmartScreen (*"Windows protected your PC"*). Click **More info → Run anyway** or verify the binary against the SHA-256 checksums published above.

---

## 🎛️ Operations Cockpit & Feature Catalog

The cockpit layout groups 26 comprehensive Windows maintenance operations into 5 dedicated functional domains:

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
*The automated test suite runs 173 comprehensive unit and integration tests covering marker parsing, script injection prevention, process handle disposal, elevation boundaries, and ViewModel state transitions.*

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
| [**`docs/legal/DISCLAIMER.md`**](docs/legal/DISCLAIMER.md) | Comprehensive "AS IS" warranty disclaimers and limitation of liability for high-risk system operations. |
| [**`docs/legal/TERMS_OF_SERVICE.md`**](docs/legal/TERMS_OF_SERVICE.md) | Terms of service, acceptable use boundaries, and corporate governance agreement. |
| [**`docs/legal/THIRD_PARTY_NOTICES.md`**](docs/legal/THIRD_PARTY_NOTICES.md) | Third-party dependencies and runtime component licenses. |
| [**`TRADEMARK.md`**](TRADEMARK.md) | Digi Tracks brand guidelines, product name protection, and trademark reservation. |
| [**`SECURITY.md`**](SECURITY.md) | Vulnerability disclosure policy, response SLAs, and security boundary claims. |
| [**`docs/PRIVACY.md`**](docs/PRIVACY.md) | Complete privacy contract detailing zero telemetry and 100% offline data processing. |

---

## ❓ Frequently Asked Questions (FAQ)

<details>
<summary><strong>Is WinTune completely free?</strong></summary>
Yes. WinTune is 100% free and open-source under the Apache License 2.0. There are no paid tiers, trials, subscriptions, or advertisements.
</details>

<details>
<summary><strong>Does WinTune touch my personal files, browser logins, or photos?</strong></summary>
Never. WinTune enforces strict safety boundaries. User documents, Desktop files, downloads, browser passwords, session cookies, saved forms, and Docker volumes are strictly excluded from all generic cleanup operations.
</details>

<details>
<summary><strong>Is WinTune a registry cleaner?</strong></summary>
No. WinTune does not modify or "clean" the Windows registry. Modern Windows does not benefit from arbitrary registry deletions, which often cause system instability. WinTune focuses exclusively on real disk reclamation, service repairs, and component integrity.
</details>

<details>
<summary><strong>Why does WinTune require UAC for some operations?</strong></summary>
WinTune adheres to the principle of least privilege. It runs with standard user rights by default and only invokes Windows UAC when an elevated action (such as DISM repair or print spooler service restarts) requires administrative permissions.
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
