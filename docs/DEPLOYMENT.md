# Deployment

## Continuous integration

`.github/workflows/weekly-build.yml` builds and tests the solution on a `windows-latest` runner on a
**strict schedule**: days 1, 8, 15 and 22 of every month at 03:30 UTC — at most four runs per month and
never more than once per week. It has **no push, pull-request or manual triggers**, so pushing code never
spends Actions minutes. If a change needs proving between scheduled runs, build and test locally:

```powershell
dotnet build WinTune.sln -c Release
dotnet test WinTune.sln -c Release
```

## Public CI and release

`.github/workflows/public-ci.yml` runs a Linux compile job and a Windows build/test/publish job on every push and
pull request, plus manual dispatch. `.github/workflows/release.yml` builds the executable, installer and SHA-256
sidecars when a `v*` tag is pushed and attaches them to the GitHub Release. Both workflows are gated on
`!github.event.repository.private`, so their jobs are skipped while the repository is private; the weekly
`weekly-build.yml` remains the bounded private-repo safety net. The repository **is** public, so the unlimited runs
are active: `public-ci` first executed on 2026-10-31 (run `41115155329`), where the Windows job built the app and
ran 1,188 test cases. The human gates in `QA_MATRIX.md` still have to be executed; CI
proves build and automated tests, not UAC, visual DPI/themes or installer behaviour.

## Build on Windows

```powershell
dotnet restore .\WinTune.sln -p:Configuration=Release
dotnet test .\WinTune.sln -c Release --no-restore
dotnet publish .\src\WinTune\WinTune.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\artifacts\publish\win-x64 --no-restore
```

Publish output is `artifacts\publish\win-x64` when using `scripts\publish.ps1`.

## Cross-publishing from Linux

The publish step works on Linux with `EnableWindowsTargeting`; the 2026-10-30 hardening build was produced this
way:

```bash
dotnet restore WinTune.sln -p:Configuration=Release
dotnet publish src/WinTune/WinTune.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true -o artifacts/publish/win-x64 --no-restore
```

The result is a self-contained PE32+ `win-x64` executable. The test host and the application still require
Windows; a cross-published `.exe` only proves compilation and packaging. The current artifact's SHA-256 is recorded
in [`../PROJECT_STATUS.md`](../PROJECT_STATUS.md).

## Installer

Build the publish output first, then compile `installer\WinTune.iss` with Inno Setup 6.

## Where the current binary lives, and how CI treats it

`artifacts/publish/win-x64/WinTune.exe` is tracked through Git LFS, so a clone with git-lfs installed brings the
executable itself; a clone without it yields the 133-byte pointer. The same three files are also assets of the
draft release `build-2026-10-31-main` for anyone who wants a download with no tooling, and every green CI run
publishes its own build as the `WinTune-win-x64` artifact for 14 days.

`actions/checkout` does not fetch LFS objects unless asked, so no workflow downloads the 73 MB binary and no
workflow spends the free LFS bandwidth - each run builds what it needs. If a future workflow ever needs the
committed binary rather than building it, that is an explicit `lfs: true` decision with a bandwidth cost attached
to it.

## Runtime requirements

The release is self-contained for win-x64. Hardware-specific Windows functionality still depends on the OS build, installed devices, policies and OEM drivers.

## Pre-release checklist

- Windows 10 supported build tested.
- Windows 11 supported build tested.
- Standard user tested.
- Administrator tested.
- UAC cancellation tested.
- No-internet mode tested.
- Low disk space tested.
- HDD tested.
- SSD tested.
- Docker installed/not installed tested.
- Browser open/closed cleanup tested.
- Printer queue repair tested.
- Network escalation ladder tested; direct `--run reset-network` refused with exit code 2.
- Reboot-required result tested and reported as exit code 8/restart required.
- Upgrade over prior version tested.
- Uninstall tested.
- Uninstall policy tested for machine MSI, per-user MSI, vendor EXE and MSIX; elevation-requiring vendor
  uninstaller refused with a next action.
- Approval without a preview and `RestrictToApproved` enforced.
- Light, dark and high-contrast themes; 100%, 150% and 200% DPI; keyboard-only and screen-reader checks.
- `docs/QA_MATRIX.md` completed, including the Windows-only cases.
