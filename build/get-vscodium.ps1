# Takes the built-in extensions of VSCodium (grammars, themes, snippets, and the JSON, CSS, HTML, and TypeScript servers) from
# its MIT-licensed release, and puts them in tools/vscodium (ignored by git). Verifies the published SHA-256 first.
param([string]$Version = "1.143.17232")
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$root = Split-Path $PSScriptRoot -Parent
$target = Join-Path $root "tools\vscodium"
$stamp = Join-Path $target "version.txt"
if ((Test-Path $stamp) -and (Get-Content $stamp -Raw).Trim() -eq $Version) { Write-Host "VSCodium $Version is already present."; exit 0 }
$name = "VSCodium-win32-x64-$Version.zip"
$url = "https://github.com/VSCodium/vscodium/releases/download/$Version/$name"
New-Item -ItemType Directory -Force $target | Out-Null
$zip = Join-Path $target $name
$sum = Join-Path $target "sum.txt"
# curl.exe is part of Windows, and much faster than Invoke-WebRequest for large files.
& curl.exe -sSfL --retry 3 $url -o $zip
if ($LASTEXITCODE) { throw "The download failed." }
& curl.exe -sSfL --retry 3 "$url.sha256" -o $sum
if ($LASTEXITCODE) { throw "The download of the checksum failed." }
$expected = [regex]::Match((Get-Content $sum -Raw), "[0-9a-fA-F]{64}").Value
$actual = (Get-FileHash $zip -Algorithm SHA256).Hash
if (-not $expected -or $actual -ne $expected) { Remove-Item $zip; throw "Checksum mismatch for ${name}: expected '$expected', got '$actual'." }

$extensions = Join-Path $target "extensions"
New-Item -ItemType Directory -Force $extensions | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($entry in $archive.Entries) {
        $path = $entry.FullName -replace '\\', '/'
        if ($path.EndsWith('/')) { continue }
        if ($path -match '(^|/)resources/app/(LICENSE[^/]*|ThirdPartyNotices\.txt)$') {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $target ([IO.Path]::GetFileName($path))), $true)
            continue
        }
        if ($path -notmatch '(^|/)resources/app/extensions/(.+)$') { continue }
        $relative = $Matches[2]
        $extension = $relative.Split('/')[0]
        # Parts of other vendors, and those that need the user interface of VS Code.
        if ($extension -match '^(copilot|github.*|microsoft-.*|ms-vscode.*|TypeScriptTeam.*|tunnel-.*|notebook-.*|ipynb|simple-browser|pdf-preview|mermaid.*|debug-.*)$') { continue }
        if ($extension -eq 'node_modules') {
            if ($relative -notmatch '^node_modules/typescript/(package\.json|LICENSE\.txt|ThirdPartyNoticeText\.txt|lib/[^/]+)$') { continue }
        }
        elseif ($relative -match '^[^/]+/(client|dist|node_modules|out|media|resources|icons)/') { continue }
        $file = [IO.Path]::GetFullPath((Join-Path $extensions $relative))
        if (-not $file.StartsWith($extensions + '\')) { throw "Unsafe path in the archive: $path" }
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)) | Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $file, $true)
    }
}
finally { $archive.Dispose() }
Remove-Item $zip, $sum
Set-Content $stamp $Version -Encoding ascii
Write-Host "VSCodium ${Version}: $((Get-ChildItem $extensions -Directory).Count) built-in extensions."
