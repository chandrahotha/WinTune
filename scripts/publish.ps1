param(
    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64',
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$out = Join-Path $root "artifacts\publish\$Runtime"

# The Release configuration targets a runtime identifier, so restore must use the same configuration
# or the generated assets file will not contain the runtime-specific target (NETSDK1047 on publish).
dotnet restore .\WinTune.sln -p:Configuration=$Configuration
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE." }
dotnet test .\tests\WinTune.Tests\WinTune.Tests.csproj -c $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE." }

# Only replace the previous publish output once restore and tests have succeeded.
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish .\src\WinTune\WinTune.csproj -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $out --no-restore
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
if (-not (Test-Path (Join-Path $out 'WinTune.exe'))) { throw "dotnet publish did not produce WinTune.exe in $out." }
Write-Host "Published self-contained WinTune to $out" -ForegroundColor Green
