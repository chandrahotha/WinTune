# Microsoft Store and Windows packaging

**Status: not validated on a real Store build.** Everything here is a design and a build script. The one thing that
genuinely cannot be confirmed from source is whether WinTune's data directory and its Task Scheduler integration
behave correctly inside an MSIX package identity. That has to be tested on a real Store build before submitting.

The 2026-10-30 hardening pass did not change this status. It added the validated uninstall policy, theme system,
DPI handling and test suites, but the Store path remains a source-level design until it is run on a real package.

## Why MSIX is a separate path

WinTune ships an Inno Setup installer. The Store does not accept that — it requires an MSIX or MSIX bundle signed
with a certificate whose subject matches the `Publisher` in the package identity. So there are two installers
serving two channels, from one source tree.

| Channel | Artifact | Auto-update |
|--------|----------|-------------|
| GitHub / winget / Chocolatey | Inno Setup `.exe` | No — user reinstalls |
| Microsoft Store | MSIX | Yes, by the Store |

## The constraint that actually matters

MSIX packages run with **restricted filesystem visibility outside their install location and virtualised paths**.
WinTune relies on two things that this can break:

1. **`%LOCALAPPDATA%\WinTune`** — the logs, history, reports, license key, runbooks and benchmark snapshots.
2. **`schtasks.exe` registration** — the scheduled-maintenance feature (Pro).

If either does not work under the package identity, the fix is a packaging decision, not a code change: declare
`runFullTrust` in the manifest, or move the data directory. **Do not assume; test.**

## Identity

Use the same identity across the Store and winget so the two channels recognise each other and a user does not end
up with two installs fighting over the same Start menu entry.

```
Identity Name      = DigiTracks.WinTune
Publisher          = CN=<your publisher certificate subject>
Version            = 0.1.0.0
```

## Build steps

```powershell
# 1. Publish the self-contained binary
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1 -Runtime win-x64 -Configuration Release

# 2. Stage the package payload
$stage = ".\msix\AppX"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
Copy-Item ".\artifacts\publish\win-x64\*" -Destination $stage -Recurse
Copy-Item ".\msix\Assets" -Destination $stage -Recurse
Copy-Item ".\msix\AppxManifest.xml" -Destination $stage

# 3. Build
$kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
$makeappx = Get-ChildItem $kits -Recurse -Filter makeappx.exe -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -like "*x64*" } |
            Sort-Object FullName -Descending | Select-Object -First 1
& $makeappx.FullName pack /d $stage /p .\msix\WinTune.msix /o
```

Then sign with the Store submission certificate (`signtool sign /fd SHA256 /a /tr … /td SHA256 WinTune.msix`) and
upload the `.msix` through the Microsoft Partner Center, which re-signs it with a Store certificate.

## Manifest

```xml
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap rescap">
  <Identity Name="DigiTracks.WinTune"
            Publisher="CN=Your Publisher Name"
            Version="0.1.0.0" />
  <Properties>
    <DisplayName>WinTune</DisplayName>
    <PublisherDisplayName>Digi Tracks</PublisherDisplayName>
    <Description>Local-first Windows diagnostics and maintenance. Diagnose before remediation, verify every repair, zero telemetry.</Description>
    <Logo>Assets\StoreLogo.png</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop"
                        MinVersion="10.0.19041.0"
                        MaxVersionTested="10.0.22621.0" />
  </Dependencies>
  <Resources>
    <Resource Language="en-us" />
  </Resources>
  <Applications>
    <Application Id="App" Executable="WinTune.exe" EntryPoint="WinTune.App">
      <uap:VisualElements
        DisplayName="WinTune"
        Description="Local-first Windows diagnostics and maintenance."
        BackgroundColor="transparent"
        Square150x150Logo="Assets\Square150x150Logo.png"
        Square44x44Logo="Assets\Square44x44Logo.png" />
    </Application>
  </Applications>
  <Capabilities>
    <!--
      runFullTrust is required: WinTune starts DISM, SFC, netsh, defrag and schtasks, and reads CIM
      classes system-wide. Declaring it explicitly is the correct answer for a local maintenance tool;
      declining capability requests is what keeps the submission from looking like a blanket over-ask.
    -->
    <rescap:Capability Name="runFullTrust" />
  </Capabilities>
</Package>
```

## Store listing assets

| Asset | Size | Notes |
|-------|------|-------|
| `Logo.png` | 50×50 | Required by `Properties/Logo` |
| `Square44x44Logo.png` | 44×44 | Taskbar |
| `Square150x150Logo.png` | 150×150 | Start menu tile |
| `Wide310x150Logo.png` | 310×150 | Store hero |
| `SplashScreen.png` | 620×300 | Store splash |
| `StoreLogo.png` | 200×200 | Listing header |
| Screenshots | 1366×768 or 1920×1080 | At least one; 5 max |

Generate the icon set from the brand mark with `scripts\brand-assets.ps1`, and capture the cockpit for
screenshots with `scripts\capture-ui.ps1` (writes `assets\WinTune-Cockpit.png`).

## Store copy

**Name:** WinTune

**Short description (≤300 chars):**
> Local-first Windows diagnostics and maintenance. 46 free operations, zero telemetry, no accounts. Diagnose before remediation and verify every repair.

**Full description:**
> WinTune is a native Windows maintenance centre built for people who want to know what actually changed on their machine.

> It starts with a read-only diagnosis. You see what is there, then you decide what to fix. After any repair, WinTune re-reads the real Windows service state, CIM instances and filesystem records to confirm the fix worked, rather than reporting a success it did not verify.

> What makes it different:
> • Diagnose before remediation. Nothing changes until you choose to change it.
> • Verified repairs. Results are confirmed against Windows, not assumed.
> • Runs as a normal user. UAC is requested per operation, only when required, with the number of prompts stated in advance.
> • Zero telemetry. No analytics, no accounts, no background services. Core operation needs no cloud service.
> • Safe by construction. Deletion is allowlisted, symlink-aware, and never touches documents, browser passwords or Docker volumes.
> • No registry cleaning. Deliberately. Arbitrary registry deletion does not help Windows and can break it.

> Free and open source under Apache-2.0. All 46 Community operations, every report format and the full cockpit stay free, permanently. An optional paid tier adds unattended runs (headless CLI, JSON runbooks, Task Scheduler integration), extra reporting (PDF, benchmarks), and the extended operation set (app lifecycle, privacy posture, recovery planning). No repair, cleanup or diagnostic is gated behind it, and safety features never are.

> Requires Windows 10/11 x64 (build 19041 or later).

## Pre-submission checklist

- [ ] `dotnet build WinTune.sln -c Release` and `dotnet test WinTune.sln -c Release` pass
- [ ] `WinTune.exe --help`, `--list-ops` and one headless run verified
- [ ] MSIX installs and launches from the Store
- [ ] **`%LOCALAPPDATA%\WinTune` is writable under the package identity** ← the one most likely to break
- [ ] **`schtasks.exe` registration works under the package identity** ← the other one
- [ ] A repair operation completes with UAC from the packaged app
- [ ] Data survives an app update and does not leak between installs
- [ ] Uninstall removes the app and asks about the data directory
- [ ] All store assets present at the correct sizes
- [ ] Screenshots show the real cockpit, not mockups