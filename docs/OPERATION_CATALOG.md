# WinTune Operation Catalog

Every operation the shipped binary exposes, as `WinTune.exe --list-ops --json` reports it. The binary is the
authoritative catalog: this page is a snapshot updated for the 2026-10-30 hardening pass. Risk labels changed for
the operations that write state; the running build's `--list-ops` is always the current answer.
`WinTune.exe --describe <id>` prints the full contract of any operation below - risk, privilege, rollback,
reboot and preconditions - and is always current for the build you are running.

## Community operations (46)

| Id | Operation | Category | Risk | Elevated | Rollback | Preview | Verified |
|---|---|---|---|---|---|---|---|
| browser-cleanup | Browser cache cleanup | Cleanup | Safe | - | - | - | - |
| browsers-analyze | Browser cache analysis | Cleanup | ReadOnly | - | - | - | - |
| cleanup-deep | Deep component cleanup | Cleanup | Destructive | yes | Limited | - | - |
| cleanup-safe | Safe cache cleanup | Cleanup | Safe | - | - | - | - |
| developer-analyze | Developer cache analysis | Cleanup | ReadOnly | - | - | - | - |
| developer-cleanup | Developer cache cleanup | Cleanup | Safe | - | - | - | - |
| docker-analyze | Docker storage analysis | Cleanup | ReadOnly | - | - | - | - |
| docker-prune | Docker safe prune | Cleanup | Destructive | - | Limited | - | - |
| recycle-bin | Empty Recycle Bin | Cleanup | Destructive | - | None | - | - |
| safe-maintenance | Safe maintenance | Cleanup | Safe | - | - | - | - |
| battery-history | Battery charge and discharge history | Diagnostic | ReadOnly | - | - | - | - |
| crash-diagnostics | Bug check and application crash history | Diagnostic | ReadOnly | - | - | - | - |
| defender-signatures | Malware definition freshness | Diagnostic | ReadOnly | - | - | - | - |
| device-diagnose | Hardware and PnP diagnostics | Diagnostic | ReadOnly | - | - | - | - |
| event-diagnostics | Recent Windows error events | Diagnostic | ReadOnly | - | - | - | - |
| full-check | Full system check | Diagnostic | ReadOnly | - | - | - | - |
| hardware-errors | WHEA hardware error history | Diagnostic | ReadOnly | - | - | - | - |
| network-configuration | Proxy and WinHTTP configuration | Diagnostic | ReadOnly | - | - | - | - |
| network-diagnose | Network diagnostics | Diagnostic | ReadOnly | - | - | - | - |
| performance-analyze | Performance bottleneck analysis | Diagnostic | ReadOnly | - | - | - | - |
| peripherals-diagnose | Audio, Bluetooth and printer health | Diagnostic | ReadOnly | - | - | - | - |
| scheduled-tasks | Scheduled task inventory and failures | Diagnostic | ReadOnly | - | - | - | - |
| security-events | Security-relevant event log findings | Diagnostic | ReadOnly | - | - | - | - |
| security-posture | BitLocker, Secure Boot, TPM and UAC posture | Diagnostic | ReadOnly | - | - | - | - |
| service-inventory | Windows service inventory | Diagnostic | ReadOnly | - | - | - | - |
| sleep-configuration | Sleep, hibernate and Fast Startup configuration | Diagnostic | ReadOnly | - | - | - | - |
| storage-capacity | Volume, folder size and free-space pressure | Diagnostic | ReadOnly | - | - | - | - |
| storage-health | Disk health and system storage footprint | Diagnostic | ReadOnly | - | - | - | - |
| support-status | Windows build support status | Diagnostic | ReadOnly | - | - | - | - |
| system-diagnose | System health diagnostics | Diagnostic | ReadOnly | - | - | - | - |
| thermal | CPU thermal readings | Diagnostic | ReadOnly | - | - | - | - |
| update-health | Windows Update health | Diagnostic | ReadOnly | - | - | - | - |
| windows-services | Windows service health | Diagnostic | ReadOnly | - | - | - | - |
| repair-audio | Restart Windows Audio | Repair | Safe | yes | - | - | - |
| repair-bluetooth | Restart Bluetooth service | Repair | Safe | yes | - | - | - |
| repair-network | DNS and DHCP internet repair | Repair | Safe | yes | - | - | - |
| repair-printer | Reset Print Spooler | Repair | Destructive | yes | None | - | - |
| repair-windows | DISM and SFC component repair | Repair | Critical | yes | Limited | - | - |
| repair-windows-update | Windows Update store repair | Repair | Critical | yes | Supported | - | - |
| reset-network | Winsock and TCP/IP reset | Repair | Critical | yes | Limited | - | - |
| optimize-drives | Media-aware drive optimization | Storage | Safe | yes | - | - | - |
| storage-analyze | Drive capacity analysis | Storage | ReadOnly | - | - | - | - |
| battery-report | Generate Windows battery report | System | Safe | - | - | - | - |
| power-diagnose | Battery and power health | System | ReadOnly | - | - | - | - |
| security-diagnose | Defender and firewall health | System | ReadOnly | - | - | - | - |
| startup-analyze | Startup program inventory | System | ReadOnly | - | - | - | - |

