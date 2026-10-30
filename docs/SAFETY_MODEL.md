# WinTune Comprehensive Safety Model & Security Architecture

**Product:** WinTune by Digi Tracks<br>
**Author / Governance:** Digi Tracks Engineering Team<br>
**Standard:** Enterprise Native Windows Maintenance Compliance

---

## 1. Executive Safety Principles

WinTune is engineered on the principle that **a maintenance tool must be significantly more reliable and trustworthy than the system it is diagnosing**. Where consumer-grade PC "cleaners" employ aggressive, speculative deletions and permanent administrator daemons, WinTune implements a strict, verifiable zero-trust architecture:

1. **Diagnose Before Remediation:** Every action starts with an unprivileged, read-only diagnostic phase.
2. **Preview Before Write:** An operation classified **Destructive** or **Critical** enumerates exactly what it will
   change, and shows that preview before it changes anything. The set shown is the set acted on. An operation that
   writes state and cannot show a preview is refused rather than run.
3. **Per-Operation Least Privilege:** WinTune runs as a standard user process (`asInvoker`). Administrator rights are requested exclusively at the boundary of individual actions requiring elevation.
4. **Verify Before Reporting:** An operation never claims "FIXED" without re-querying Windows APIs to verify the actual state.
5. **Sacred Data Immunity:** User documents, desktop files, photos, code repositories, browser credentials, cookies, and Docker volumes are strictly out of bounds.
6. **No Registry Cleaning:** WinTune does not delete arbitrary registry keys or claim to "clean" the Windows registry.

---

## 2. Operational Risk Classification

All operations within WinTune are categorized into four risk tiers. The risk label and the catalogue's read-only
flag must agree; `OperationCatalog` throws at composition time if they do not:

| Tier | Classification | Behavior & Authorization | Examples |
| :--- | :--- | :--- | :--- |
| **ReadOnly** | Read-Only Diagnostic | Completely non-destructive. Standard user permissions, no preview or rollback required. | Memory snapshots, disk capacity analysis, PnP device status, startup program inspection. |
| **Safe** | Rebuildable Maintenance | Deletes rebuildable caches or writes only into WinTune's own data/report directories. Standard user permissions; preview is not mandatory above this level. | Safe temporary cache cleanup, browser cache cleanup, developer cache purge, battery report generation, history export. |
| **Destructive** | Destructive Maintenance | Deletes files or state that cannot be restored by Windows. Requires a preview and states `RollbackSupport.None` when that is the truth. | Recycle Bin, deep cleanup, print queue, custom cleanup targets, program uninstall. |
| **Critical** | System-Level Remediation | Modifies core Windows components, network stacks, or driver states. Requires explicit Windows UAC confirmation, administrator elevation and a preview. | DISM component store repair, SFC file replacement, Windows Update service reset, TCP/IP stack reset. |

> **Prohibited Operations (Dangerous):** Generic deletion of user files, registry value truncation, forced process termination of arbitrary third-party software, and automated Docker volume deletion are strictly prohibited by the WinTune core architecture.

---

## 3. Privilege Model & Elevation Boundary

WinTune enforces strict operational isolation to prevent privilege escalation vulnerabilities:

### 3.1 Unprivileged Base Process (`asInvoker`)
The main WinTune cockpit runs under standard user credentials. It does not run with permanent elevation and does
not install a background Windows Service. It registers a scheduled task only when the user explicitly asks for
scheduled maintenance (a Pro operation); it never does so silently.

### 3.2 Fixed Tool Allowlist
When an operation requires elevation, WinTune does not invoke an arbitrary interpreter on behalf of external input.
Elevation is restricted to an allowlist of built-in Windows binaries, launched from a fixed `%SystemRoot%\System32`
working directory:
- `powershell.exe`
- `dism.exe`
- `sfc.exe`
- `net.exe`
- `netsh.exe`
- `ipconfig.exe`
- `defrag.exe`
- `msiexec.exe` — accepted only for a validated product-code uninstall, with the exact argument shape
  `/x {GUID} /qn /norestart`. Any other msiexec argument string is refused at the elevation boundary.

### 3.3 Argument Validation & Metacharacter Refusal
To prevent command injection, caller arguments are strictly validated. If any argument contains shell metacharacters (`&`, `|`, `<`, `>`, `^`, `%`, `(`, `)`, `"`, `!`) or newline characters, the execution is **immediately refused**. WinTune does not rely on fragile string escaping; unexpected characters result in hard rejection.

