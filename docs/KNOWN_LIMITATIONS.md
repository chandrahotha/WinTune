# Known Limitations

- Windows cannot batch UAC approvals: every elevated process is one prompt. WinTune batches each operation into
  as few elevated commands as it can and the confirmation dialog states the exact number of approvals. As of
  this pass those numbers are: **1** for Internet repair, Network reset, Drive optimization, Audio repair and
  Bluetooth repair; **2** for Deep Cleanup and Printer repair; **4** for Windows repair and up to **4** for
  Windows Update repair.
  - Windows repair deliberately keeps DISM CheckHealth, DISM RestoreHealth and SFC as separate commands: each
    one produces evidence used to decide the outcome, and merging them into a single script would make a
    failure in one step silently skip the others.
  - Printer repair stops the spooler, clears the queue in-process through the same safety checks as other
    cleanup, then starts the spooler, so the queue-clearing step cannot be folded into one elevated script
    without moving file deletion into an elevated script.
  - Windows Update repair and Deep Cleanup each attempt a restore point first, which is its own elevated step.
- Drive optimization analyzes and optimizes every fixed drive inside one elevated session. That removes the
  two-prompts-per-drive behavior, but per-drive progress is now reported as each drive completes rather than
  streamed live, because `defrag` output cannot be streamed through an elevated redirect.
- Elevated output is captured in a per-user file under `%LOCALAPPDATA%\WinTune\elevated`, with a name claimed
  before elevation and reparse-point checks applied before the output is trusted. A program already running as
  the same user could still race that file in order to alter the *diagnostic text* WinTune displays or acts on.
  It can no longer cause code to run with administrator rights, because the privileged payload is an argument
  to an allowlisted Windows tool rather than a file whose contents are executed. A named-pipe transport with a
  parent-created server would close this remaining gap and is the intended next step.
- The elevated launch path, the per-user capture directory and the batched repair scripts are verified by
  source review, by unit tests over the launch plan and the generated scripts, and by parsing every generated
  script with the real PowerShell parser (and checking the worst-case elevated command line, currently 2040 of
  7000 characters). They have **not** been executed on a real machine. The `docs\DEPLOYMENT.md` checklist still
  has to be run on Windows 10 and Windows 11, as a standard user and as an administrator, with UAC cancelled,
  on HDD and SSD, and offline, before this build can be described as runtime-verified.
- The cockpit has a settings surface on the SETTINGS tab, and three preferences are persisted in
  `ui-preferences.json` under `%LOCALAPPDATA%\WinTune`: the theme, whether elevated output is captured over a
  named pipe, and the reports folder. Each of the three has a reader in the product — the theme through
  `ThemeManager`, the capture transport through `ProcessRunner`, the folder through the report services — which
  is the property the earlier `settings.json` surface lacked. That surface had readers and writers and no
  behavior, so it was removed rather than left in place implying behavior that did not exist. Adding a setting
  that nothing consults would repeat that mistake, so a new field belongs here only when some code path follows
  it.
- The named-pipe transport for elevated output is **opt-in and off by default**, for a stated reason: it
  removes the on-disk capture file from the trusted path, but it cannot restrict which same-user process
  connects to the pipe, because .NET offers no way to set a `PipeSecurity` on a named pipe server. Restricting
  that needs a native `CreateNamedPipe` call carrying an explicit SDDL, which is deliberately not added — an
  unverifiable primitive inside the elevation path is a worse risk than a named residual. The file transport
  remains the default, and the pipe may not become the default until it has passed the same manual QA matrix the
  file path has.
- This repository was authored on Windows and builds, tests and launches there, but Windows-specific runtime
  behavior across hardware, drivers, policy and OS builds is only partially verified. See `END_TO_END_BUILD.md`
  and the README disclaimer.
- **The 2026-10-30/31 hardening pass is CI- and harness-verified, not desktop-verified.** The Windows test suite is
  green on a Windows CI runner (`41125512412`: 1,189 of 1,189; the first attempt `41115155329` found five failures,
  since fixed). That runner is a Windows Server image and never launches the GUI, so what remains unverified is
  exactly the desktop half: UAC prompt counts, DPI and theme rendering, screen-reader behaviour, real uninstall
  classes, the installer, MSIX, and the published executable itself — which has not been started on any Windows
  machine in this environment. See `PROJECT_STATUS.md`.
