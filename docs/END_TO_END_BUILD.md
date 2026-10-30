# End-to-End Build Procedure

## 1. Development machine

Use a Windows 10/11 x64 development machine with the .NET 10 SDK (and the WPF/desktop workload). Visual Studio 2022 or later is optional; the .NET SDK alone is sufficient.

## 2. First build

```powershell
dotnet restore .\WinTune.sln -p:Configuration=Release
dotnet build .\WinTune.sln -c Release --no-restore
```

The Release configuration targets `win-x64`, so restore must run with the same configuration. Restoring with the default Debug configuration leaves a `project.assets.json` without the runtime-specific target and the next Release build or publish fails with `NETSDK1047`.

## 3. Tests

```powershell
dotnet test .\tests\WinTune.Tests\WinTune.Tests.csproj -c Release --no-restore
```

If you cloned to get the published executable rather than to build it: install git-lfs and run `git lfs install`
**before** cloning, or `git lfs pull` afterwards. Without it the tracked exe is checked out as a 133-byte LFS
pointer - which opens in a text editor, does not run, and is easy to mistake for a corrupt download. The pointer's
OID is the file's SHA-256, so `git lfs ls-files -s` is a quick way to confirm which build you actually have.

The test project targets `net10.0-windows` and its host requires `Microsoft.WindowsDesktop.App`. It **cannot** run
on Linux; a Linux `dotnet build` is not a test run. The 2026-10-30 hardening pass was compile- and
harness-verified on Linux, and its suite then executed on a Windows CI runner on 2026-10-31 (1,188 cases, five
failures, all fixed the same day — see `PROJECT_STATUS.md`).

## 4. Local run

```powershell
dotnet run --project .\src\WinTune\WinTune.csproj -c Release
```

Run as a normal user first. Verify that diagnostic buttons work and that operations requiring elevation trigger UAC rather than launching the entire app elevated.

## 5. Publish

```powershell
.\scripts\publish.ps1 -Runtime win-x64 -Configuration Release
```

## 6. Smoke test

```powershell
.\scripts\smoke-test.ps1
```

## 7. Brand mark

The window brand mark is generated and embedded, so nothing has to be copied next to the executable:

```powershell
.\scripts\brand-assets.ps1
```

This redraws the brand mark from geometry, rewrites `src\WinTune\Branding\BrandAssets.Generated.cs` (a 256×256 PNG as base64) and rebuilds the multi-size `assets\WinTune.ico`. Run it only when the mark changes, and run it before the build, publish and installer steps, because the executable, the Start Menu shortcut and the installer all consume the results.

## 8. UI evidence capture

```powershell
.\scripts\capture-ui.ps1 -AdvancedTools
```

Captures the main window (and the Advanced Windows Tools window with `-AdvancedTools`) into `artifacts\branding-check`. Use `-ExePath` to capture the installed build, for example `-ExePath "$env:LOCALAPPDATA\Programs\WinTune\WinTune.exe"`.

## 9. Installer

Build the published application first, then build `installer\WinTune.iss` using Inno Setup.

## 10. Acceptance gates

Do not call the build production-ready until:

- build passes
- tests pass on Windows
- clean install works
- application launches after reboot
- safe cleanup only touches intended paths
- browser cleanup refuses to run when browsers are open
- Docker safe prune excludes volumes
- Windows repair reports actual command outcomes
- network repair verifies connectivity
- the network escalation ladder is tested, and a direct `--run reset-network` is refused with exit code 2
- drive optimization is tested on both SSD and HDD hardware/VM representations
- UAC cancellation is handled
- reports are generated, and a failed report write is visible in the cockpit
- uninstall works for each class: machine MSI, per-user MSI, vendor EXE and MSIX
- approval without a preview and `RestrictToApproved` are enforced
- light, dark and high-contrast themes, 100/150/200% DPI and keyboard/screen-reader use are checked
- update/upgrade behavior preserves user-owned WinTune data
- `docs/QA_MATRIX.md` is complete
