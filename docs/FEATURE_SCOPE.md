# Feature Scope

WinTune is a local-first Windows diagnostics, maintenance and repair application. It combines common operations
into one cockpit while keeping risky actions explicit, previewed and verified.

## Shipped capabilities

- **85 catalog operations** — 46 Community, 25 Pro and 14 Technician. `WinTune.exe --list-ops` is the
  authoritative list; [`OPERATION_CATALOG.md`](OPERATION_CATALOG.md) is the readable snapshot.
- **Diagnostics** — system health, performance, storage capacity, hardware/PnP, services, event logs, crashes,
  WHEA, Defender/firewall, power/battery, security posture, scheduled tasks, startup, network configuration,
  update health and support status.
- **Cleanup** — safe cache cleanup, deep component cleanup, Recycle Bin, browser caches, developer caches, Docker
  safe prune and registered custom targets. Deletion is allowlisted, reparse-aware and never touches documents,
  passwords, browser cookies/history or Docker volumes.
- **Repair** — DISM/SFC component repair, Windows Update store repair with rollback, DNS/DHCP repair, the
  Winsock/TCP reset ladder, and audio, Bluetooth and print-spooler repairs.
- **Storage** — drive analysis, large-file and SHA-256 duplicate review, and media-aware drive optimization.
- **Applications (Pro)** — installed-program inventory, update scan, uninstall planning and validated uninstall.
- **Reporting** — JSON, HTML and TXT on every run; PDF, baselines, benchmarks, signed bundles and history export
  in Pro.
- **Automation (Pro)** — headless CLI, JSON runbooks, batch planning, maintenance windows and Task Scheduler.
- **Cockpit** — operations and history search, dark/light/high-contrast themes, per-monitor DPI handling, an
  adaptive layout down to 880×480, themed keyboard-accessible dialogs, keyboard shortcuts, live-region
  accessibility and a LICENSE & PRO surface.
- **Local data** — SQLite history plus a JSONL audit mirror under `%LOCALAPPDATA%\WinTune`; a theme-only
  preference file. No cloud service, account or telemetry.

## Safety rules that shape the scope

- A destructive operation without a preview is refused, not run.
- A `Fixed` result requires a registered verification step; otherwise it is reported as partial.
- A reboot-pending result is not reported as success.
- Approval and `RestrictToApproved` are enforced by the engine even for operations with no preview.
- `reset-network` is escalation-only: the CLI and runbooks refuse it; only the diagnosis ladder can reach it.
- Registry uninstall strings are validated before any process starts; only a machine-wide MSI addressed by
  product code is elevated. Vendor uninstallers that require elevation are refused with a next action.
- File deletion re-checks reparse/offline attributes immediately before deleting.
- Browser profile roots cannot be registered as custom cleanup targets; browser credential files are protected by
  name, and the dedicated browser cleanup enumerates cache subdirectories only.

## Deliberately out of scope

- No registry cleaning.
- No deletion of user documents, browser passwords/cookies/history, or Docker volumes.
- No disabling of security products, arbitrary driver downloads, forced process killing or placebo
  "boost/optimizer" operations.
- No background service, user accounts, cloud backend or telemetry.
- No mobile or web frontend; WinTune is a Windows desktop application.

## Verification status

The current `main` build is compile- and harness-verified on Linux and has been cross-published as a
self-contained `win-x64` executable. The Windows test suite, UAC, uninstall classes, DPI/themes and installer/MSIX
have **not** been executed after the 2026-10-30 hardening pass. See [`PROJECT_STATUS.md`](../PROJECT_STATUS.md)
and [`QA_MATRIX.md`](QA_MATRIX.md).
