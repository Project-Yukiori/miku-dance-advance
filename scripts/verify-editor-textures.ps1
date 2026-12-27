# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

[CmdletBinding()]
param([string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$taskProject = & (Join-Path $PSScriptRoot 'probes/new-editor-probe.ps1') -Kind Texture
$taskProbeRoot = Split-Path $taskProject -Parent
$taskBinaryDirectory = Join-Path $taskProbeRoot 'bin'
$taskOutput = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $taskProbeRoot 'evidence' }
[void][IO.Directory]::CreateDirectory($taskOutput)
& (Join-Path $PSScriptRoot 'dotnet.ps1') -DotNetArguments @('build',$taskProject,'-c','Release','--nologo')
$taskDotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source
Push-Location $taskProbeRoot
try {
    & $taskDotnet (Join-Path $taskBinaryDirectory 'EditorTextureProbe.dll') $taskOutput
    if ($LASTEXITCODE -ne 0) { throw "Editor texture verification failed with exit code $LASTEXITCODE" }
} finally { Pop-Location }
