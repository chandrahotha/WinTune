# WinTune 2.0.1

## Digi Tracks Branding, Compact Cockpit, & Storage/Startup Inventory Upgrade

- **Brand & Visual Identity**:
  - Replaced `NATIVE COCKPIT` badge with a sleek `BY DIGI TRACKS` brand badge at the top telemetry header.
  - Replaced the bottom version tag with `WinTune 2.0.1 by Digi Tracks` in bold italic cyber-green styling with glowing drop-shadow effects.
  - Formatted and aligned all official documentation, security policies, and installer metadata under **Digi Tracks** enterprise governance with contact points at `contact@digitracks.com` and `security@digitracks.com`.

- **Startup Programs & Storage Review Auto-Population**:
  - Added `StartupService.ReadQuickInventory()` to immediately scan HKCU, HKLM, and Startup folder registries without delay upon launch.
  - Added `StorageService.GetDriveStorageItems()` to immediately discover, inventory, and format all fixed disk drives and partitions (used vs. free capacity, volume format, risk state).
  - Wired automatic initial inventory in `MainViewModel` constructor, ensuring `STARTUP PROGRAMS` and `STORAGE REVIEW` tabs are populated immediately when opening the application.
  - Removed aggressive collection wiping in `RunOperationAsync`, ensuring storage review findings remain preserved across unrelated maintenance operations.

- **Compact Layout & Higher Information Density**:
  - Compacted the Operations Cockpit action button grid (`MinHeight="46"`, `Padding="8,5"`, `Margin="3,2"`), reducing vertical footprint while keeping touch targets accessible.
  - Re-proportioned workspace split (`1.2*` action grid / `2.0*` review tabs) to award over 60% of vertical workspace to findings and review tabs.
  - Compacted item row heights, paddings, and font sizes across `DIAGNOSTIC FINDINGS`, `STORAGE REVIEW`, `STARTUP PROGRAMS`, and `MAINTENANCE HISTORY`, displaying 3-4x more actionable rows simultaneously without scrolling.

