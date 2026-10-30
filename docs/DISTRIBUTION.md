# Distribution and listings

Everything here is **free**. None of it costs money; the only costs are time and, for the Store, completing a
Microsoft Partner account.

## Priority order

Do these in order. The first three are the ones that put WinTune in front of users automatically.

| # | Channel | Cost | Time | Why |
|---|---------|------|------|-----|
| 1 | GitHub repo metadata | Free | 20 min | Foundation for everything indexed |
| 2 | Winget | Free | 30 min | Highest reach: every Windows 11 machine |
| 3 | Microsoft Store (MSIX) | Free | 2–4 h | Store discovery + auto-updates |
| 4 | Chocolatey | Free | ~1 week review | Large existing base |
| 5 | Scoop | Free | PR review | Developer audience |
| 6 | AlternativeTo | Free | 10 min | "CCleaner alternative" intent |
| 7 | LibHunt | Free | 0 | Auto-indexes from GitHub topics |
| 8 | Product Hunt | Free | 1 h | Launch-day traffic |
| 9 | Slant | Free | 10 min | Comparison lists |
| 10 | Reddit / HN / Dev.to | Free | 30 min | Permanent inbound + SEO |

---

## 1. GitHub repository metadata

```powershell
gh repo edit chandrahotha/WinTune `
  --description "Local-first Windows maintenance suite. 46 free operations (85 total), no telemetry, Apache-2.0." `
  --add-topic windows --add-topic maintenance --add-topic dotnet --add-topic wpf `
  --add-topic cleaner --add-topic sysadmin --add-topic open-source --add-topic privacy `
  --add-topic diagnostics --add-topic disk-cleanup --add-topic windows-11
```

Also: pin the repo to the profile, confirm the README renders on mobile, and set the social preview image
(About → Social preview). Topics matter more than they look — LibHunt and several directories index from them.

## 2. Winget

Highest-ROI action. `winget install` reaches essentially every Windows 11 machine.

1. Fork `microsoft/winget-pkgs`.
2. Create the manifest at `manifests/c/chandrahotha/WinTune/<version>/`.
3. Open a PR. Review usually takes 1–3 days.

Manifest files needed: `WinTune.yaml` (installer), `WinTune.locale.en-US.yaml` (version, description, licence),
`WinTune.installer.yaml`. Installer SHA-256 is mandatory and must match the published release asset.

Reference skeleton lives in [`../installer/winget/README.md`](../installer/winget/README.md).

> The Store and winget cannot both install to the same identity without conflict. If you ship both, use the
> same `IdentityName` so winget and the Store recognise each other, and prefer the Store package as the
> auto-updating path.

## 3. Microsoft Store

Free to list. Requires a free Microsoft Partner account and a one-time partner centre fee for non-free apps;
because WinTune's Store listing is free, this is usually a $0 registration.

### Packaging as MSIX

The Store requires an MSIX/MSIX bundle, not an Inno Setup `.exe`. Build it with the Windows Application
Packaging Project or `MakeAppx.exe`.

```powershell
# 1. Publish the self-contained binary (from scripts\publish.ps1)
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1 -Runtime win-x64 -Configuration Release

# 2. Lay out the package payload
$stage = ".\msix\WinTune\AppX"
New-Item -ItemType Directory -Force -Path $stage | Out-Null
Copy-Item ".\artifacts\publish\win-x64\*" -Destination $stage -Recurse

# 3. Build and sign. For Store submission the package must be signed with a
#    certificate whose subject matches the publisher in Package/Identity/Publisher.
& "C:\Program Files (x86)\Windows Kits\10\bin\10.0.19041.0\x64\makeappx.exe" pack /d $stage /p .\msix\WinTune.msix
```

`AppxManifest.xml` essentials:

```xml
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
  <Identity Name="DigiTracks.WinTune"
            Publisher="CN=Your Publisher Name"
            Version="0.1.0.0" />
  <Properties>
    <DisplayName>WinTune</DisplayName>
    <PublisherDisplayName>Digi Tracks</PublisherDisplayName>
    <Description>Local-first Windows diagnostics and maintenance.</Description>
    <Logo>Assets\StoreLogo.png</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0"
                        MaxVersionTested="10.0.22621.0" />
  </Dependencies>
  <Resources><Resource Language="en-us" /></Resources>
  <Applications>
    <Application Id="App" Executable="WinTune.exe" EntryPoint="WinTune.App">
      <uap:VisualElements DisplayName="WinTune" Description="Local-first Windows maintenance."
                          BackgroundColor="transparent" Square150x150Logo="Assets\Square150x150Logo.png"
                          Square44x44Logo="Assets\Square44x44Logo.png" />
    </Application>
  </Applications>
</Package>
```