- **Publishing is reproducible on a machine, not across machines.** Three publishes of one commit to three
  different output paths produced byte-identical executables, while CI's build of that same commit produced a
  different one. The informational version also embeds the source revision, so every commit changes the hash by
  design. No hash written into these documents can describe an artifact built elsewhere: verify the
  `WinTune.exe.sha256` sidecar published beside the download.
- **An unreadable governance file is treated as an empty policy.** The engine reports the read failure, but a
  previous `RestrictToApproved` setting cannot be recovered from a corrupt file. Repair or remove the file after
  reviewing the report; otherwise every non-excluded operation is allowed.
- **Evidence answers are refused when the wording does not match the documentation.** Retrieval is lexical over
  the shipped docs, and a question is answered only when the closest passage accounts for its terms (two of them,
  or at least half). A question phrased in words the documentation does not use returns `UNKNOWN` with the terms it
  could not account for, even though the answer may exist in prose somewhere in the corpus. There is no model, no
  synonym expansion and no paraphrase — that is the trade for an answer that can never contain a sentence the
  documentation does not contain.
- **Automated tests that touch a real machine inherit that machine's slowness.** `RuntimeSmokeTests` runs the real
  diagnosis pipeline, including real process launches, and on a shared CI runner a cold process start can consume a
  timeout budget that the query itself would never need (`BUG-046`). Timeouts here are safety limits, not
  performance targets, so a slow-machine failure in that class is a defect in what the code chooses to launch, not
  something to solve by raising the number.
- Hardware-specific telemetry varies by vendor and permissions.
- Some Windows security or update configuration is controlled by enterprise policy and may not be changeable by WinTune.
- Docker analysis requires the Docker CLI and an accessible daemon.
- Browser cleanup intentionally targets only known cache paths; it does not promise to understand every Chromium/Firefox derivative.
- Driver installation is not automated by this version. Device diagnosis intentionally avoids random third-party driver sources.
- Restore point creation is best effort and Windows policy may prevent it.
- The main window has an **880×480 DIP** minimum and sizes itself to the monitor work area in device-independent
  pixels. A 1366×768 display at 150% scaling leaves roughly 911×485 DIP, which now fits; the cockpit is compact at
  that size and its internal panels scroll. Visual verification at that size is still pending.
- **Vendor uninstallers run with the user's current rights.** Only a machine-wide MSI addressed by product code is
  elevated. A vendor uninstaller that insists on administrator rights is refused with a next action (use Windows
  Settings or run its own uninstaller), rather than silently escalated. This is a deliberate security trade-off.
- **`reset-network` is not directly invokable.** The CLI and runbooks refuse it; the cockpit offers it only as a
  level on the repair ladder, after a diagnosis justifies it.
- **FileSafety has a narrow residual race.** Deletion re-checks the file and its cached parent chain immediately
  before deleting, but a same-user process could still swap a parent after that verification. The approved-root
  allowlist remains the primary boundary.
- **Themed dialogs are compile-verified and covered by a headless regression test, but neither the test suite nor
  the visual behaviour has been run on Windows.** All cockpit confirmations and notices use `IDialogService`; the
  only native `MessageBox` left is the last-resort app-crash fallback. Localization is not implemented; all
  user-facing text is inline English.
- **The light and high-contrast themes are compile-verified, not screenshot-verified on Windows.** Their keys are
  checked by `ThemeManagerTests`; rendering, contrast and DPI behaviour still need the manual QA matrix.
- **Performance is instrumented, not benchmarked on Windows.** History and startup-inventory timings are written to
  the local audit log; no speed claim is made in this build.
- The window brand mark and the application icon are drawn from geometry by `scripts\brand-assets.ps1` into `src\WinTune\Branding\BrandAssets.Generated.cs` and `assets\WinTune.ico`; neither output may be edited by hand, and the script must be re-run after any change to the mark. The drawn mark is a flat simplification of the illustrative master artwork in `assets\WinTune-Icon.png`, so the icon does not carry that artwork's gradients, perspective tiles or wrench shading, and at 16 px it is still only a coarse glyph.
