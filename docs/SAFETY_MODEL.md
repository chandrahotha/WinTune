# WinTune Comprehensive Safety Model & Security Architecture

**Product:** WinTune by Digi Tracks  
**Author / Governance:** Digi Tracks Engineering Team (`contact@digitracks.com`)  
**Standard:** Enterprise Native Windows Maintenance Compliance

---

## 1. Executive Safety Principles

WinTune is engineered on the principle that **a maintenance tool must be significantly more reliable and trustworthy than the system it is diagnosing**. Where consumer-grade PC "cleaners" employ aggressive, speculative deletions and permanent administrator daemons, WinTune implements a strict, verifiable zero-trust architecture:

1. **Diagnose Before Remediation:** Every action starts with an unprivileged, read-only diagnostic phase.
2. **Per-Operation Least Privilege:** WinTune runs as a standard user process (`asInvoker`). Administrator rights are requested exclusively at the boundary of individual actions requiring elevation.
3. **Verify Before Reporting:** An operation never claims "FIXED" without re-querying Windows APIs to verify the actual state.
4. **Sacred Data Immunity:** User documents, desktop files, photos, code repositories, browser credentials, cookies, and Docker volumes are strictly out of bounds.
5. **No Registry Cleaning:** WinTune does not delete arbitrary registry keys or claim to "clean" the Windows registry.

---

## 2. Operational Risk Classification

All operations within WinTune are categorized into three distinct operational risk tiers:

| Tier | Classification | Behavior & Authorization | Examples |
| :--- | :--- | :--- | :--- |
| **SAFE** | Read-Only Diagnostic | Completely non-destructive. Executes with standard user permissions. Requires no confirmation. | Memory snapshots, disk capacity analysis, PnP device status, startup program inspection, battery report generation. |
| **REVIEW** | Reversible Maintenance | Deletes rebuildable temporary data or reconfigures transient network/service state. Displays exact approval prompts. | Safe temporary cache cleanup, browser cache cleanup, developer build cache purge, print spooler reset. |
| **CRITICAL** | System-Level Remediation | Modifies core Windows components, network stacks, or driver states. Requires explicit Windows UAC confirmation and administrator elevation. | DISM component store repair, SFC file replacement, Windows Update service reset, TCP/IP stack reset. |

> **Prohibited Operations (Dangerous):** Generic deletion of user files, registry value truncation, forced process termination of arbitrary third-party software, and automated Docker volume deletion are strictly prohibited by the WinTune core architecture.

---

## 3. Privilege Model & Elevation Boundary

WinTune enforces strict operational isolation to prevent privilege escalation vulnerabilities:

### 3.1 Unprivileged Base Process (`asInvoker`)
The main WinTune cockpit runs under standard user credentials. It does not run with permanent elevation, and it never installs a background Windows Service or scheduled task.

### 3.2 Fixed Tool Allowlist
When an operation requires elevation, WinTune does not invoke arbitrary command interpreters. Elevation is restricted to an allowlist of built-in, trusted Windows binaries located strictly in `Environment.SystemDirectory`:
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
- User credentials, browser SQLite databases (`Web Data`, `Cookies`, `Login Data`, `History`)
- Critical system files (`settings.json`, `NTUSER.DAT`, system hives)
- Docker persistent volumes (`/var/lib/docker/volumes` or WSL virtual disks)

### 4.3 Reparse Points & Cloud Hydration Avoidance
During disk and file scans, WinTune detects and skips:
- Reparse points, directory junctions, and volume mount points.
- Cloud-filtered files (`FileAttributes.Offline` / `RecallOnDataAccess` / `RecallOnOpen`), preventing unwanted file hydration or network latency.
- Operating system internal servicing trees (`C:\Windows\WinSxS`, `$Recycle.Bin`, `System Volume Information`).

---

## 5. Process Lifecycle, Cancellation & Timeouts

To ensure the application never hangs or leaves zombie processes:
- Every external process execution (`ProcessRunner`, `PowerShellRunner`) is bound by a `CancellationToken` and a hard timeout (typically 15 to 30 seconds, up to 120 seconds for DISM).
- When a timeout or cancellation is triggered, the process tree is deterministically terminated and all process handles are disposed.
- All file scanning operations (`FindLargeFilesAsync`, `FindDuplicatesAsync`) check cancellation tokens continuously and emit live progress updates to prevent UI unresponsiveness.

---

## 6. Audit & Transparency

Every operation executed by WinTune generates a complete, immutable audit record:
- **Local JSONL Audit Log:** Stored in `%LOCALAPPDATA%\WinTune\logs\win-tune.jsonl`.
- **Latest Formatted Reports:** Generated in `%LOCALAPPDATA%\WinTune\reports\` as executive HTML, structured JSON, and plain text.
- **Pruning Policy:** When a new report is generated, older reports are automatically pruned so strictly only the latest report set is maintained in the folder.

---

## 7. Contact & Security Inquiries

For security vulnerability disclosures, enterprise governance reviews, or architectural audits:

**Digi Tracks**  
- Security Disclosures: [security@digitracks.com](mailto:security@digitracks.com)  
- General Inquiries: [contact@digitracks.com](mailto:contact@digitracks.com)  
- Website: [https://digitracks.com](https://digitracks.com)