Required store assets: `Logo.png` (50×50), `Square44x44Logo.png`, `Square150x150Logo.png`,
`Wide310x150Logo.png`, `SplashScreen.png`, plus a 1–5 star `StoreLogo.png` (200×200) and at least one
screenshot (1366×768 or 1920×1080). Screenshots should show the cockpit — capture with
`scripts\capture-ui.ps1`, which writes `assets\WinTune-Cockpit.png`.

**Packaging constraint to be aware of.** MSIX packages run with restricted filesystem access outside their
install and virtualised container paths. WinTune's `%LOCALAPPDATA%\WinTune` data directory and its
`schtasks.exe` registration both need to work inside the package identity. Validate these on a real Store build
before submitting — this is the one part of the Store story that cannot be verified from source.

## 4. Chocolatey

```powershell
choco install win-tune
```

Create an account at community.chocolatey.org, submit the package, allow about a week for moderation. The
package must verify the installer's SHA-256 in `checksums.txt`.

## 5. Scoop

`scoop install win-tune`

Fork `ScoopInstaller/Main`, add a manifest JSON under `bucket/win-tune/`, open a PR. Scoop manifests are small:
version, URL and SHA-256, an autoupdate block, and the installer type.

## 6. AlternativeTo

Create a listing and tag WinTune as an alternative to **CCleaner**, **BleachBit**, **Advanced SystemCare** and
**Glary Utilities**. This captures "CCleaner alternative" search intent — the highest-intent traffic available
for free.

Positioning line: *"Local-first Windows maintenance. No telemetry, no ads, no accounts. Diagnose before
remediation, and every repair is verified."*

## 7. LibHunt

Nothing to submit. LibHunt auto-indexes from your GitHub topics, so step 1 covers it.

## 8. Product Hunt

Free account, schedule a launch. **You get one shot per product** — do this after Winget is live so the listing
has real download numbers behind it.

## 9. Slant

Add WinTune to "Best Windows cleaner" and related comparisons. Free account, roughly 10 minutes.

## 10. Launch posts

Ready-to-paste copy lives in [`../marketing/LAUNCH_POSTS.md`](../marketing/LAUNCH_POSTS.md).

One post each, then walk away. Do not reply to every comment; do not repost.

---

## Publishing a release first

The repository is public, so pushing a `v*` tag runs `.github/workflows/release.yml`, which builds, tests,
publishes the executable, builds the Inno Setup installer, writes SHA-256 sidecars and attaches them to the
release. That workflow has never run: the one tag that exists, `v0.1.0`, predates it by four weeks, so nothing has
triggered it since it was written. The current build's own tag, `build-2026-10-31-main`, deliberately does not
match `v*` for exactly that reason.

Where the current binary lives is a deliberate three-way answer, because each route fails differently: Git LFS in
the repo (cloneable, but needs git-lfs installed and spends the free 1 GiB monthly bandwidth on every clone), a
draft Release asset (downloadable with no tooling, invisible until it is declared a release), and the CI artifact
of each green run (the build the workflow actually produced, but retained for only 14 days). Its first execution therefore needs to be watched, not assumed — and until it
runs, the assets published under `v0.1.0` are that older build, which does not contain the 2026-10-30/31 hardening,
the diagnosis fix or the evidence-engine work. The manual commands below remain for a local release. Do not create a release until the
Windows test suite is green and `QA_MATRIX.md` passes.

Every channel above points at a release, so publish one before submitting to any of them:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1 -Runtime win-x64 -Configuration Release
& "C:\Program Files\Inno Setup 6\ISCC.exe" .\installer\WinTune.iss
Get-FileHash .\artifacts\publish\win-x64\WinTune.exe -Algorithm SHA256 |
  ForEach-Object { "$($_.Hash.ToLower())  WinTune.exe" } |
  Set-Content .\artifacts\publish\win-x64\WinTune.exe.sha256
gh release create v0.1.0 --notes-file .\docs\RELEASE_NOTES.md `
  .\artifacts\publish\win-x64\WinTune.exe `
  .\artifacts\publish\win-x64\WinTune.exe.sha256 `
  .\installer\output\WinTune_v0.1.0_Setup_x64.exe
```

The 2026-10-30 hardening commit is **not** a new release. Do not create the release above until the Windows test
suite and `docs/QA_MATRIX.md` pass; the current local published artifact and its hash are recorded in
[`../PROJECT_STATUS.md`](../PROJECT_STATUS.md). Always publish the SHA-256 of each asset alongside it — winget and
Chocolatey both require it, and it is how a user verifies an unsigned binary.