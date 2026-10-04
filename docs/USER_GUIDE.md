# WinTune User Guide

## First use

Open WinTune. The top cards show Windows build, machine, system drive free space, memory pressure and administrator status.

While an operation is running, select **CANCEL** in the LIVE OPERATION panel to stop it. A cancelled operation is reported as **CANCELLED**, with the advice to run it again and verify the system state before trusting the outcome.

## Full Check

Select **FULL CHECK** to run read-only diagnostics across system health, network, devices, storage, developer caches, startup, browsers, security, recent System errors and performance.

## Clean PC

Select **CLEAN PC** for approved temporary-file/cache cleanup. Locked files are skipped. The operation does not target user documents, saved passwords, browser cookies/history or Docker volumes.

## Browser

Select **BROWSER** to clean known browser-cache directories for Microsoft Edge, Google Chrome, Brave and Firefox. WinTune refuses to run while a browser is open, so close your browsers first. Cookies, saved passwords and browsing history are never part of this operation.

## Large files and duplicates

Select **LARGE FILES** or **DUPLICATES** to scan every fixed drive for review candidates (files over 1 GB / identical files over 10 MB). Results are review-only lists in the RESULT card; WinTune never deletes them automatically.

## Optimize Drives

Select **OPTIMIZE DRIVES** to use Windows media-aware drive optimization. Do not treat SSDs as HDDs; WinTune delegates the optimization choice to Windows.

## Fix Internet

Select **FIX INTERNET** for DNS flush + DHCP renewal with before/after connectivity checks. Verification is based on real DNS/HTTPS reachability. Use **NETWORK RESET** only when normal repair does not resolve the issue.

## Repair Windows

Select **REPAIR WINDOWS** to run DISM health/repair followed by SFC, with administrator approval. The DISM CheckHealth verdict is surfaced, and the SFC textual verdict decides when parsed (exit code is fallback for unrecognized output).

## Windows Update

Select **WINDOWS UPDATE** to stop update services and rebuild the SoftwareDistribution store by renaming it. On verified success the temporary backup is removed; stale `SoftwareDistribution.wintune-*` backups older than 7 days are pruned. Cancellation after rename attempts rollback.

## Developer

Select **DEVELOPER** to inspect and optionally clean known development caches. Project source folders are not targeted.

## Docker

Select **DOCKER** to inspect Docker disk usage and optionally run a safe prune that excludes volumes.

## Reports

Each operation writes JSON and HTML output under `%LOCALAPPDATA%\WinTune\reports`. Battery reports are `WinTune-Battery-<timestamp>.html` in that same reports folder.

## Elevation

Deep Cleanup warns up front when a target needs administrator rights and WinTune is not elevated; protected files are then skipped.
