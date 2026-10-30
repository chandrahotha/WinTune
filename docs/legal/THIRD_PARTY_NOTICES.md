# Third-party notices

WinTune is licensed under the [Apache License 2.0](../../LICENSE). This file records the third-party code
and tools that are bundled with WinTune, invoked by it, or used to build it — and what each one requires.

There are two categories, and the distinction matters legally:

- **Redistributed**: code that ships inside the installer or the standalone executable, so its own licence
  obligations travel with the build.
- **Invoked**: tools that are already part of Windows, or already installed on the machine, which WinTune
  starts but never ships. No attribution obligation attaches to starting them, but their own licences govern
  them while they run.

## Redistributed code

### The .NET runtime and WPF

The Release build is published self-contained (`SelfContained=true`, `PublishSingleFile=true`,
`RuntimeIdentifier=win-x64`), so the .NET runtime and the Windows Desktop (WPF) framework are bundled
inside `WinTune.exe` rather than assumed present. See
[`scripts/publish.ps1`](../../scripts/publish.ps1) and
[`src/WinTune/WinTune.csproj`](../../src/WinTune/WinTune.csproj).

- **Components**: the .NET runtime, the .NET class libraries, the Windows Desktop framework, and the native
  platform components they carry.
- **Licence**: MIT for the framework, plus the third-party notices that ship with the SDK for the native
  components it redistributes.
- **Copyright**: .NET Foundation and Contributors; Microsoft Corporation.
- **Obligation**: an MIT-licensed redistribution must carry the copyright and permission notices, and the
  native components carry their own notices.

**Status: not yet satisfied in the shipped installer.** The publish output contains only `WinTune.exe` and
`WinTune.pdb`; the runtime's own notices do not travel with it. The files a redistributed self-contained
runtime should carry are installed next to the .NET SDK on the build machine:

| File | Typical location | Size |
| --- | --- | --- |
| .NET licence | `C:\Program Files\dotnet\LICENSE.txt` | ~9 KB |
| .NET third-party notices | `C:\Program Files\dotnet\ThirdPartyNotices.txt` | ~79 KB |
| WindowsDesktop (WPF) licence | `...\sdk\<version>\Sdks\Microsoft.NET.Sdk.WindowsDesktop\LICENSE.TXT` | ~1 KB |
| WindowsDesktop (WPF) notices | `...\sdk\<version>\Sdks\Microsoft.NET.Sdk.WindowsDesktop\THIRD-PARTY-NOTICES.TXT` | ~3 KB |

Two ways to close this, both acceptable:

1. Copy those files into the publish output so the installer deploys them — the `[Files]` entry in
   [`installer/WinTune.iss`](../../installer/WinTune.iss) already recurses over the publish directory.
2. Reference them from the installed documentation instead.

Option 1 is the project's intent. Until it happens, this section is a truthful statement of an outstanding
obligation, not a claim of compliance.

### WinTune's own brand artwork

`assets\WinTune.ico`, `assets\WinTune-Wizard.bmp`, `assets\WinTune-Icon.png`, and the brand mark generated
into `src\WinTune\Branding\BrandAssets.Generated.cs` by `scripts\brand-assets.ps1` are original work made
for this project. They are not derived from a stock icon library, a font, or anyone else's brand, so no
third-party attribution attaches to them. Their *use* is governed by [TRADEMARK.md](../../TRADEMARK.md).

## Build-time tools (used, not redistributed)

### Inno Setup 6.x

Used to build the WinTune installer (`WinTune_v<version>_Setup_x64.exe`). Inno Setup itself is never
redistributed, and its licence grants
anyone permission to use it for any purpose — expressly including commercial applications — and to
distribute the installers it produces. The conditions that matter for the installer WinTune ships:

- Do not misrepresent the origin of the tool, and mark modified versions as modified. WinTune ships the
  standard tool output untouched and claims no authorship of it.
- Binary forms must retain the copyright notices and web-site addresses that are in place. The setup engine
  embedded in the installer is the tool's unmodified engine with its notices intact.

