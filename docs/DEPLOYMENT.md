# Deployment

## Build on Windows

```powershell
dotnet restore .\WinTune.sln -p:Configuration=Release
dotnet test .\WinTune.sln -c Release --no-restore
dotnet publish .\src\WinTune\WinTune.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\artifacts\publish\win-x64 --no-restore
```

Publish output is `artifacts\publish\win-x64` when using `scripts\publish.ps1`.

## Installer

Build the publish output first, then compile `installer\WinTune.iss` with Inno Setup 6.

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
- Reboot-required network reset tested.
- Upgrade over prior version tested.
- Uninstall tested.
