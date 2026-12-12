[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'outputs/iPhoneMirror'
$destination = Join-Path $root 'outputs/dtouch-preview'
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'src/App/iPhoneMirror.App.csproj') -Raw
$version = [string]($project.Project.PropertyGroup.Version | Select-Object -First 1)
if ($version -notmatch '^\d+\.\d+\.\d+-dev\.\d+$') { throw "Expected development version: $version" }
$required = @('iPhoneMirror.exe','iPhoneMirror.Core.dll','iPhoneMirror.Driver.exe','Assets/iPhoneMirror.ico','LICENSE','THIRD_PARTY_NOTICES.md','DTouch-LICENSE.txt')
foreach ($name in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $source $name) -PathType Leaf)) { throw "Missing native publish file: $name" }
}
if ((Test-Path -LiteralPath (Join-Path $source 'iPhoneMirror.dll')) -or
    (Test-Path -LiteralPath (Join-Path $source 'DTouch.exe'))) {
    throw 'Use the original single-file portable publish, not the installer output.'
}
foreach ($item in @(Get-Item -LiteralPath $source) + @(Get-ChildItem -LiteralPath $source -Recurse -Force)) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point in output: $($item.FullName)" }
}
New-Item -ItemType Directory -Path $destination -Force | Out-Null
if ((Get-Item -LiteralPath $destination).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Invalid destination' }
$archive = Join-Path $destination "DTouch-$version-win-x64.zip"
if (Test-Path -LiteralPath $archive) { throw "Archive already exists: $archive" }
$staging = Join-Path $destination ([Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging | Out-Null
try {
    Get-ChildItem -LiteralPath $source -Force | Copy-Item -Destination $staging -Recurse -Force
    Rename-Item -LiteralPath (Join-Path $staging 'iPhoneMirror.exe') -NewName 'DTouch.exe'
    $original = (Get-FileHash -LiteralPath (Join-Path $source 'iPhoneMirror.exe') -Algorithm SHA256).Hash
    $renamed = (Get-FileHash -LiteralPath (Join-Path $staging 'DTouch.exe') -Algorithm SHA256).Hash
    if ($original -ne $renamed) { throw 'Executable integrity check failed' }
    Copy-Item -LiteralPath (Join-Path $root 'docs/DTouch-development.md') -Destination (Join-Path $staging 'DTouch-development.md')
    [IO.Compression.ZipFile]::CreateFromDirectory($staging, $archive, [IO.Compression.CompressionLevel]::Optimal, $false)
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        if (-not $zip.GetEntry('DTouch.exe') -or $zip.GetEntry('iPhoneMirror.exe')) { throw 'Incorrect archive entry point' }
        if (-not $zip.GetEntry('LICENSE')) { throw 'Missing license' }
        foreach ($name in $required | Where-Object { $_ -ne 'iPhoneMirror.exe' }) {
            if (-not $zip.GetEntry($name)) { throw "Missing archive entry: $name" }
        }
    } finally { $zip.Dispose() }
    Write-Host "DTouch native development package: $archive"
    Get-FileHash -LiteralPath $archive -Algorithm SHA256
} catch {
    if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive }
    throw
} finally {
    Remove-Item -LiteralPath $staging -Recurse -Force
}
