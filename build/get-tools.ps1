# Gets everything in tools: Deno, the extensions of VSCodium, and NSIS.
$ErrorActionPreference = "Stop"
& "$PSScriptRoot/get-deno.ps1"
& "$PSScriptRoot/get-vscodium.ps1"
& "$PSScriptRoot/get-nsis.ps1"