- **Clean Windows Error Logs & Report Pruning**:
  - Upgraded `EventDiagnosticsService` to parse JSON event structures and output human-readable log summaries (`Event {id} ({provider}): {cleanMsg}`) instead of dumping raw JSON strings.
  - Implemented automatic report pruning in `ReportService.PrunePreviousReports()`: older HTML, JSON, and TXT reports in `%LOCALAPPDATA%\WinTune\reports\` are cleaned up before generating new reports, guaranteeing only the latest report set exists in the folder.

- **P1 — Safety & Destructive Operations Hardened**:
  - **Spool Queue Cleanup**: Spool file clearance in `PeripheralRepairService` now strictly routes through `FileSafety.EnumerateFilesSafe`, validates against `FileSafety.IsApprovedCleanupRoot` and `PRINTERS` subpaths, checks `FileSafety.IsProtectedPath`, tracks skipped/locked items, and logs counts to `OperationContext`.
  - **Recycle Bin Irreversibility**: `CleanupService.EmptyRecycleBinAsync` logs the enumerated fixed drives and explicitly clarifies in dialogs and logs that the operation is permanent across all local drives with no rollback possible.
  - **Windows Update Rollback Assertions**: Helpers `TryRestoreStoreAsync`, `PruneStaleStoreBackupsAsync`, `TryRemoveStoreBackupAsync`, and `TryStartServicesAsync` now return boolean success state with `OperationContext` logging. Rollback operations use a dedicated 5-minute timeout window so external hangs cannot freeze recovery.
  - **Network Reset Reboot Verification**: `NetworkService.DeepResetAsync` now produces an explicit `Windows Restart Required` diagnostic finding with guidance to run `Diagnose Network` after rebooting.
  - **Drive Optimization Isolation**: Pre-flight analysis is logged per drive before execution. The PowerShell batch script wraps each drive in isolated try/catch blocks so a failure on one drive never aborts subsequent drives.
  - **Docker Prune Transparency**: Preserved 2-phase Analyze→Confirm flow, displaying reclaimable containers, images, and cache volumes directly inside the confirmation prompt.

- **P2 — Silent Catches & Dishonest Zeros Eliminated**:
  - Replaced all bare `catch {}` blocks across `AdminChecker.cs`, `StartupService.cs`, `RepairService.cs`, `PowerService.cs`, `SecurityService.cs`, `StorageService.cs`, `DuplicateFileService.cs`, `WindowsServiceHealthService.cs`, and `FileSafety.cs` with typed exception handlers and diagnostic context logging (`ctx.Log` / `Trace.TraceWarning`).
  - Embedded PowerShell scripts updated to emit `WINTUNE-PRUNE-WARN=`, `WINTUNE-RECOVERY-WARN=`, and `WINTUNE-START-WARN=` markers instead of silently swallowing errors.

- **P3 — Cancellation, Timeouts & Result Honesty**:
  - `FileSafety.CalculateSize`, `EnumerateFilesSafe`, and `EnumerateDirectoriesSafe` now support cancellation tokens and assert `ThrowIfCancellationRequested()` per batch.
  - Rollback and pruning operations employ dedicated linked timeout tokens (5 min, 10 min, 15 min).
  - External process launches in `AdvancedToolsService` and `ReportService` check for null process handles and handle `Win32Exception`.
  - Network reachability checks share a static `HttpClient` instance and pass cancellation tokens to Ping and HTTPS requests.

- **P4 — Build & Type Safety**:
  - Eliminated null-suppression operators (`!`) across `PowerService.cs`, `DuplicateFileService.cs`, and `SecurityService.cs`.
  - Added documentation comments in `WinTune.csproj` regarding runtime identifiers and standardized build scripts.
  - Expanded automated test suite from 167 to 173 tests covering new cancellation, warning markers, and reboot findings.

- **Test Suite Isolation**:
  - Updated `ServiceContainer` and `AppDataPaths` to support custom isolated root directories during test runs.
  - Isolated all `MainViewModelTests` to temporary directories, eliminating mock test entries (`Boom`, `After`, `Slow`) from polluting the user's persistent maintenance history.

---

# WinTune 2.0.0

## Operations Cockpit, Telemetry & Security Hardening Pass

- **Security & Handle Safety**:
  - Deterministic process handle disposal in `BrowserCleanupService.IsBrowserRunning`, `AdvancedToolsService.OpenTool`, and `ReportService.OpenFolder`, eliminating unmanaged handle leaks.
  - Hardened Explorer folder launches: quoted path arguments (`$"\"{path}\""`) and explicitly set `WorkingDirectory = Environment.SystemDirectory` to prevent path traversal, binary planting, or directory-injection attacks.
  - Unified privilege checking: eliminated redundant elevation methods in `CleanupService` and standardized on `AdminChecker.IsAdministrator()`.
  - Cancellation logging clarity: corrected `SafetyService` to report intentional user cancellation rather than contradictory or generic error states.
  - Restricted `DeveloperCleanupService` JetBrains target discovery: strictly targets only `caches`, `compile-server`, and `log` subdirectories under each product folder; never touches IDE configurations, license files, plugins, or source projects.
  - Batched print spooler repair: grouped `net.exe stop spooler`, elevated spool file purging (`.spl`/`.shd` in `System32\spool\PRINTERS`), and `net.exe start spooler` into a single elevated session emitting `WINKKIT-SPOOL-STOP-EXIT=`, `WINKKIT-SPOOL-CLEARED-BYTES=`, and `WINKKIT-SPOOL-START-EXIT=`. Halves UAC prompts from 2 to 1 and resolves non-elevated file access errors on the spool folder.

- **Structured Live Telemetry & Async Dispatch**:
  - Added `LiveActivityEntry` model featuring timestamp, diagnostic severity level, operation stage, clean summary message, expandable technical details, and tone mappings.
  - Non-blocking batched background dispatch: queued diagnostic events are dequeued in batches (up to 200) via `DispatcherPriority.Background`, preventing high-throughput process output from ever freezing or locking the WPF UI thread.
  - Live operation stage tracking (`CurrentStage`) and elapsed execution stopwatch (`OperationDuration`).
  - Observable subsystem telemetry properties across 6 core subsystems: Health, Storage, Services, Network, Security, and Power.

- **Operations Cockpit Redesign**:
  - Rebuilt `MainWindow.xaml` into a professional, dense Operations Cockpit with a ~75% workspace / ~25% persistent live activity side panel.
  - Top Telemetry Strip: brand mark, device/OS specifications, live health pill score, and primary action/cancel controls.
  - 6-Subsystem Telemetry Bar: instant status and color tone for Storage, Services, Network, Security, Power, and Overall Health.
  - Categorized Action Cockpit: 26 maintenance operations categorized into `Diagnostic`, `Cleanup`, `Repair`, `Storage`, and `System`, with category filter bar (`ALL`, `CLEANUP`, `REPAIR`, `STORAGE`, `DIAGNOSTIC`, `SYSTEM`), glyphs, and explicit UAC shield badges for elevated operations.
  - Multi-tab Review Workspace: tabbed navigation between Diagnostics & Findings, Storage & Drive health, Startup Programs inventory, and Historical Audit log.
  - Persistent Live Telemetry & Audit Side Panel: real-time live activity stream with severity chips and stage tags, active stage banner, stopwatch timer, and audit outcome summary card with direct report access.
  - Dark technical console styling adhering to color palette tokens: `#0B1020`, `#121A2B`, `#22304A`, cyan accent `#7CC4FF`, success `#5BD38D`, warning `#FFB74D`, error `#FF6B6B`. Full keyboard focus indicators, high-DPI scaling, and accessibility properties.

