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
- There is no settings file and no settings UI. An earlier `settings.json` surface existed in code but had no
  readers and no writers, so it was removed rather than left in place implying behavior that did not exist.
- This repository was authored on Windows and builds, tests and launches there, but Windows-specific runtime behavior across hardware, drivers, policy and OS builds is only partially verified. See `END_TO_END_BUILD.md` and the README disclaimer.
- Hardware-specific telemetry varies by vendor and permissions.
- Some Windows security or update configuration is controlled by enterprise policy and may not be changeable by WinTune.
- Docker analysis requires the Docker CLI and an accessible daemon.
- Browser cleanup intentionally targets only known cache paths; it does not promise to understand every Chromium/Firefox derivative.
- Driver installation is not automated by this version. Device diagnosis intentionally avoids random third-party driver sources.
- Restore point creation is best effort and Windows policy may prevent it.
- The main window sizes itself to the monitor work area in device-independent pixels and supports a 900×600 minimum. On very small working areas after DPI scaling, the window fills the available space; a compact or fully reflowable layout would be required for displays smaller than that.
- The window brand mark and the application icon are drawn from geometry by `scripts\brand-assets.ps1` into `src\WinTune\Branding\BrandAssets.Generated.cs` and `assets\WinTune.ico`; neither output may be edited by hand, and the script must be re-run after any change to the mark. The drawn mark is a flat simplification of the illustrative master artwork in `assets\WinTune-Icon.png`, so the icon does not carry that artwork's gradients, perspective tiles or wrench shading, and at 16 px it is still only a coarse glyph.