## Pro operations (25)

| Id | Operation | Category | Risk | Elevated | Rollback | Preview | Verified |
|---|---|---|---|---|---|---|---|
| app-inventory | Installed program inventory | Applications | ReadOnly | - | - | - | - |
| app-removal-list | Show the programs nominated for removal | Applications | ReadOnly | - | - | - | - |
| app-uninstall | Uninstall the selected programs | Applications | Destructive | yes | None | - | - |
| app-uninstall-plan | Plan an uninstall and show its leftovers | Applications | ReadOnly | - | - | - | - |
| app-update-scan | Outdated application scan | Applications | ReadOnly | - | - | - | - |
| deferred-work-clear | Discard the deferred run record | Automation | Safe | - | - | - | - |
| maintenance-policy-set | Set the maintenance windows | Automation | Safe | - | - | - | - |
| maintenance-policy-show | Show the maintenance window policy | Automation | ReadOnly | - | - | - | - |
| reboot-status | Pending restart and deferred work | Automation | ReadOnly | - | - | - | - |
| custom-cleanup | Clean registered custom targets | Cleanup | Destructive | - | None | - | - |
| custom-cleanup-analyze | Analyze registered custom targets | Cleanup | ReadOnly | - | - | - | - |
| browser-privacy | Browser extensions and private data classification | Privacy | ReadOnly | - | - | - | - |
| data-posture | Windows diagnostic-data and local data inventory | Privacy | ReadOnly | - | - | - | - |
| recovery-readiness | Whether this machine could be recovered today | Recovery | ReadOnly | - | - | - | - |
| repair-dependencies | Ordering constraints between destructive operations | Recovery | ReadOnly | - | - | - | - |
| repair-journal | What previous repairs changed, and what can be reversed | Recovery | ReadOnly | - | - | - | - |
| analytics-trends | Metric trends, recurring faults and storage growth | Reporting | ReadOnly | - | - | - | - |
| baseline-assess | Assess the current state against this machine's baseline | Reporting | ReadOnly | - | - | - | - |
| baseline-capture | Record a snapshot and assess it against this machine's baseline | Reporting | Safe | - | - | - | - |
| baseline-export | Export the performance baseline as JSON | Reporting | Safe | - | - | - | - |
| benchmark-capture | Capture a performance snapshot | Reporting | Safe | - | - | - | - |
| evidence-corpus-report | Report the evidence corpus and verify its integrity | Reporting | ReadOnly | - | - | - | - |
| evidence-explain | Answer a question from the local documentation corpus, with citations | Reporting | Safe | - | - | - | - |
| history-export-csv | Export operation history as CSV | Reporting | Safe | - | - | - | - |
| history-export-json | Export operation history as JSON | Reporting | Safe | - | - | - | - |

## Technician operations (14)

| Id | Operation | Category | Risk | Elevated | Rollback | Preview | Verified |
|---|---|---|---|---|---|---|---|
| hardware-lifecycle | Battery, disk and startup health indicators with their evidence | Diagnostics | ReadOnly | - | - | - | - |
| support-bundle-inventory | What a support bundle would contain, without collecting it | Diagnostics | ReadOnly | - | - | - | - |
| remediation-certificate | What a handover certificate would record, from real history | Reporting | ReadOnly | - | - | - | - |
| approval-policy | Second-approval requirements, identity and outstanding approvals | Security | ReadOnly | - | - | - | - |
| operation-governance | Approved operations and organization exclusions | Security | ReadOnly | - | - | - | - |
| package-verify | Verify signed operation packages against the local trust store | Security | ReadOnly | - | - | - | - |
| publisher-list | Publishers this machine trusts, and any revocations | Security | ReadOnly | - | - | - | - |
| signed-runbook-list | Signed runbooks that would be admitted, without running any | Security | ReadOnly | - | - | - | - |
| batch-plan | Which operations can safely run at the same time, and why not | Technician | ReadOnly | - | - | - | - |
| checklist-inventory | Maintenance checklists and recorded incidents | Technician | ReadOnly | - | - | - | - |
| fleet-aggregate | Aggregate exported snapshots from several machines | Technician | ReadOnly | - | - | - | - |
| fleet-compare | Group exported snapshots by identical operation set | Technician | ReadOnly | - | - | - | - |
| machine-inventory | Labelled machines and reusable maintenance templates | Technician | ReadOnly | - | - | - | - |
| machine-selection | Filter recorded machine labels, without contacting anything | Technician | ReadOnly | - | - | - | - |

A dash in **Rollback** means the operation writes no state that needs undoing (it is read-only, or its
output is a file it created). A dash in **Preview**/**Verified** is a property of the operation's risk
class, not a missing feature: destructive and critical operations must implement previews, and the engine
refuses any that cannot.

`app-uninstall` runs through `UninstallCommandPolicy`: only a machine-wide MSI addressed by product code is
elevated; per-user MSIs, vendor EXEs and MSIX run with current rights, and a vendor uninstaller that requires
elevation is refused with a next action. It declares `RebootRequirement.Possible` because an installer may
report success with a pending restart; `--describe app-uninstall` shows the current contract.
