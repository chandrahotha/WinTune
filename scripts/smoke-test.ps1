param(
    [string]$ExePath = ".\artifacts\publish\win-x64\WinTune.exe"
)
$ErrorActionPreference = 'Stop'
$full = (Resolve-Path $ExePath).Path
if (-not (Test-Path $full)) { throw "Executable not found: $full. Run publish.ps1 first." }
$p = Start-Process -FilePath $full -PassThru
Start-Sleep -Seconds 5
if ($p.HasExited) { throw "WinTune exited during smoke test. ExitCode=$($p.ExitCode)" }
$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
if (-not $p.HasExited) { $p.Kill() }
Write-Host "Smoke test passed: WinTune launched successfully." -ForegroundColor Green
