# Support Runbook

## When a user reports a problem

Ask the user to run **FULL CHECK** first and provide the generated HTML/JSON report.

For a networking issue, also run **FIX INTERNET** and provide the new report.

For a Windows corruption/update issue, run the respective repair operation and provide its operation ID.

For storage issues, use **STORAGE**, **LARGE FILES**, **DEVELOPER**, and **DOCKER** before deleting user data.

## Administrator approvals (UAC)

Windows cannot batch UAC approvals, so each elevated command is one prompt. WinTune batches each operation into
as few elevated commands as it can and the confirmation dialog states the exact count before starting. Current
expectations — use these to tell a user whether what they are seeing is normal:

| Operation | Approvals |
| --- | --- |
| Internet repair, network repair escalation (including a justified reset), drive optimization, audio repair, Bluetooth repair | 1 |
| Deep Cleanup, Printer repair | 2 |
| Windows repair | 4 |
| Windows Update repair | up to 4 (fewer when there is no stale update-store backup to prune) |

A network reset is not a first-line action. The cockpit's **ESCALATE REPAIR** runs diagnosis → DNS/DHCP repair
→ reset, and the reset is offered only after the diagnosis justifies it. `WinTune.exe --run reset-network` is
refused with exit code `2`; use the ladder instead.

If a user reports **more** prompts than the dialog announced, treat it as a defect and ask for the operation ID
from the report: it means a step is elevating more often than the announcement claims. If a user reports
**fewer**, the announced count is wrong rather than the operation being lucky.

A cancelled prompt is not a failure: WinTune reports the operation as cancelled and tells the user to re-run it
to verify system state, because the work may be partially applied.

## Headless runs and exit codes

When a user's scheduled task or script behaves unexpectedly, ask for the exit code and the JSON envelope:

| Code | Meaning |
| --- | --- |
| `0` | Success |
| `2` | Usage error (unknown flag/operation, or a direct `reset-network` attempt) |
| `3` | A licence is required |
| `4` | Failed, or rolled back |
| `5` | Completed but needs user action (e.g. approval) |
| `6` | Cancelled |
| `7` | Partially completed — review the findings |
| `8` | Completed, but a restart is required |
| `70` | Internal error |

`--quiet` suppresses progress only; the audit log, history and reports are still written. A partial or
reboot-pending run is deliberately non-zero — do not tell a user it succeeded.

## Uninstalling a program (Pro)

`app-uninstall` uses the validated command from `UninstallCommandPolicy`:

- A machine-wide MSI addressed by product code is the only uninstall started with administrator rights.
- Per-user MSIs, vendor EXEs and MSIX run with the user's current rights.
- A vendor uninstaller that demands elevation is refused with a next action; tell the user to use Windows
  Settings or run the vendor uninstaller themselves.
- Leftover data is reported, never deleted.

If the preview refuses a command, report the stated reason rather than suggesting a manual registry edit.

## Evidence-first support

Do not recommend repeated destructive resets without evidence. Review the operation log, findings and
verification status first. The support bundle inventory (`support-bundle-inventory`) lists what a bundle would
contain without collecting it.
