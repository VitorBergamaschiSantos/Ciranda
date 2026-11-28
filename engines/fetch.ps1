<#
.SYNOPSIS
    Downloads the third-party conversion engines used by Ciranda and verifies their SHA-256.

.DESCRIPTION
    Reads engines/engines.json, downloads every archive into engines/.cache, refuses to use
    any file whose SHA-256 does not match the pinned value, and extracts only the listed
    entries into engines/<id>/. A stamp file (engines/<id>/.stamp) records the version and
    hash so re-running is fast and idempotent.

.PARAMETER Only
    Restrict to one or more engine ids (e.g. -Only ffmpeg,qpdf).

.PARAMETER Force
    Re-extract even if the stamp says the engine is up to date.

.EXAMPLE
    pwsh -File engines/fetch.ps1
    powershell -ExecutionPolicy Bypass -File engines\fetch.ps1 -Only pandoc
#>
[CmdletBinding()]
param(
    [string[]] $Only,
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = $PSScriptRoot
$cache = Join-Path $root '.cache'
$manifest = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'engines.json') | ConvertFrom-Json
New-Item -ItemType Directory -Force $cache | Out-Null

function Get-Sha256([string] $path) {
    (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant()
}

function Get-VerifiedArchive($engine) {
    $fileName = [IO.Path]::GetFileName(([Uri] $engine.url).AbsolutePath)
    $target = Join-Path $cache $fileName
    $expected = $engine.sha256.ToLowerInvariant()

    if (Test-Path -LiteralPath $target) {
        if ((Get-Sha256 $target) -eq $expected) { return $target }
        Write-Warning "Cached $fileName has an unexpected hash; downloading again."
        Remove-Item -LiteralPath $target -Force
    }

    $partial = "$target.partial"
    Write-Host "  downloading $($engine.url)"
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -Uri $engine.url -OutFile $partial -UseBasicParsing
    $actual = Get-Sha256 $partial
    if ($actual -ne $expected) {
        Remove-Item -LiteralPath $partial -Force
        throw "SHA-256 mismatch for $fileName`n  expected $expected`n  actual   $actual`nThe download was discarded."
    }
    Move-Item -LiteralPath $partial -Destination $target -Force
    return $target
}

function Expand-Entries($engine, [string] $archivePath) {
    $engineDir = Join-Path $root $engine.id
    if (Test-Path -LiteralPath $engineDir) { Remove-Item -LiteralPath $engineDir -Recurse -Force }
    $zip = [IO.Compression.ZipFile]::OpenRead($archivePath)
    try {
        foreach ($rule in $engine.extract) {
            $isDir = $rule.from.EndsWith('/')
            $matched = 0
            foreach ($entry in $zip.Entries) {
                if ($entry.FullName.EndsWith('/')) { continue }
                if ($isDir) {
                    if (-not $entry.FullName.StartsWith($rule.from)) { continue }
                    $relative = $entry.FullName.Substring($rule.from.Length)
                    $dest = Join-Path $root ($rule.to + $relative)
                } else {
                    if ($entry.FullName -ne $rule.from) { continue }
                    $dest = Join-Path $root $rule.to
                }
                $full = [IO.Path]::GetFullPath($dest)
                if (-not $full.StartsWith([IO.Path]::GetFullPath($root))) { throw "Refusing to extract outside engines/: $($entry.FullName)" }
                New-Item -ItemType Directory -Force ([IO.Path]::GetDirectoryName($full)) | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $full, $true)
                $matched++
            }
            if ($matched -eq 0) { throw "Entry '$($rule.from)' not found in $([IO.Path]::GetFileName($archivePath))" }
        }
    } finally {
        $zip.Dispose()
    }
    $stamp = [ordered]@{ id = $engine.id; version = $engine.version; sha256 = $engine.sha256; license = $engine.license }
    $stamp | ConvertTo-Json | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $engineDir '.stamp')
}

$selected = @($manifest.engines | Where-Object { -not $Only -or $Only -contains $_.id })
if ($selected.Count -eq 0) { throw "No engine matches -Only $($Only -join ',')" }

foreach ($engine in $selected) {
    Write-Host "[$($engine.id)] $($engine.name) $($engine.version) ($($engine.license))"
    $stampPath = Join-Path (Join-Path $root $engine.id) '.stamp'
    if (-not $Force -and (Test-Path -LiteralPath $stampPath)) {
        $stamp = Get-Content -Raw -LiteralPath $stampPath | ConvertFrom-Json
        if ($stamp.sha256 -eq $engine.sha256) { Write-Host '  up to date'; continue }
    }
    $archive = Get-VerifiedArchive $engine
    Write-Host '  SHA-256 verified'
    Expand-Entries $engine $archive
    Write-Host "  extracted to engines/$($engine.id)/"
}
Write-Host 'All engines ready.'
