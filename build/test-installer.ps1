# Installs, starts, updates, and uninstalls Soulmate for the current user, and checks that nothing stays.
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = "Stop"
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Soulmate"
if (Test-Path $key) { throw "Soulmate is already installed. This test would replace it." }
function Invoke-Program([string]$Path, [string]$Arguments) {
    $process = Start-Process $Path $Arguments -PassThru -Wait
    return $process.ExitCode
}
function Assert-True($Condition, [string]$Message) { if (-not $Condition) { throw "Failed: $Message" }; Write-Host "ok: $Message" }
$install = Join-Path $Folder "Soulmate test"
$verb = "Registry::HKEY_CURRENT_USER\Software\Classes\Directory\shell\Soulmate"
$link = Join-Path ([Environment]::GetFolderPath("Programs")) "Soulmate.lnk"
Assert-True ((Invoke-Program $Setup "/S /D=$install") -eq 0) "installs"
Assert-True ((Test-Path "$install\Soulmate.exe") -and (Test-Path "$install\deno\deno.exe")) "has the files"
Assert-True ((Test-Path $key) -and (Test-Path $verb) -and (Test-Path $link)) "is registered"
$app = Start-Process "$install\Soulmate.exe" "--user-data-dir `"$Folder\data`" --extensions-dir `"$Folder\extensions`"" -PassThru
for ($i = 0; $i -lt 60 -and $app.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 500; $app.Refresh() }
Assert-True ($app.MainWindowTitle -like "*Soulmate*") "opens a window"
Assert-True ((Invoke-Program $Setup "/S /D=$install") -eq 2) "does not install over a running Soulmate"
Assert-True (Test-Path "$install\deno\deno.exe") "keeps the files then"
# As Soulmate updates itself: the installer waits until it has closed, keeps the choices, and starts it again.
Remove-Item $verb -Recurse
$update = Start-Process $Setup "/S /UPDATE" -PassThru
$null = $update.Handle
Start-Sleep -Seconds 2
Assert-True (-not $update.HasExited) "waits for the running Soulmate"
$null = $app.CloseMainWindow()
Assert-True ($app.WaitForExit(20000)) "closes"
Assert-True ($update.WaitForExit(120000) -and $update.ExitCode -eq 0) "updates itself"
Assert-True (-not (Test-Path $verb)) "does not add what the user left out"
for ($i = 0; $i -lt 60 -and -not ($app = Get-Process Soulmate -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0); $i++) { Start-Sleep -Milliseconds 500 }
Assert-True ($app.Path -eq "$install\Soulmate.exe") "starts again"
$null = $app.CloseMainWindow()
Assert-True ($app.WaitForExit(20000)) "closes again"
Set-Content "$install\mine.txt" "a file of the user"
$moved = Join-Path $Folder "Soulmate moved"
Assert-True ((Invoke-Program $Setup "/S /D=$moved") -eq 0) "updates into another folder"
Assert-True (Test-Path "$moved\Soulmate.exe") "has the files there"
$null = Invoke-Program "$moved\uninstall.exe" "/S"
# It continues from a copy in the temporary folder.
for ($i = 0; $i -lt 60 -and (Test-Path $moved); $i++) { Start-Sleep -Milliseconds 500 }
Assert-True (-not (Test-Path $moved)) "uninstalls completely"
Assert-True (-not (Test-Path $key) -and -not (Test-Path $verb) -and -not (Test-Path $link)) "is no longer registered"
$left = @(Get-ChildItem $install -Recurse -File | ForEach-Object Name | Sort-Object)
Assert-True (($left -join ",") -eq "mine.txt") "only leaves the file of the user (found: $left)"
