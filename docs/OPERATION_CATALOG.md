# WinTune Operation Catalog

| Operation | Mode | Risk | Verification |
|---|---|---|---|
| Full System Check | Diagnose | Safe | Finding summary |
| Safe Cleanup | Repair | Safe | Recalculate selected locations |
| Deep Cleanup | Repair | Review | DISM exit code + report |
| Empty Recycle Bin | Repair | Review | Shell return code |
| Browser Cache Cleanup | Repair | Review | Browser cache folders rechecked |
| Developer Cache Cleanup | Repair | Review | Target folders rechecked |
| Docker Analyze | Diagnose | Safe | docker system df |
| Docker Safe Prune | Repair | Review | individual prune exit codes; volumes excluded |
| Large File Scan | Diagnose | Safe | filesystem enumeration |
| Duplicate Scan | Diagnose | Safe | SHA-256 duplicate groups |
| Drive Optimization | Repair | Review | Windows `defrag /O /V` output |
| Internet Repair | Repair | Review | before/after DNS + HTTPS re-test; reachability decides, not exit codes |
| Network Reset | Repair | Review | command exit codes; reboot flagged |
| Windows Repair | Repair | Review | DISM CheckHealth acted on + RestoreHealth + SFC verdict parse + service verification |
| Windows Update Repair | Repair | Review | service verification + store rename; backup removed on success, 7-day stale prune, cancel rollback |
| Device Health | Diagnose | Safe | PnP problem codes |
| Audio Repair | Repair | Review | restart + verify running |
| Bluetooth Repair | Repair | Review | restart + verify running |
| Printer Repair | Repair | Review | spooler restart + verify running + queue recheck |
| Startup Analysis | Diagnose | Safe | registry/startup inventory |
| Performance Analysis | Diagnose | Safe | process/resource snapshot |
| Security Health | Diagnose | Safe | Defender/Firewall queries |
| Windows Error Analysis | Diagnose | Safe | event-log query |
| Power Diagnostics | Diagnose | Safe | battery WMI query |
| Battery Report | Repair/Generate | Safe | output file existence in WinTune reports folder |
