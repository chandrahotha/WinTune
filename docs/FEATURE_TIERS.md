# WinTune — Complete Feature List: Free / Pro / Enterprise

Source of truth for what ships in each tier and what is deliberately never gated.

**Status:** Free tier complete and shipping. Pro tier implemented (see `plans/002-pro-enterprise-tiers.md`).
Enterprise tier is design-only and starts when the first organisation asks for it.

---

## Tier 1 — Free (Apache-2.0, forever free)

Target: individuals, hobbyists, students, single-machine users. Price: $0. Support: GitHub issues only.

### Diagnostic (read-only)

| # | Feature | What it does |
|---|---------|--------------|
| 1 | Full system check | Hardware, CPU, memory profile, drive allocation, uptime, security state |
| 2 | Performance bottlenecks | High-consumption processes, memory exhaustion, I/O pressure |
| 3 | Hardware & PnP devices | Devices with non-zero problem codes |
| 4 | Network diagnostics | Adapter state, gateway reachability, DNS |
| 5 | Windows service health | Critical service status and start types |
| 6 | Recent Windows errors | System event log, critical errors and driver warnings |
| 7 | Startup inventory | Run keys and startup folders, publisher and impact |
| 8 | Security health | Defender real-time protection, signature freshness, firewall profiles |
| 9 | Power & battery health | Battery wear, discharge rate, `powercfg` HTML report |

### Cleanup (path-guarded)

| # | Feature | What it does |
|---|---------|--------------|
| 10 | Safe cache cleanup | `%TEMP%`, prefetch, thumbnails, error dumps; locked-file tolerant |
| 11 | Deep component cleanup | Restore point, then DISM `/StartComponentCleanup` |
| 12 | Recycle Bin | Emptied across all fixed drives |
| 13 | Browser caches | Edge, Chrome, Brave, Firefox caches — never passwords, cookies or history |
| 14 | Developer caches | npm, pnpm, Yarn, NuGet, pip, Gradle, Cargo, VS Code, JetBrains |
| 15 | Docker safe prune | Stopped containers, unused networks, dangling images, build caches — **never volumes** |

### Repair & remediation

| # | Feature | What it does |
|---|---------|--------------|
| 16 | Windows component repair | DISM `/RestoreHealth` then `sfc /scannow` |
| 17 | Windows Update repair | Staged reset of `SoftwareDistribution` with rollback |
| 18 | Internet repair | DNS flush, DHCP release/renew, gateway check |
| 19 | Network reset | Winsock catalog and TCP/IP stack reset |
| 20 | Audio, Bluetooth, printer | Service restart and queue cleanup |

### Storage

| # | Feature | What it does |
|---|---------|--------------|
| 21 | Drive analysis | Capacity and volume health across NTFS and ReFS |
| 22 | Large file finder | Files over 1 GB, review-only |
| 23 | Duplicate scanner | Size bucketing then SHA-256, review-only |
| 24 | Drive optimization | Media-aware TRIM for SSD, defrag for HDD |

### Platform

JSON / HTML / TXT reports, report pruning, portable single-file executable, Inno Setup per-user installer,
live telemetry feeds, per-operation UAC elevation, zero telemetry, 100% offline, all data under
`%LOCALAPPDATA%\WinTune\`.

---

## Tier 2 — Pro ($49 one-time, per user)

Target: IT pros, MSPs, power users, small shops. Licence: per-user, commercial use allowed.
Support: documentation only, sold as-is. **Activation is fully offline — no phone-home, ever.**

| # | Feature | Where it lives |
|---|---------|----------------|
| 36 | Silent CLI & headless mode | `ProCliService`, `App.OnStartup` |
| 37 | Scheduled maintenance | `ScheduleService` (via `schtasks.exe`) |
| 38 | Custom runbook profiles | `RunbookService`, `OperationCatalog` |
| 39 | Exit codes & machine-readable output | `ProCliService`, `ExitCodes` |
| 40 | Headless operation runs | `RunbookService` + CLI |
| 41 | PDF executive reports | `PdfReportService`, `PdfDocument` |
| 42 | Benchmark mode | `BenchmarkService` |
| 43 | Signed report bundles | `ReportSigningService` |
| 44 | History export | `HistoryExportService` (CSV + JSON) |
| 45 | Multi-format export | `ReportService` + the exporters above |
| 46 | Advanced duplicate scanning | `AdvancedDedupService` (extra roots, network shares) |
| 47 | Custom cleanup targets | `CustomCleanupService` |
| 48 | Operation history store | Existing append-only JSONL (see note) |
| 49 | Report comparison | `HistoryExportService.BuildDiff` |
| 50 | Batch operation queue | `RunbookService` |
| 51 | Commercial use licence | Terms, not code |
| 52 | Lifetime updates | Policy |
| 53 | Roadmap vote | GitHub |
| 54 | Offline licence key | `ProLicensingService` |
| 55 | Priority bug fixes | Policy |

**Note on feature 48.** The plan called for a local SQLite database. The shipped implementation deliberately
keeps the existing append-only JSONL history store instead. Adding a database would introduce a binary file
format the application must then migrate and back up, and the dataset is small enough that a linear read is not
the bottleneck. The capability — querying past runs — is delivered through the export and diff features.

### Pro command line

```powershell
WinTune.exe --profile safe --quiet
WinTune.exe --run full-check --json --quiet
WinTune.exe --profile-file .\nightly.json
WinTune.exe --list-ops
WinTune.exe --license-status
WinTune.exe --license-install WT1-...
```

Exit codes: `0` success · `2` usage error · `3` license required · `4` operation failed ·
`5` user action required · `6` cancelled · `70` internal error. Full reference in [`docs/CLI.md`](docs/CLI.md).

---

## Tier 3 — Enterprise ($299 one-time, per organisation)

**Not built.** Designed, unshipped. Scope: signed MSI, air-gapped activation, multi-machine report
aggregation, fleet dashboard, bulk deployment scripts, audit log export, compliance baseline and drift
detection, runbook policy engine, local named-pipe API, custom operation SDK, SMART and hardware lifecycle
prognostics, white-label branding. Full design in [`plans/003-enterprise-tier.md`](plans/003-enterprise-tier.md).

---

## Sacred rules — never gated, in any tier

These are the promises that make the positioning work. They are enforced in code paths that no license check
guards, and there are tests asserting it (`SafetyBoundaryTests`, `ServiceContainerIntegrationTests`):

1. The safety model — path allowlist, UAC boundary, reparse protection, elevation allowlist.
2. Zero telemetry.
3. 100% offline operation.
4. All 22 base maintenance operations.
5. JSON, HTML and TXT reports.
6. No registry cleaning.
7. No nag screens.
8. No feature crippling in the Free tier.
9. No advertising.
10. No user accounts.

---

## Licensing, honestly

The product ships as one binary. Pro and Enterprise code paths are present in every copy and are gated at run
time by `ProLicensingService`, which verifies an HMAC-signed key locally.

**This is tamper-resistance, not tamper-proofing.** The signing secret is in the assembly, so anyone who patches
the binary can bypass the gate. That is the accepted trade-off for a local-first, single-file, no-server product
— and it is exactly why the sacred rules above are enforced structurally instead of being left to the license
check to uphold.

Verification never touches the network, so activation works on an air-gapped machine and a lost connection
cannot lock a paying customer out.