# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Package one committed tree. Local edits must be committed first. Untracked files never enter the archive.
[CmdletBinding()]
param([string]$OutputDirectory, [string]$EvidenceDirectory, [string]$Commit = 'HEAD')

$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$workspaceRoot = if ($env:MDA_WORKSPACE) { $env:MDA_WORKSPACE } else { Split-Path $projectRoot -Parent }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $workspaceRoot 'deliverables/Source' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$zip = Join-Path $output ("MmdModern_{0}_Source.zip" -f (Get-Date -Format 'yyyyMMdd_HHmmss'))
$partial = Join-Path $output ([IO.Path]::GetRandomFileName())

# Do not accidentally archive a parent repository when running from an extracted source tree.
$prefix = & git -C $projectRoot rev-parse --show-prefix
if ($LASTEXITCODE -ne 0 -or $prefix) { throw 'Run this script from a Git checkout of the project.' }
$commit = & git -C $projectRoot rev-parse --verify --end-of-options "${Commit}^{commit}"
if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve the source commit.' }
& git -C $projectRoot diff --quiet --no-ext-diff HEAD --
if ($LASTEXITCODE -ne 0) { throw 'Source packaging requires a clean tracked tree.' }

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
[void][IO.Directory]::CreateDirectory($output)
try {
    & git -C $projectRoot archive --format=zip "--output=$partial" $commit
    if ($LASTEXITCODE -ne 0) { throw 'Git source archive failed.' }
    # Read only archived data. Never execute scripts from the requested revision.
    & python -B (Join-Path $PSScriptRoot 'source_index.py') --archive $partial
    if ($LASTEXITCODE -ne 0) { throw 'Cannot generate the archived source index.' }
    $archive = [IO.Compression.ZipFile]::OpenRead($partial)
    try {
        $moduleIndex = 'src/SOURCE_INDEX.json'
        foreach ($required in 'LICENSE', 'LICENSING.md', 'CHANGELOG.md', 'THIRD_PARTY_NOTICES.md', $moduleIndex) {
            if (-not $archive.GetEntry($required)) { throw "Missing required source entry: $required" }
        }
        $manifest = foreach ($entry in $archive.Entries) {
            if (-not $entry.Name) { continue }
            $stream = $entry.Open()
            try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash.ToLowerInvariant() }
            finally { $stream.Dispose() }
            [pscustomobject]@{ path = $entry.FullName; bytes = $entry.Length; sha256 = $hash }
        }
    } finally { $archive.Dispose() }

    $archive = [IO.Compression.ZipFile]::Open($partial, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $writer = [IO.StreamWriter]::new($archive.CreateEntry('source-manifest.json').Open())
        try { $writer.Write(($manifest | ConvertTo-Json -Depth 4)) }
        finally { $writer.Dispose() }

        if ($EvidenceDirectory) {
            foreach ($file in Get-ChildItem -LiteralPath $EvidenceDirectory -File) {
                if ($file.Extension -notin '.json', '.trx') { continue }
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, "verification/$($file.Name)")
            }
        }
    } finally { $archive.Dispose() }

    [IO.File]::Move($partial, $zip)
    [pscustomobject]@{
        createdUtc = [DateTime]::UtcNow.ToString('o')
        archive = $zip
        commit = $commit
        sha256 = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        sourceFiles = $manifest.Count
        moduleIndex = $moduleIndex
        originalUserAssetsIncluded = $false
        buildCachesIncluded = $false
    } | ConvertTo-Json | Set-Content -LiteralPath ($zip + '.json') -Encoding UTF8
    Write-Output $zip
} finally {
    if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial }
}
