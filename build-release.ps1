# Builds a shareable release of Slate:
#   dist\Slate-<version>-portable.zip   unzip and run, nothing installed
#   dist\Slate-Setup-<version>.exe      installer (only if Inno Setup 6 is installed)
#
# Usage:  pwsh -ExecutionPolicy Bypass -File .\build-release.ps1 -Version 0.1.0

param([string]$Version = "0.1.0")
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$publish = Join-Path $PSScriptRoot "publish"
$dist    = Join-Path $PSScriptRoot "dist"

if (-not (Test-Path "libmpv-2.dll")) { throw "libmpv-2.dll is missing from the project folder." }

Write-Host "Publishing Slate $Version..." -ForegroundColor Cyan
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
New-Item -ItemType Directory -Force $dist | Out-Null

dotnet publish -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:Version=$Version -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

Get-ChildItem $publish -Filter *.pdb | Remove-Item
Copy-Item "THIRD-PARTY-NOTICES.txt" $publish

$zip = Join-Path $dist "Slate-$Version-portable.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path "$publish\*" -DestinationPath $zip
Write-Host "Portable zip: $zip" -ForegroundColor Green

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if ($iscc) {
    & $iscc "/DAppVersion=$Version" "installer\Slate.iss"
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed." }
    Write-Host "Installer:    $(Join-Path $dist "Slate-Setup-$Version.exe")" -ForegroundColor Green
}
else {
    Write-Host "Inno Setup not found, so no installer was built." -ForegroundColor Yellow
    Write-Host "Install it with:  winget install JRSoftware.InnoSetup   then run this script again."
}
