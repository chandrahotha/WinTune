param(
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

# The Release configuration targets a runtime identifier, so restore must use the same configuration
# or the generated assets file will not contain the runtime-specific target (NETSDK1047 on the next build).
dotnet restore .\WinTune.sln -p:Configuration=$Configuration
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE." }
dotnet build .\WinTune.sln -c $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE." }
dotnet test .\tests\WinTune.Tests\WinTune.Tests.csproj -c $Configuration --no-build
if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE." }
Write-Host "Build and tests completed." -ForegroundColor Green
