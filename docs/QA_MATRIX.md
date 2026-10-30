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

## 2026-10-31 — first CI run and the evidence gate

CI run `41115155329` compiled on Linux and, on a Windows runner, built the app, executed 1,188 test cases,
published the self-contained executable and hashed it. Five cases failed; all five are recorded as
`BUG-040`–`BUG-044` in `BUGVILLA.md` and fixed. Four were defects in the assertions; the fifth was the evidence
engine answering a question it had no evidence for.

- [x] `dotnet build` on a Windows runner — pass (Release, 0 warnings).
- [x] `dotnet test` on a Windows runner — executed; first run 1,183/1,188, five failures fixed.
- [x] The CLI capturing tests pass on the Windows runner after `BUG-048` (output goes through a per-instance sink
      instead of `Console.SetOut`) — proven green in run `41136333755`.
- [x] `RuntimeSmokeTests.FullCheck_RunsRealDiagnosePipeline_OnThisMachine` green on a Windows runner after
      `BUG-046` — proven in run `41134030507`, where the diagnosis no longer launched PowerShell and the only failure
      was an unrelated evidence case (`BUG-047`).
- [x] `dotnet test` green on a Windows runner — run `41125512412`: `Failed: 0, Passed: 1189, Skipped: 0`.
- [ ] `dotnet test` green on a physical Windows 10 and Windows 11 machine — CI runs a Windows Server image; a
      desktop SKU is still unproven for UAC behaviour.
- [x] Evidence relevance: a question that shares one rare word with a passage is refused (`EvidenceTests`).
- [x] Concurrent database opens stay clear of shared cache and pooling (`DatabaseSeedTests`, `BUG-045`): six
      rounds of the four-way race plus the configuration pin passed on the Windows runner in `41129132056` and again
      in every Windows run since (`41129973736`, `41130824499`, `41131439903`, `41132211274`). Repeated passes at a
      race that already won once is still not proof it is dead — if this test fails again, reopen BUG-045 rather than
      re-running the badge.
- [x] HTML report escaping asserted as *no live markup + escaped payload present*, not as substring loss.
- [x] Audit log asserted structurally: forged fragments stay inside `message`, never in a field.

## 2026-10-30 hardening pass — Windows-only gates

**The automated suite has now executed on Windows.** CI run `41115155329` built the app on a Windows runner and
ran 1,188 cases: 1,183 passed and the five failures were fixed the same day (`BUG-040`–`BUG-044`). Everything in
this section that needs a *desktop* — UAC prompt counts, real uninstall classes, junction behaviour, DPI, theme
rendering, screen-reader labels, installer and MSIX — is still unexecuted, and `PROJECT_STATUS.md` records what was
verified by compile or harness on Linux instead. The local cross-published artifact is
`artifacts/publish/win-x64/WinTune.exe`, SHA-256
`4cbbdb12ebcb08934c15827091279b6003454c703fff3f06cd63c0a611c62b1c`; it has not been launched on Windows here.

### Build and tests

- [x] `dotnet build WinTune.sln -c Release` — 0 warnings, on Linux and on the Windows CI runner.
- [ ] `dotnet test WinTune.sln -c Release` — every test passes. **Executed on the Windows CI runner**, 1,183 of
      1,188 on the first run and 1,189 of 1,189 on the re-run (`41125512412`).
- [ ] New suites confirmed green on Windows: `UninstallCommandPolicyTests`, `ApprovalWithoutPreviewTests`,
      `RiskClassificationTests`, `ResetReachabilityTests`, `CliContractTests`, `LoggingTests`, `ThemeManagerTests`,
      `DialogServiceTests`, `UninstallCommandPolicyTests` — all green on run `41125512412`.

### Uninstall policy

- [ ] Machine-wide MSI: preview shows `msiexec.exe /x {GUID} /qn /norestart`, one UAC prompt, exit 3010 is
      reported as success + restart.
- [ ] Per-user MSI: runs without elevation.
- [ ] Vendor EXE: runs with current rights; a vendor EXE that requires elevation is refused with a next action,
      not escalated.
- [ ] MSIX: package name is quoted; an invalid identity is refused in preview.
- [ ] A registry command containing `cmd.exe`, `powershell.exe`, a relative path, an unquoted path with spaces or
      a shell metacharacter is refused with a reason.
- [ ] `ProcessRunner` refuses an elevated msiexec argument string that is not the canonical product-code uninstall.

### Escalation