### 3.4 Isolated Output Capture
Because Windows does not support direct stdout redirection from elevated `runas` processes, output is captured via a temporary file created in `%LOCALAPPDATA%\WinTune\elevated\`:
- The output path is claimed using `FileMode.CreateNew` prior to process start.
- Reparse points, directory junctions, and symlinks are strictly rejected to prevent symlink traversal attacks.
- Output files are securely read and purged immediately following operation completion.

### 3.5 Predictable UAC Approval Dialogs
Windows provides no API to batch separate elevated processes into a single UAC prompt. WinTune combines commands into the minimum number of elevated sessions possible, and informs the user in advance of the exact number of UAC confirmations required (e.g., *"Requires 1 administrative approval. Continue?"*).

Cockpit confirmations are rendered by the themed `IDialogService`/`WinTuneDialog` rather than a native
`MessageBox`. Destructive confirmations default to **No**, and the preview text is the same contract text the
engine and CLI use. The native dialog remains only as a last-resort fallback if the themed window itself cannot be
created.

### 3.6 Registry uninstall commands are untrusted input

An uninstall entry under HKCU is writable by any process running as the user. WinTune therefore does not run the
registry string as a command. `UninstallCommandPolicy` parses it and either produces a validated command or a
stated refusal:

- Only a machine-wide MSI addressed by product code is elevated, and it is canonicalised to
  `msiexec.exe /x {GUID} /qn /norestart`.
- A per-user MSI, a vendor `.exe` and an MSIX removal run with the user's current rights. A vendor uninstaller
  that demands elevation is refused and the user is told to use Windows Settings; it is not escalated.
- Interpreters (`cmd`, `powershell`, `wscript`, `cscript`, `rundll32`, `mshta`, `regsvr32`, `wsl`, `bash`),
  relative paths, ambiguous unquoted paths and shell metacharacters are refused with a reason.
- MSIX package identities are validated against a safe character set and quoted.

This is what makes the statement "WinTune does not invoke arbitrary command interpreters" true for the uninstall
path as well as for its own repair scripts.

### 3.7 Approval and governance

The engine evaluates the second-approval policy and the approved-only governance list for every operation,
including operations that have no preview. A policy that marked a preview-less operation `SecondApproval` or
`Prohibited` therefore cannot silently do nothing. `RestrictToApproved` applies to the cockpit, CLI, runbooks and
scheduled tasks alike; exclusion wins when an operation is on both lists. An unreadable governance file is
reported, but it is treated as an empty policy — see the residual risk in `SECURITY_AUDIT.md`.

### 3.8 Escalation-only operations

`reset-network` is not directly invokable. `--run`, `--profile` and runbook steps refuse it; the cockpit ladder is
the only route and executes every level through `OperationEngine` after a diagnosis recommends that level. The
reset preview is shown before execution.

---

## 4. Filesystem Boundaries & Deletion Protection

WinTune implements a defense-in-depth filesystem protection model:

### 4.1 Approved Cleanup Roots Allowlist
Filesystem deletion is restricted strictly to an explicit allowlist defined in `FileSafety.ApprovedCleanupRoots`. A path that is not covered by this allowlist is rejected by `FileSafety.DeleteFilesUnder` even if it is writable:
- `%TEMP%` and `%LOCALAPPDATA%\Temp\`
- `%WINDIR%\Temp\`
- `%WINDIR%\SoftwareDistribution\Download\`
- `%LOCALAPPDATA%\CrashDumps\`
- Browser cache subdirectories (excluding cookies, history, and profile databases)
- Rebuildable developer package caches (`npm-cache`, `NuGet`, `pip`, `go-build`, JetBrains logs)

### 4.2 Sacred Data Blocklist
The following folders and files are permanently immune from deletion:
- `SpecialFolder.MyDocuments`, `Desktop`, `MyPictures`, `MyMusic`, `MyVideos`, `Downloads`
- User credentials, browser SQLite databases and session files (`Web Data`, `Cookies`, `Login Data`, `History`,
  `Bookmarks`, `places.sqlite`, `cookies.sqlite`, `logins.json`, `key3.db`, `key4.db`)
- Critical system files (`settings.json`, `NTUSER.DAT`, system hives)
- Docker persistent volumes (`/var/lib/docker/volumes` or WSL virtual disks)

A custom cleanup target inside an Edge, Chrome, Brave or Firefox profile is refused before any scan. The
dedicated browser-cache operation enumerates cache subdirectories only; it never targets a profile root.

### 4.3 Reparse Points & Cloud Hydration Avoidance
During disk and file scans, WinTune detects and skips:
- Reparse points, directory junctions, and volume mount points.
- Cloud-filtered files (`FileAttributes.Offline` / `RecallOnDataAccess` / `RecallOnOpen`), preventing unwanted file hydration or network latency.
- Operating system internal servicing trees (`C:\Windows\WinSxS`, `$Recycle.Bin`, `System Volume Information`).

Immediately before each delete, `DeleteFilesUnder` re-reads the file's attributes and verifies its parent chain up
to the cleanup root. A reparse point or offline attribute causes the file to be skipped, and unreadable attributes
fail closed. `ProgramFilesX86` is in the protected-root list. The same-user race after the parent chain has been
verified is a known residual limitation.

---

## 5. Process Lifecycle, Cancellation & Timeouts

To ensure the application never hangs or leaves zombie processes:
- Every external process execution (`ProcessRunner`, `PowerShellRunner`) is bound by a `CancellationToken` and a hard timeout (typically 15 to 30 seconds, up to 120 seconds for DISM).
- When a timeout or cancellation is triggered, the process tree is deterministically terminated and all process handles are disposed.
- All file scanning operations (`FindLargeFilesAsync`, `FindDuplicatesAsync`) check cancellation tokens continuously and emit live progress updates to prevent UI unresponsiveness.

---

## 6. Audit & Transparency

Every operation executed by WinTune generates an append-only local audit record:
- **Local JSONL Audit Log:** Stored in `%LOCALAPPDATA%\WinTune\logs\wintune.jsonl`. A write failure is recorded to
  `Trace` and surfaced once in the cockpit; it is not silently swallowed.
- **Latest Formatted Reports:** Generated in `%LOCALAPPDATA%\WinTune\reports\` as executive HTML, structured JSON,
  and plain text. A report-write failure is shown as a finding and a live-activity entry.
- **Pruning Policy:** When a new report is generated, older reports are automatically pruned so strictly only the
  latest report set is maintained in the folder.

---

## 7. Security Reporting

Use the repository's private vulnerability reporting channel described in [`SECURITY.md`](../SECURITY.md).