Acknowledgement, in the spirit of the licence ("an acknowledgment in the product documentation would be
appreciated but is not required"): **WinTune's installer is built with Inno Setup, by Jordan Russell and
Martijn Laan — https://jrsoftware.org/isinfo.php.** Inno Setup separately asks its commercial users to
purchase a licence; that is a request from its authors, not a condition of the permission quoted above.

### Test-only NuGet packages

These are restore-time dependencies of `tests/WinTune.Tests/WinTune.Tests.csproj`. They are used to build and
run the test suite only, and are never part of the shipped `WinTune.exe`, the installer, or a release archive:

| Package | Version | Licence | Notes |
| --- | --- | --- | --- |
| `Microsoft.NET.Test.Sdk` | 17.14.1 | MIT | Microsoft test platform; build/test tooling only. |
| `xunit` | 2.9.3 | Apache-2.0 | Test framework; deprecated upstream in favour of xunit.v3, still maintained for security issues. |
| `xunit.runner.visualstudio` | 2.8.2 | Apache-2.0 | Visual Studio test runner; pinned with `PrivateAssets=all` so it cannot leak into shipped output. |

The application project (`src/WinTune/WinTune.csproj`) declares no `PackageReference` entries at all.

## Invoked, never redistributed

WinTune starts the following programs but ships none of them. They are governed by the licence of the system
they already live on (Windows itself, or Docker Desktop where noted). The elevation column is verified
against `src/WinTune/Infrastructure/ProcessRunner.cs`, the `RunAsync(..., runAsAdmin)` call sites, and
`docs/SAFETY_MODEL.md`:

| Started by WinTune | Elevated? | Used for |
| --- | --- | --- |
| `powershell.exe` | Only when the operation requests it (`runAsAdmin: true`); diagnostics pass `false` | Host for the batched repair scripts and for read-only CIM/WMI queries |
| `DISM.exe` | Yes — direct elevated launch | Component-store check, repair, and cleanup (`/CheckHealth`, `/RestoreHealth`, `/StartComponentCleanup`) |
| `sfc.exe` | Yes — direct elevated launch | System-file integrity scan and repair (`/scannow`) |
| `net.exe` | Yes — direct elevated launch | Print-spooler stop/start during peripheral repair |
| `netsh.exe` | Yes — inside the single elevated PowerShell session, never as its own elevated process | Winsock and TCP/IP reset |
| `ipconfig.exe` | Yes — inside the single elevated PowerShell session | DNS flush and DHCP renewal |
| `defrag.exe` | Yes — inside the single elevated PowerShell session | Drive optimization (`/O /V`) |
| `powercfg.exe` | No | Battery-report generation into WinTune's own reports folder |
| `docker.exe` | No | Storage analysis and conservative safe prune; volumes are deliberately excluded |
| `taskmgr.exe`, `devmgmt.msc`, `services.msc`, `eventvwr.msc`, `diskmgmt.msc`, `resmon.exe`, `perfmon.exe /rel`, `msinfo32.exe`, `cmd.exe`, `wt.exe`, `regedit.exe`, `control.exe`, `windowsdefender:` | No — launched on explicit user request via the Advanced Tools window with `UseShellExecute = true` | Opening Windows' own administrative tools; WinTune passes no arguments beyond the tool's own launch flags |

`netsh.exe`, `ipconfig.exe` and `defrag.exe` appear in the elevation allowlist in
`src/WinTune/Infrastructure/ProcessRunner.cs` because the elevated PowerShell session must be permitted to
resolve them; the test suite pins that list (`ProcessRunnerElevationTests`), so widening the elevated path
is a deliberate, reviewable change rather than a side effect of a new call site.

Read-only inspection additionally uses the platform APIs that ship with Windows — CIM/WMI queries,
the Services API, the event log, and registry reads — and the PowerShell cmdlets built into Windows. None
of these are redistributed, and all remain governed by the Windows licence on the machine being serviced.

## How to update this file

Any pull request that adds a redistributed component, starts a new external program, or adds a build-time
dependency must update this file in the same pull request. See [CONTRIBUTING.md](../../CONTRIBUTING.md).
