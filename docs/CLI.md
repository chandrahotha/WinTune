# WinTune CLI reference

`WinTune.exe` is a WPF application that also behaves as a console tool. Supplying **any** argument switches it
into headless mode: no window is created, work happens, and the process exits with a documented code. That makes
the same binary usable from a script, a scheduled task, or CI — no separate agent, no service, no second install.

```powershell
WinTune.exe --help
```

## Commands

| Flag | Purpose |
|------|---------|
| `--run <id>` | Run a single catalog operation. |
| `--profile <name\|json>` | Run a built-in profile (`safe`, `diagnose`, `health`) or inline JSON. |
| `--profile-file <path>` | Run a runbook JSON file. |
| `--describe <id>` | Print an operation's full contract — risk, escalation, rollback, reboot — without running it. |
| `--dry-run --run <id>` | Enumerate exactly what would change, then change nothing. |
| `--list-ops` | List every operation with its tier, category and elevation requirement. |
| `--ask "question"` | Answer a question from the local documentation corpus, with citations. A refusal is a real result: when the closest passage does not account for the question's terms, the answer says so and names the terms it could not account for. |
| `--json` | Emit a machine-readable JSON envelope on stdout. |
| `--quiet` / `-q` | Suppress progress lines. **Never** suppresses the audit log or reports. |
| `--version` | Print the version. |
| `--help` / `-h` / `-?` | Print usage. |

### Licensing (all verified offline; no network call is ever made)

| Flag | Purpose |
|------|---------|
| `--license-status [key]` | Show the installed license, or verify a key without installing it. |
| `--license-install <key>` | Install a license key. A missing key is a usage error; `--json` is never consumed as the key. |
| `--license-remove` | Remove the key and return to the Free tier. |

## Exit codes

These are a public contract. A number is never reused for a different meaning.

| Code | Meaning |
|------|---------|
| `0` | Success. |
| `2` | Usage error — unknown argument, or an operation name that does not exist. |
| `3` | A license is required for the requested work. |
| `4` | An operation failed, or was rolled back. |
| `5` | Completed, but needs user action (e.g. approval required). |
| `6` | Cancelled. |
| `7` | Partially completed. Review the findings. |
| `8` | Completed, but a restart is required before it takes effect. |
| `70` | Internal error. |

A failure outranks a pending restart: a run that failed **and** needs a restart exits `4`, not `8`. A successful
run that needs a restart exits `8` even when the operation itself completed. `--json` includes a
`rebootRequired` field.

## Escalation-only operations

`reset-network` is not directly invokable. `--run reset-network` and `--profile reset-network` exit `2` with an
explanation, and a runbook step naming it is refused. The reset is reachable only through the cockpit's repair
ladder after a diagnosis recommends it. `--describe reset-network` and `--dry-run --run reset-network` remain
available because they change nothing.

## Built-in profiles

| Profile | Steps |
|---------|-------|
| `safe` | `full-check` → `cleanup-safe` → `storage-analyze` |
| `diagnose` | `full-check` → `network-diagnose` → `storage-analyze` → `security-diagnose` |
| `health` | `full-check` → `cleanup-safe` → `performance-analyze` |

## Writing a runbook

A runbook is a JSON file naming operations in order. Only names in the catalog are accepted — there is no path
from a profile string to a shell, PowerShell or a process launch.

```json
{
  "name": "nightly",
  "description": "Diagnose, tidy, verify.",
  "steps": [
    { "operation": "full-check" },
    { "operation": "cleanup-safe" },
    { "operation": "storage-analyze", "label": "Confirm space was reclaimed" },
    { "operation": "performance-analyze", "stopOnFailure": false }
  ]
}
```

| Field | Meaning |
|-------|---------|
| `operation` (or `id`) | Required. A catalog operation name, matched case- and separator-insensitively. |
| `label` | Optional, shown in the report instead of the raw name. |
| `stopOnFailure` | Defaults to `true`. Set `false` to keep going after a failed step. |

A step may also be a bare string: `"steps": ["full-check", "cleanup-safe"]`.

Validation happens before anything runs. Unknown operations, duplicates, an empty `steps` array, a non-string
or non-object step, more than 64 steps, and a file over 256 KB are all rejected up front.

## JSON envelope

With `--json`, one envelope is written to stdout:

```json
{
  "status": "Completed",
  "profile": "nightly",
  "runbook": "nightly",
  "exitCode": 0,
  "durationSeconds": 12.418,
  "totalReclaimedBytes": 1825365000,
  "failedSteps": 0,
  "skippedSteps": 0,
  "steps": [
    { "operation": "full-check", "status": "Information", "summary": "Full check completed: 0 error(s)…" }
  ],
  "findings": [
    { "Severity": "Warning", "Title": "Drive C: Capacity High", "Detail": "91.4% used…" }
  ]
}
```

`skipped` in `steps[]` means the step was refused — typically because it is a paid operation and no license is
active. Free steps in the same profile still run.

## Examples

```powershell
# Nightly maintenance from Task Scheduler
WinTune.exe --profile safe --quiet

# One read-only diagnosis, machine-readable, for a dashboard
WinTune.exe --run full-check --json --quiet

# A runbook file, and stop if the first step fails
schtasks /Create /TN "WinTune - nightly" /TR "WinTune.exe --profile-file C:\ops\nightly.json --quiet" /SC WEEKLY /D SUN /ST 03:00 /F

# CI gate: fail the build if anything needs attention
WinTune.exe --run full-check --json --quiet
if ($LASTEXITCODE -ne 0) { Write-Host "WinTune exit code $LASTEXITCODE"; exit $LASTEXITCODE }

# Check the licence without installing it
WinTune.exe --license-status WT1-...
```

## Behaviour notes

- **A run prints its outcome to the console.** Without `--json`, each step's name, state label, summary,
  findings and next action are written to stdout as the run completes. `--quiet` suppresses these lines (and
  the progress lines); it **never** suppresses the audit log, history or reports.
- **Nothing reaches the network.** The only outbound request in the whole application is the optional
  connectivity probe during network diagnostics.
- **Reports are still written** in headless mode, under `%LOCALAPPDATA%\WinTune\reports`.
- **UAC still applies.** An operation that needs elevation prompts even with no window open; a cancelled prompt
  is reported as cancelled, not as failure.
- **`--quiet` is cosmetic.** It suppresses progress and outcome lines only. The audit trail, history and
  reports are unaffected, so a scheduled run is never silent about what it did.
- **Ctrl+C** cancels a headless run cleanly and exits with `6`.