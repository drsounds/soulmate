# Makes artifacts/Soulmate-<version>-setup.exe, whose Soulmate runs without an installed .NET, and the package for NuGet that contains it.
param([string]$Folder)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (-not $Folder) { $Folder = Join-Path $root "artifacts\app" }
foreach ($part in "tools\deno\deno.exe", "tools\vscodium\version.txt", "tools\nsis\nsis-3.13\makensis.exe") {
    if (-not (Test-Path (Join-Path $root $part))) { throw "$part is missing. Run build\get-tools.ps1 first." }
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

# The uninstaller only deletes what was installed.
$files = Get-ChildItem $target -Recurse -File
$folders = Get-ChildItem $target -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending
$lines = @($files | ForEach-Object { 'Delete "$INSTDIR' + $_.FullName.Substring($target.Length).Replace('$', '$$') + '"' })
$lines += @($folders | ForEach-Object { 'RMDir "$INSTDIR' + $_.FullName.Substring($target.Length).Replace('$', '$$') + '"' })
$remove = Join-Path $Folder "remove.nsh"
Set-Content $remove $lines -Encoding utf8
$size = [int](($files | Measure-Object Length -Sum).Sum / 1KB)
$setup = Join-Path $root "artifacts\Soulmate-$version-setup.exe"
& (Join-Path $root "tools\nsis\nsis-3.13\makensis.exe") /V2 /WX "/DVERSION=$version" "/DSOURCE=$target" "/DREMOVE=$remove" "/DSIZE=$size" "/DOUTPUT=$setup" (Join-Path $PSScriptRoot "installer.nsi")
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Write-Host "$setup ($([math]::Round((Get-Item $setup).Length / 1MB)) MB)"
dotnet pack (Join-Path $PSScriptRoot "package\DrSounds.Soulmate.Internal.App.csproj") --configuration Release --output (Join-Path $root "artifacts\packages") "-p:Setup=$setup"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