- [ ] `WinTune.exe --run reset-network` exits 2 with the escalation-only message.
- [ ] `--profile reset-network` exits 2.
- [ ] A runbook containing `reset-network` refuses that step and does not execute it.
- [ ] `--describe reset-network` and `--dry-run --run reset-network` still work.
- [ ] Cockpit ESCALATE REPAIR runs diagnosis → repair, and only offers the reset after the diagnosis and a
      second preview confirmation.

### Approval and governance

- [ ] With a policy requiring second approval for a preview-less operation, the engine refuses without a grant and
      the operation body never runs.
- [ ] A prohibited operation is refused without a preview.
- [ ] `RestrictToApproved` refuses an unapproved operation from the cockpit, CLI, runbook and scheduled task.
- [ ] Exclusion wins when an operation is on both lists.

### UI

- [ ] Dark, light and high-contrast themes apply immediately and survive a restart.
- [ ] At 100%, 150% and 200% DPI, moving the window between monitors re-fits it and does not clip the header,
      tiles, filters or splitter.
- [ ] At 880×480, every tile is reachable by scrolling; filters wrap.
- [ ] The verdict pill is readable for READY, INFORMATION, CANCELLED, PARTIAL and FAILED.
- [ ] During an operation, all Pro tiles are disabled; after it, they re-enable.
- [ ] INSTALL LICENSE, REMOVE LICENSE, CHECK LICENSE and HISTORY JSON are reachable and do what their text says.
- [ ] Network and Security read "not checked" until a diagnosis runs.
- [ ] Closing while busy asks first and defaults to No.
- [ ] Every destructive confirmation uses the themed dialog and defaults to No; Enter does not accept a cleanup.
- [ ] The themed dialog is readable in dark, light and high-contrast themes and its message scrolls when long.
- [x] `public-ci.yml` passes end to end — runs `41125512412` and `41126410100` (2026-10-31): Linux compile, Windows
      build, 1,189 tests, publish and SHA-256 sidecar all green. The published artifact is not launched; the runner
      is a Windows Server image.
- [ ] `release.yml` produces both assets and SHA-256 sidecars. It has never run — the only tag (`v0.1.0`) predates
      the workflow by four weeks — so a new tag is its first execution and must be watched rather than assumed. The
      `v0.1.0` release assets are that older build and do not contain this round's fixes.
- [ ] Download the current build from the draft release `build-2026-10-31-main` and from a clean `git lfs pull`,
      and confirm both hashes equal `4cbbdb12ebcb08934c15827091279b6003454c703fff3f06cd63c0a611c62b1c` before
      either is called the current binary. The LFS route was verified this way once; a release-asset download has
      not been re-hashed by a second machine.
- [ ] Decide, in writing, whether `artifacts/` stays in LFS as builds accumulate or whether Releases become the
      only binary store. Free LFS is 1 GiB storage and 1 GiB monthly bandwidth; one build is 73 MB.
- [ ] Escape cancels, F5 refreshes, Alt access keys work; focus is visible.
- [ ] Operation status and result are announced by a screen reader (live region).
- [ ] Live activity stops auto-scrolling while the user is reading earlier lines.
- [ ] A failed report write produces a visible finding, not only a log line.
- [ ] The history search, count and MORE button work; MORE loads older runs up to the cap.

### CLI

- [ ] Partial success exits 7; reboot-pending success exits 8; failure still exits 4.
- [ ] `--json` includes `rebootRequired`.
- [ ] `--license-install --json` exits 2 and leaves `--json` set.
- [ ] `--license-install <key> --json` still parses both.
- [ ] `--run storage-analyze --quiet` still writes the report and history.
- [ ] `--dry-run` output is visible from a console and from Task Scheduler.

### Filesystem and data

- [ ] A junction planted after enumeration is not followed; the external file survives.
- [ ] `ProgramFilesX86` is protected.
- [ ] A browser profile (Edge/Chrome/Brave/Firefox) cannot be registered as a custom cleanup target; browser
      credential filenames are skipped.
- [ ] A failed `SaveMachine` call returns a Failed result with a finding instead of throwing.
- [ ] An unwritable audit log produces a visible warning and `HasWriteFailures` is true.
- [ ] An unwritable reports folder produces a visible warning and the history entry is still recorded.

### Packaging

- [ ] Installer and uninstaller run on Windows 10 and 11.
- [ ] MSIX package identity allows `%LOCALAPPDATA%\WinTune` and `schtasks.exe` registration (see `MSIX.md`).
