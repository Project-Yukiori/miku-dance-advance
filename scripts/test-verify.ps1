# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Exercise verify.ps1 twice in the same directory. Only the dotnet boundary is simulated.
param([Parameter(Mandatory)][string]$WorkDirectory)
$ErrorActionPreference = 'Stop'
if (-not [IO.Path]::IsPathRooted($WorkDirectory) -or (Test-Path -LiteralPath $WorkDirectory)) {
    throw 'Supply a new absolute work directory.'
}
$scripts = Join-Path $WorkDirectory 'scripts'
$solution = Join-Path $WorkDirectory 'Yukiori.slnx'
$green = Join-Path $WorkDirectory 'artifacts/green'
$verify = Join-Path $scripts 'verify.ps1'
[void][IO.Directory]::CreateDirectory($scripts)
[IO.File]::Copy((Join-Path $PSScriptRoot 'verify.ps1'), $verify)
[IO.File]::WriteAllText((Join-Path $scripts 'dotnet.ps1'), @'
param([string[]]$DotNetArguments)
if ($DotNetArguments[0] -ne 'test') { return }
$name = [IO.Path]::GetFileNameWithoutExtension($DotNetArguments[1])
$logger = $DotNetArguments[[array]::IndexOf($DotNetArguments, '--logger') + 1]
$folder = $DotNetArguments[[array]::IndexOf($DotNetArguments, '--results-directory') + 1]
$trx = Join-Path $folder ($logger -replace '^trx;LogFileName=', '')
$filterIndex = [array]::IndexOf($DotNetArguments, '--filter')
$filtered = $filterIndex -ge 0
if ($filtered -and $DotNetArguments[$filterIndex + 1] -ne 'Category!=Gpu') { throw 'Unexpected filter' }
"Running $name filtered=$filtered"
$body = '<TestRun><ResultSummary outcome="Completed"><Counters total="2" executed="1" passed="1" failed="0"/></ResultSummary></TestRun>'
if ($filtered) {
    switch ($name) {
        'Mda.Integration.Tests' { return }
        'Yukiori.Formats.Tests' { $body = $body.Replace('executed="1" passed="1"', 'executed="0" passed="0"') }
        'Broken' { $body = '<TestRun>' }
        'BadCount' { $body = $body.Replace('executed="1"', 'executed="1.5"') }
        'NoCount' { $body = $body.Replace('executed="1"', '') }
        'Aborted' { $body = $body.Replace('Completed', 'Aborted') }
        'Failed' { $body = $body.Replace('failed="0"', 'failed="1"') }
        'NoFailed' { $body = $body.Replace('failed="0"', '') }
        'EmptyFailed' { $body = $body.Replace('failed="0"', 'failed=""') }
        'FractionFailed' { $body = $body.Replace('failed="0"', 'failed="0.1"') }
        'DecimalFailed' { $body = $body.Replace('failed="0"', 'failed="0.0"') }
    }
}
[IO.File]::WriteAllText($trx, $body)
if ($filtered -and $name -eq 'RunnerError') { throw 'runner returned nonzero' }
'@)

$rejected = 'Mda.Integration.Tests', 'Yukiori.Formats.Tests', 'Broken', 'BadCount', 'NoCount', 'Aborted', 'Failed',
    'NoFailed', 'EmptyFailed', 'FractionFailed', 'DecimalFailed', 'RunnerError'
$projects = foreach ($name in ($rejected + 'Last')) {
    [IO.File]::WriteAllText((Join-Path $WorkDirectory "$name.csproj"),
        '<Project><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>')
    "<Project Path=`"$name.csproj`"/>"
}
[IO.File]::WriteAllText($solution, "<Solution>$projects</Solution>")
& $verify
$prior = Join-Path $green 'full.trx'
$oldHash = (Get-FileHash -LiteralPath $prior).Hash
$unrelated = Join-Path $green 'unrelated.trx'
[IO.File]::WriteAllText($unrelated, 'unrelated')
$message = ''
try { & $verify -SkipGpu } catch { $message = $_.Exception.Message }
foreach ($name in $rejected) {
    if ($message -cnotmatch "(?m)^$([regex]::Escape($name)):") { throw "Missed $name in summary: $message" }
}
if (-not $message.Contains('runner returned nonzero') -or $message.Contains('Last:')) { throw $message }
if (Test-Path -LiteralPath $prior) { throw 'Stale report is still current' }
$backup = @(Get-ChildItem $WorkDirectory -Recurse -File -Filter full.trx)
if ($backup.Count -ne 1 -or (Get-FileHash $backup[0].FullName).Hash -ne $oldHash) { throw 'Previous report was lost' }
if ([IO.File]::ReadAllText($unrelated) -ne 'unrelated') { throw 'Unrelated file changed' }
if ([IO.File]::ReadAllText((Join-Path $green 'formats.trx')) -notmatch 'executed="0"') { throw 'Lost zero report' }
if ([IO.File]::ReadAllText((Join-Path $green 'Last.log')) -notmatch 'Running Last filtered=True') {
    throw 'Later project did not run'
}

[IO.File]::WriteAllText($solution, '<Solution/>')
$message = ''
try { & $verify } catch { $message = $_.Exception.Message }
if ($message -notmatch 'No test projects discovered') { throw 'Empty solution passed' }
'Verification report checks passed.'