- **Test Suite Expansion**:
  - Expanded test suite from 156 to 166 unit and integration tests.
  - Added test coverage for 64-bit marker parsing (`ReadLong`), batched printer repair script structure and execution, JetBrains path safety, process handle disposal in `IsBrowserRunning`, structured live activity streaming, category filtering, elevation flag verification, and subsystem telemetry.
  - Verified 100% build pass on `dotnet build WinTune.sln -c Release` with 0 warnings and 0 errors, and 100% test pass on `dotnet test WinTune.sln -c Release` (166 passed, 0 failed).

## Interface polish and motion pass

- Animated the button feedback that used to hard-jump state. Hover and press on every button style
  (action, subtle, cancel) now move through opacity washes instead of instant background swaps:
  hover washes in over 120ms and fades back over 150ms, press snaps in over 80ms and releases over
  120ms (press is faster than release, so the click feels immediate), all with ease-out curves. The
  washes are driven by `DoubleAnimation` on `UIElement.Opacity`, so retargeting mid-motion starts
  from the current value — spamming hover never restarts an animation from zero — and the wash
  borders are hit-test invisible so they never intercept input.
- Gave both windows a 220ms ease-out fade-in on `Loaded` instead of popping open with no transition.
- Neutralised the health pill chrome: the pill hardcoded a green tint regardless of health, so
  Warning and Bad health rendered amber/red text on a green-bordered pill. The tone now stays in the
  text colour; the pill is neutral navy with the standard hover border.
- Themed tooltips in the dark chrome (background, border, type scale, rounded corners) — they were
  the last bright, stock-light surface left in the app.
- Brought the maintenance action tile titles up to the 14px heading size (they rendered at the 11px
  meta size inside 68px-tall primary action tiles) and moved the "ONE TOOL. EVERYTHING FROM HERE."
  heading onto the published type scale (18px) instead of a hardcoded 16.
- Added an accent-border keyboard focus indicator to the text box, which previously had no visible
  focus state for keyboard users.
