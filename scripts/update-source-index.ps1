# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

[CmdletBinding(DefaultParameterSetName='Update')]
param(
    [Parameter(ParameterSetName='Check')][switch]$Check,
    [Parameter(ParameterSetName='Update')][switch]$Update
)
$ErrorActionPreference = 'Stop'
$mode = if ($Check) { '--check' } else { '--update' }
$result = & python -B (Join-Path $PSScriptRoot 'source_index.py') $mode
if ($LASTEXITCODE -ne 0) { throw 'Source index validation failed.' }
$result | ConvertFrom-Json
