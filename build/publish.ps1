# Makes artifacts/Soulmate-<version>-win-x64.zip, which runs without an installed .NET.
param([string]$Folder)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (-not $Folder) { $Folder = Join-Path $root "artifacts\app" }
foreach ($part in "tools\deno\deno.exe", "tools\vscodium\version.txt") {
    if (-not (Test-Path (Join-Path $root $part))) { throw "$part is missing. Run build\get-deno.ps1 and build\get-vscodium.ps1 first." }
}
$version = ([xml](Get-Content (Join-Path $root "Directory.Build.props") -Raw)).Project.PropertyGroup.Version
$target = Join-Path $Folder "Soulmate"
if (Test-Path $target) {
    # A folder in use cannot be renamed, so nothing is deleted under a running Soulmate.
    $old = "$target.old"
    if (Test-Path $old) { Remove-Item $old -Recurse -Force }
    try { [IO.Directory]::Move($target, $old) }
    catch { throw "$target is in use. Close the Soulmate that runs from it first." }
    Remove-Item $old -Recurse -Force
}
dotnet publish (Join-Path $root "src\Soulmate") --configuration Release --runtime win-x64 --self-contained -p:PublishReadyToRun=true --output $target
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$zip = Join-Path $root "artifacts\Soulmate-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($target, $zip, "Optimal", $true)
Write-Host "$zip ($([math]::Round((Get-Item $zip).Length / 1MB)) MB)"
