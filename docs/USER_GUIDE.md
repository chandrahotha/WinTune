# WinTune User Guide

## First use

Open WinTune. The top cards show Windows build, machine, system drive free space, memory pressure and
administrator status. The Network and Security cards start as **not checked** and only change after a real
diagnosis; the header's theme button cycles system, dark and light, and follows Windows high-contrast when that is
active.

While an operation is running, select **CANCEL** in the LOCAL ACTIVITY panel to stop it. A cancelled operation is
reported as **CANCELLED**, with the advice to run it again and verify the system state before trusting the
outcome. Closing the window while an operation is running asks first and defaults to keeping WinTune open.
Confirmations and notices are themed; destructive confirmations default to **No**.

## Finding an operation

Use the search box above the action tiles to filter by operation name, description or category. The category
buttons (ALL, DIAGNOSTIC, CLEANUP, REPAIR, STORAGE, SYSTEM, AUTOMATION) combine with the search. F5 refreshes the
system snapshot; Escape cancels a running operation.

## Full Check

Select **FULL CHECK** to run read-only diagnostics across system health, network, devices, storage, developer caches, startup, browsers, security, recent System errors and performance.

## Clean PC

Select **CLEAN PC** for approved temporary-file/cache cleanup. Locked files are skipped. The operation does not target user documents, saved passwords, browser cookies/history or Docker volumes.

## Browser

Select **BROWSER** to clean known browser-cache directories for Microsoft Edge, Google Chrome, Brave and Firefox.
WinTune refuses to run while a browser is open, so close your browsers first. Cookies, saved passwords and
browsing history are never part of this operation. A browser profile cannot be registered as a custom cleanup
target, and browser credential files are protected against deletion.

## Large files and duplicates

Select **LARGE FILES** or **DUPLICATES** to scan every fixed drive for review candidates (files over 1 GB / identical files over 10 MB). Results are review-only lists in the RESULT card; WinTune never deletes them automatically.

## Optimize Drives

Select **OPTIMIZE DRIVES** to use Windows media-aware drive optimization. Do not treat SSDs as HDDs; WinTune delegates the optimization choice to Windows.

## Fix Internet

Select **FIX INTERNET** for DNS flush + DHCP renewal with before/after connectivity checks. Verification is based
on real DNS/HTTPS reachability. If the diagnosis still shows a network-stack problem, use **ESCALATE REPAIR**: it
diagnoses first, tries the weaker repair, and offers the Winsock/TCP reset only when the diagnosis justifies that
level. The reset is never a first-line button and is not directly runnable from the CLI.

## Repair Windows

Select **REPAIR WINDOWS** to run DISM health/repair followed by SFC, with administrator approval. The DISM CheckHealth verdict is surfaced, and the SFC textual verdict decides when parsed (exit code is fallback for unrecognized output).

## Windows Update

Select **WINDOWS UPDATE** to stop update services and rebuild the SoftwareDistribution store by renaming it. On verified success the temporary backup is removed; stale `SoftwareDistribution.wintune-*` backups older than 7 days are pruned. Cancellation after rename attempts rollback.

## Developer

Select **DEVELOPER** to inspect and optionally clean known development caches. Project source folders are not targeted.

## Docker

Select **DOCKER** to inspect Docker disk usage and optionally run a safe prune that excludes volumes.

## Reports

Each operation writes JSON, HTML and TXT output under `%LOCALAPPDATA%\WinTune\reports`. Battery reports are
`WinTune-Battery-<timestamp>.html` in that same reports folder. If a report cannot be written, the operation
result still appears in the cockpit and history, and a visible finding says the report was not saved.

## History

The **MAINTENANCE HISTORY** tab lists the most recent runs. Use the search box to filter by operation, name or
summary. **MORE** loads older runs, up to the local cap.

## Theme and accessibility

The button in the header cycles **SYSTEM → DARK → LIGHT** and remembers the choice in
`%LOCALAPPDATA%\WinTune\ui-preferences.json`. When Windows is in a high-contrast scheme, WinTune follows the
system colours instead of its own palette. The cockpit supports F5 to refresh, Escape to cancel, Alt access keys
on the header actions, and a live region for operation status and results. Search boxes and the theme toggle have
accessible names.

## Licensing

Paid capabilities are listed in the **LICENSE & PRO** tab whether or not a licence is installed; nothing in the
Community edition is hidden or disabled. **CHECK LICENSE** re-reads the local licence, **INSTALL LICENSE** installs
a `WT1-` key copied to the clipboard, and **REMOVE LICENSE** returns to Community. All verification is local; no
activation server is contacted.

## Elevation

Deep Cleanup warns up front when a target needs administrator rights and WinTune is not elevated; protected files are then skipped.

## Uninstalling a program (Pro)

The application-lifecycle operations use a validated form of the program's own uninstall command. A machine-wide
MSI addressed by product code is the only command started with administrator rights. A vendor uninstaller that
requires elevation is reported with a next action instead of being escalated; use Windows Settings or run the
program's own uninstaller and approve the prompt yourself. Leftover data is reported, never deleted.
