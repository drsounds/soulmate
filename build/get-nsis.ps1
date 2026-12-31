# Downloads the pinned NSIS, which makes the installer, into tools/nsis (ignored by git), and verifies its SHA-256.
$ErrorActionPreference = "Stop"
$version = "3.13"
$expected = "ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8"
$root = Split-Path $PSScriptRoot -Parent
$target = Join-Path $root "tools\nsis"
if (Test-Path (Join-Path $target "nsis-$version\makensis.exe")) { Write-Host "NSIS $version is already present."; exit 0 }
New-Item -ItemType Directory -Force $target | Out-Null
$zip = Join-Path $target "nsis.zip"
& curl.exe -sSfL --retry 5 "https://downloads.sourceforge.net/project/nsis/NSIS%203/$version/nsis-$version.zip" -o $zip
if ($LASTEXITCODE) { throw "The download failed." }
$actual = (Get-FileHash $zip -Algorithm SHA256).Hash
if ($actual -ne $expected) { Remove-Item $zip; throw "Checksum mismatch for NSIS: expected '$expected', got '$actual'." }
Expand-Archive $zip $target -Force
Remove-Item $zip
Write-Host "NSIS $version"