- Wrapped the Advanced Tools list in the standard card treatment, matching every other panel.
- Deliberately not animated (the motion audit's frequency rules call for instant responses there):
  the console auto-scroll (high-frequency log appends — animation would lag behind the tail it
  exists to show), list item hover/selection, and the busy indicator. The full record of values and
  boundaries lives in [plans/001-ui-motion-and-polish.md](../plans/001-ui-motion-and-polish.md).


## Licensing: MIT to Apache License 2.0

- **Decision: [Apache-2.0](https://www.apache.org/licenses/LICENSE-2.0) — see [docs/legal/README.md](docs/legal/README.md) for the full recorded reasoning and the compatibility table.** The one-paragraph version: MIT covers copyright and stops there, so every downstream user has to rely on an implied patent licence that may or may not exist. For a tool whose entire value is *how* it elevates safely — an allowlisted Windows tool, the payload travelling as an argument, and hard refusal rules instead of escaping — Apache-2.0's express patent grant and its termination for anyone who sues over patents are the protection that makes enterprise and government adoption possible. Apache-2.0 is GPLv3-compatible and keeps commercial and closed-source redistribution fully permitted, so nothing about adoption is lost by switching.
- **What changed, mechanically:** `LICENSE` is now the Apache License 2.0 verbatim (11,358 bytes, LF); new `NOTICE` (Apache Section 4(d)); new `CODE_OF_CONDUCT.md` (Contributor Covenant 2.1 plus the project's safety rules); expanded `SECURITY.md` (supported versions, scope, safe harbour, disclosure); new `TRADEMARK.md` (Apache Section 6 grants no trademark rights, and this policy is what makes that reservation real for the WinTune name and artwork); new `docs/legal/` index with the recorded reasoning, the relicensing record, third-party notices, and a redistribution checklist; `README` badge/sections updated; executable metadata (`Company`, `Product`, `Copyright`, `PackageLicenseExpression` in `src/WinTune/WinTune.csproj`); and the installer now shows the licence for acceptance and ships `LICENSE`, `NOTICE`, and the third-party notices into `{app}`.
- **The earlier releases stay MIT.** Everything published up to and including 2.0.0 remains MIT for those artifacts — a licence already granted cannot be withdrawn retroactively, and nothing here tries to. Only new builds from this point forward are Apache-2.0.
- **Closed deliberately, not copied:** legal documents were requested modelled on the placement-OS repository. That repository does not exist publicly under your account (checked twice: the repos API list and the direct URL), so the legal set was written fresh against the actual code and verified facts — which executable is started with what elevation flag, which NuGet packages ship where, and what the Inno Setup licence actually permits. Nothing here is copied from another repo. A review of placement-OS remains a good future cross-check once it is public.
- **Two things the docs cannot claim yet (recorded in [docs/legal/README.md](docs/legal/README.md) as open items):** the self-contained `WinTune.exe` bundles the MIT-licensed .NET runtime but the publish output carries no runtime notices, so the `.NET LICENSE.txt`/`ThirdPartyNotices.txt` step is a planned build change, not a completed one; and the installer script edits are declarative until somebody rebuilds with Inno Setup and confirms the licence page plus the three installed files.

Rebranded from WinCare to WinTune: application name, namespaces, assembly, solution, scripts, CI workflow, installer and documentation. The application icon (`assets\WinTune.ico`, 16–256 px) is embedded in the executable and used by the Start Menu shortcut and the installer; the window brand mark is drawn from geometry and embedded in the assembly as base64, so no image file has to ship next to the executable; the installer uses a dedicated wizard image and its own AppId scope.

Production-oriented native Windows source release. Expanded cockpit actions, persistent history, richer reports, safer Docker pruning, duplicate-file hashing, peripheral repair helpers, power/battery tools, rollback attempt for Windows Update store reset, and self-contained win-x64 publish configuration.

## Production hardening pass

- **Closed the time-of-check/time-of-use hole in the elevation path.** Elevated work used to be written into a
  `.cmd` file under `%TEMP%` and then executed elevated through `runas`. Because that file was created by a
  non-elevated process in a location that process could still write to, anything able to replace it before
  Windows acted on it would have been executed with administrator rights. The payload now travels as an
  argument to an allowlisted Windows tool, so there is no file contents left to replace. Elevated arguments
  containing cmd metacharacters or line breaks are refused rather than escaped, and a command line above 7000
  characters is refused rather than silently truncated by `cmd.exe`.
- Hardened the elevated output channel: it moved out of `%TEMP%` into `%LOCALAPPDATA%\WinTune\elevated`, its
  name is claimed with `FileMode.CreateNew` before elevation starts, and both the folder and the file are
  rejected if they become reparse points. A read failure or a tampered output file now leaves a warning in the
  log instead of failing silently.
- Stopped multiplying UAC prompts. Windows cannot batch approvals, so each batched operation is one elevated
  session: Internet repair (2→1), network reset (2→1), drive optimization (2 per drive→1 per pass), Audio
  repair (4→1) and Bluetooth repair (2→1) were consolidated, and the Windows Update repair no longer asks for
  an approval to prune stale store backups unless a stale backup actually exists. Every confirmation dialog now
  states the exact number of administrator approvals before the operation starts.
- Batched elevated scripts report each command's result through explicit `WINKKIT-*` markers, and a missing
  marker is treated as failure rather than success.
- Removed the dead `settings.json` / `WinTuneSettings` surface. It had no readers and no writers, so it only
  implied behavior that did not exist; the unused `config` folder is no longer created.
- Documented the connectivity probe in `PRIVACY.md` (`NetworkService` sends an HTTPS `HEAD` request to
  `www.microsoft.com` to decide whether the internet is reachable, and resolves the same host with DNS).
- Stopped swallowing errors on user-visible paths: operation history writes/reads and the system-health probes
  now record what went wrong instead of silently returning empty data.
- Added `longPathAware` and `activeCodePage` (UTF-8) to the application manifest so deeply nested cache trees
  and non-ASCII names are handled correctly.
- Test coverage grew from 117 to 156, including the previously untested elevated launch path, the marker
  contract, the batched scripts, and a test that parses every generated elevated script with the real
  PowerShell parser and proves each still fits within the elevated command-line limit.

## Interface and robustness pass

- Wired the previously unbound CANCEL and ABOUT commands into the UI. CANCEL is now reachable while an operation runs, so long operations (DISM/SFC, disk scans) can be stopped.
- Corrected a footer layout defect where the action buttons and the version line overlapped in the same grid cell.
- Added a busy indicator and disabled-until-selected state to the Advanced Windows Tools window, replacing a button that silently did nothing.
- Colour-coded operation outcomes by severity, so a failure is no longer presented in the same calm blue as a success.
- Made the health badge reflect the actual score instead of always claiming good health.
- Added empty states for every list, so a first-time user no longer sees unexplained blank panels.
- Split static cards from interactive cards so panels that are not clickable no longer highlight on hover.
- Added visible keyboard focus states to all list items, accessible names for lists and buttons, and hid decorative glyphs from assistive technology.
- Fixed high-DPI layout: the window is now sized against the real monitor work area in device-independent pixels instead of the system value, which previously pushed the right-hand rail and header controls off-screen on scaled displays.
- Replaced a silently swallowed exception handler with one that records failures to the local log.
- Replaced arbitrary per-element font sizes with a small type scale, and consolidated unused styles.

## Windows build pass

The window brand mark is now generated from the master artwork by `scripts\brand-assets.ps1` and embedded in the assembly as base64, rendered with a soft glow in the main and Advanced Tools windows; the previous PNG resources are gone, which reduced the single-file publish from 74.9 MB to 68.55 MB and the installer from 69 MB to 63.61 MB. Fixed in the same pass: the `Admin:` and `Reclaimed:` labels displayed the literal binding markup, Windows 11 was reported as Windows 10 (the build number now decides the family), the default window size could exceed the working area on small or high-DPI displays, and `scripts\build.ps1`, `scripts\publish.ps1` and the CI workflow restored with the default configuration before a Release build (`NETSDK1047`), so a failed publish could report success.

---

### Engineering & Maintenance

WinTune 2.0.0 is developed and maintained by **Digi Tracks**.
- **Contact:** [contact@digitracks.com](mailto:contact@digitracks.com)
- **Support:** [support@digitracks.com](mailto:support@digitracks.com)
- **Website:** [https://digitracks.com](https://digitracks.com)
