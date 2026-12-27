# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

param([string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$taskProjectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$taskWorkspaceRoot = [IO.Path]::GetFullPath((Join-Path $taskProjectRoot '..'))
$taskOutput = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $taskWorkspaceRoot ('deliverables/GUI/' + (Get-Date -Format 'yyyyMMdd')) }
[void][IO.Directory]::CreateDirectory($taskOutput)
$taskProject = & (Join-Path $PSScriptRoot 'probes/new-editor-probe.ps1') -Kind Shell
& (Join-Path $PSScriptRoot 'dotnet.ps1') -DotNetArguments @('run','--project',$taskProject,'-c','Release','--',$taskOutput)
