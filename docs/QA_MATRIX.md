# QA Matrix

## Build

- Restore succeeds on a clean Windows machine.
- Release build produces the WPF executable.
- No application runtime dependency besides Windows/.NET runtime assumptions used by the published package.

## Functional

- Full Check completes without blocking the UI.
- Cancel/timeout paths do not leave child processes running.
- Safe cleanup skips locked files and logs failures.
- Browser cleanup refuses to run while supported browsers are open.
- Docker cleanup never invokes a volume prune.
- Drive optimization calls Windows' media-aware optimization path.
- UAC is requested only for elevated operations.
- Reports contain operation ID, summary, findings and event log.

## Edge cases

- No network adapter.
- Adapter up without gateway.
- DNS failure.
- No Docker installed.
- Docker daemon stopped.
- Drive almost full.
- Permission denied under cleanup target.
- No restore point support.
- Windows Update store locked.
- Device query unavailable.
- Security software blocks a query.

## Deployment validation

Test on clean Windows 10 and Windows 11 x64 systems, standard user and administrator contexts, SSD and HDD machines, Wi-Fi and Ethernet, with and without Docker Desktop, and with endpoint security software enabled.
