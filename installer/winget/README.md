# Distribution channels: where the built binaries live

Source lives in git. **Built binaries never do.** Each installer is ~66 MB, and git keeps every version
forever — committing rebuilds would bloat every future clone. Binaries ship through release channels
instead.

## GitHub Releases (current channel — already working)

There is **no verified release asset for the current hardening build** (`899e7ec`). The automated suite has since
executed on a Windows CI runner, but the manual QA matrix, the installer/uninstaller, desktop UAC behaviour and
theme/DPI/screen-reader checks have not been run by a human on a desktop, so this tree is not ready for a release
or a winget submission. For the v0.1.0
release, the two asset names were:

- `WinTune_v0.1.0_Setup_x64.exe` — Inno Setup installer
- `WinTune.exe` — self-contained portable executable

Going forward: build with `scripts\publish.ps1` + Inno Setup, then attach the outputs and the `.sha256` sidecar to
the GitHub Release for the tag. Keep asset names stable across releases — stable URLs are what package managers
and update checkers point at. The publish script emits `WinTune.exe`; the installer emits
`WinTune_v<version>_Setup_x64.exe`.

## npm (do NOT use for the exe)

npm is the package registry for JavaScript, not a distribution channel for Windows desktop apps. Hosting
A Windows installer on npm would be wrong for five independent reasons:

1. **Wrong consumer.** Nobody looking for a Windows maintenance tool searches npm, and nobody auditing an
   `npm install` expects a 66 MB Windows-only binary to land in `node_modules`.
2. **Wrong payload for most installers.** Every macOS/Linux user who transitively installs the package
   downloads a Windows executable they can never run.
3. **Trust friction.** Registry-hosted exes trigger malware-policy and provenance suspicion; a signed or
   hash-pinned GitHub Release asset is the artifact users and IT departments know how to verify.
4. **Broken expectations.** npm versioning, `npm audit`, and provenance attestation all assume a JS
   build graph. A single-file C# exe gets none of that machinery and confuses all of it.
5. **Namespace cost with no benefit.** A package name is a permanent global claim that buys discoverability
   exactly where WinTune's users are not.

npm is the right answer to nothing in this repository — there is no JavaScript to publish.

## winget (recommended next channel)

`winget` is where Windows users actually install free desktop utilities (`winget install WinTune`), and it
is free. Submission is a pull request to `microsoft/winget-pkgs`, or one command with WingetCreate:

```powershell
wingetcreate new <release-asset-url> --submit
```

Prerequisites before submitting:

- The installer URL must be public, stable, and versioned (a GitHub Release asset URL qualifies).
- You need the SHA-256 of the exact asset bytes being submitted:

```powershell
Get-FileHash installer\output\WinTune_v0.1.0_Setup_x64.exe -Algorithm SHA256
```

- Unsigned installers are accepted; keep the SmartScreen note in the release body (it is already there).
- `Scope: user` matches this installer (`PrivilegesRequired=lowest`, per-user install).

Manifest skeleton (three files under `manifests/c/chandrahotha/WinTune/<version>/` upstream; replace the
`CHANGEME` values per release):

```yaml
# chandrahotha.WinTune.yaml
PackageIdentifier: chandrahotha.WinTune
PackageVersion: CHANGEME # e.g. 0.1.0 — must match the release tag version
PackageName: WinTune
Publisher: Digi Tracks
License: Apache-2.0
LicenseUrl: https://www.apache.org/licenses/LICENSE-2.0
Copyright: Copyright (c) 2026 Digi Tracks & chandrahotha
CopyrightUrl: https://github.com/chandrahotha/WinTune/blob/main/NOTICE
PackageUrl: https://github.com/chandrahotha/WinTune
ReleaseNotes: https://github.com/chandrahotha/WinTune/releases/tag/CHANGEME
Tags: ["windows", "maintenance", "pc-cleaner", "system-repair", "disk-cleanup", "diagnostics", "sysadmin", "privacy", "open-source"]
```

