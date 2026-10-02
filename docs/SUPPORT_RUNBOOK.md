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
| Internet repair, Network reset, Drive optimization, Audio repair, Bluetooth repair | 1 |
| Deep Cleanup, Printer repair | 2 |
| Windows repair | 4 |
| Windows Update repair | up to 4 (fewer when there is no stale update-store backup to prune) |

If a user reports **more** prompts than the dialog announced, treat it as a defect and ask for the operation ID
from the report: it means a step is elevating more often than the announcement claims. If a user reports
**fewer**, the announced count is wrong rather than the operation being lucky.

A cancelled prompt is not a failure: WinTune reports the operation as cancelled and tells the user to re-run it
to verify system state, because the work may be partially applied.

## Evidence-first support

Do not recommend repeated destructive resets without evidence. Review the operation log, findings and verification status first.
