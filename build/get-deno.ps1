# Downloads the pinned Deno runtime into tools/deno (ignored by git), and verifies its published SHA-256.
param([string]$Version = "2.9.10")
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$root = Split-Path $PSScriptRoot -Parent
$target = Join-Path $root "tools\deno"
$exe = Join-Path $target "deno.exe"
if (Test-Path $exe) {
    $current = (& $exe --version | Select-Object -First 1)
    if ($current -like "deno $Version *") { Write-Host "Deno $Version is already present."; exit 0 }
}
$name = "deno-x86_64-pc-windows-msvc.zip"
$url = "https://github.com/denoland/deno/releases/download/v$Version/$name"
New-Item -ItemType Directory -Force $target | Out-Null
$zip = Join-Path $target $name
Invoke-WebRequest $url -OutFile $zip -UseBasicParsing
$sum = Join-Path $target "sum.txt"
Invoke-WebRequest "$url.sha256sum" -OutFile $sum -UseBasicParsing
$expected = [regex]::Match((Get-Content $sum -Raw), "[0-9a-fA-F]{64}").Value
$actual = (Get-FileHash $zip -Algorithm SHA256).Hash
if (-not $expected -or $actual -ne $expected) { Remove-Item $zip; throw "Checksum mismatch for ${name}: expected '$expected', got '$actual'." }
Expand-Archive $zip $target -Force
Remove-Item $zip, $sum
& $exe --version