```yaml
# chandrahotha.WinTune.installer.yaml
PackageIdentifier: chandrahotha.WinTune
PackageVersion: CHANGEME
Installers:
  - Architecture: x64
    InstallerType: inno
    Scope: user
    InstallerUrl: CHANGEME # full https URL of the release asset
    InstallerSha256: CHANGEME # Get-FileHash of those exact bytes
    InstallerSwitches:
      Silent: /SILENT
      SilentWithProgress: /SILENT
ManifestType: installer
ManifestVersion: 1.6.0
```

```yaml
# chandrahotha.WinTune.locale.en-US.yaml
PackageIdentifier: chandrahotha.WinTune
PackageVersion: CHANGEME
PackageLocale: en-US
Publisher: Digi Tracks
PackageName: WinTune
ShortDescription: Local-first Windows maintenance with zero telemetry
Description: |-
  WinTune is a native Windows diagnostics and maintenance suite for Windows 10/11 x64.

  It starts with a read-only diagnosis, so you can see what is actually there before deciding to change
  anything. After a repair it re-reads real Windows service state, CIM instances and filesystem records to
  confirm the fix worked, rather than reporting a success it did not verify.

  46 operations across diagnostics, cleanup, repair, storage and system health: full system check, performance
  bottleneck analysis, hardware and PnP diagnostics, crash and WHEA hardware-error history, safe cache cleanup,
  deep component cleanup, browser and developer cache cleanup, Docker safe prune, DISM and SFC component
  repair, Windows Update repair with rollback, DNS/DHCP repair and the escalation-only Winsock reset,
  audio/Bluetooth/printer service
  repair, drive analysis, large file and duplicate finders, media-aware drive optimization, startup inventory,
  Defender and firewall health, Windows support status, update health, security posture (BitLocker, Secure Boot,
  TPM, UAC), scheduled task, service and proxy inventories, and battery reporting.

  What it deliberately does not do: no registry cleaning, no telemetry, no account, no background services,
  no advertisements, and no "PC boost" mode. Deletion is allowlisted and symlink-aware, and never touches
  documents, the desktop, downloads, browser passwords or cookies, or Docker volumes. WinTune runs as a standard
  user and requests UAC only for the individual operations that need it.

  Free and open source under Apache-2.0. An optional one-time paid tier adds unattended operation (headless CLI,
  JSON runbooks, Task Scheduler integration), extra reporting (PDF, benchmarks), and the extended operation set
  (app lifecycle, privacy posture, recovery planning). No repair, cleanup or diagnostic is gated behind it, and
  safety features never are.

  Ships unsigned: verify the SHA-256 published on the release page.
Moniker: wintune
ManifestType: defaultLocale
ManifestVersion: 1.6.0
```

## Repository visibility blocks submission

winget will not accept a manifest for a package whose installer is not publicly downloadable. If the repository
or the release asset is private, submission is blocked until it is public. Nothing technical needs to change
first — the manifests above are ready once a release exists.

## Chocolatey

- Accepts Inno installers via a packaging PR; useful for IT-managed fleets. Same hash-pinning requirement as
  winget.
- `choco install wintune` once submitted. Moderation typically takes about a week.

## Scoop

- Fork `ScoopInstaller/Main`, add a manifest JSON under `bucket/wintune/`, open a PR.
- `scoop install wintune`. Manifest is small: version, URL, SHA-256, plus an `autoupdate` block.

## Microsoft Store

- Needs an MSIX (not the Inno installer), a Partner Center account, and a submission certificate. The Store
  re-signs packages, so the publisher subject in `AppxManifest.xml` must match your Partner Center identity.
- Full packaging steps, the required manifest, store assets, listing copy and the pre-submission checklist are in
  [`docs/MSIX.md`](../../docs/MSIX.md).
- **Unvalidated:** the MSIX path has not been run on a real Store build. Two things must be confirmed on-device
  before submitting — that `%LOCALAPPDATA%\WinTune` is writable inside the package identity, and that
  `schtasks.exe` registration (scheduled maintenance) works there too. MSIX restricts filesystem access outside
  the install path, and neither can be verified from source.
