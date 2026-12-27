# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

param(
    [switch]$SkipGpu,
    [string]$ArtifactsDirectory = 'artifacts'
)
$ErrorActionPreference = 'Stop'
$invoke = Join-Path $PSScriptRoot 'dotnet.ps1'
$projectRoot = Split-Path $PSScriptRoot -Parent
$solutionPath = Join-Path $projectRoot 'Yukiori.slnx'
& $invoke -DotNetArguments @('restore', $solutionPath, '--locked-mode')
& $invoke -DotNetArguments @('build', $solutionPath, '-c', 'Release', '--no-restore')

# Preserve report names consumed by existing tooling. New test projects use their project name.
$reportNames = @{
    'Mda.Integration.Tests' = 'full'
    'Yukiori.Formats.Tests' = 'formats'
    'Yukiori.Application.Tests' = 'application'
    'Yukiori.ViewOutput.Tests' = 'view-output'
    'Yukiori.ViewOutput.FFmpeg.Tests' = 'view-ffmpeg'
}
$ArtifactsDirectory = [IO.Path]::GetFullPath([IO.Path]::Combine($projectRoot, $ArtifactsDirectory))
$resultsDirectory = Join-Path $ArtifactsDirectory 'green'
New-Item -ItemType Directory -Path $resultsDirectory -Force | Out-Null
$failures = [Collections.Generic.List[string]]::new()

function Assert-TestReport([string]$trxPath) {
    $run = [xml]::new()
    $run.XmlResolver = $null
    $run.Load($trxPath)
    $summary = $run.TestRun.ResultSummary
    [long]$executed = 0
    if (-not [long]::TryParse($summary.Counters.executed, [ref]$executed) -or $executed -lt 1) {
        throw "Expected at least one executed test in $trxPath"
    }
    [long]$failed = 0
    if ($summary.outcome -notin 'Completed', 'Passed' -or
        -not [long]::TryParse($summary.Counters.failed, [ref]$failed) -or $failed -ne 0) {
        throw "Unsuccessful test summary in $trxPath"
    }
}

$previous = Join-Path $ArtifactsDirectory ('previous-' + [guid]::NewGuid().ToString('N'))
function Invoke-Check([string]$name, [string[]]$arguments, [string]$report) {
    $logPath = Join-Path $resultsDirectory "$report.log"
    $trxPath = Join-Path $resultsDirectory "$report.trx"
    $ready = $false
    try {
        # Keep prior results outside green. A successful exit does not guarantee a fresh TRX.
        foreach ($path in $trxPath, $logPath) {
            if ([IO.File]::Exists($path)) {
                [void][IO.Directory]::CreateDirectory($previous)
                [IO.File]::Move($path, (Join-Path $previous ([IO.Path]::GetFileName($path))))
            }
        }
        $ready = $true
        & $invoke -DotNetArguments $arguments 2>&1 | Tee-Object -FilePath $logPath
        Assert-TestReport $trxPath
    } catch {
        $failure = "${name}: $($_.Exception.Message) (log: $logPath)"
        $failures.Add($failure)
        if ($ready) { Add-Content -LiteralPath $logPath -Value $failure -ErrorAction Continue }
        Write-Warning $failure
    }
}
$suiteCount = 0
$solution = [xml](Get-Content -LiteralPath $solutionPath -Raw -Encoding UTF8)
foreach ($project in $solution.SelectNodes('//Project[@Path]')) {
    $projectPath = Join-Path $projectRoot $project.GetAttribute('Path')
    $definition = [xml](Get-Content -LiteralPath $projectPath -Raw -Encoding UTF8)
    if ($null -eq $definition.SelectSingleNode('/Project/PropertyGroup/IsTestProject[text()="true"]')) { continue }

    $name = [IO.Path]::GetFileNameWithoutExtension($projectPath)
    $report = if ($reportNames.ContainsKey($name)) { $reportNames[$name] } else { $name }
    $testArguments = @('test', $projectPath, '-c', 'Release', '--no-build', '--no-restore',
        '--logger', "trx;LogFileName=$report.trx", '--results-directory', $resultsDirectory)
    if ($SkipGpu) { $testArguments += @('--filter', 'Category!=Gpu') }
    $suiteCount++
    Invoke-Check $name $testArguments $report
}
if ($suiteCount -eq 0) { throw "No test projects discovered in $solutionPath." }
if ($failures.Count -gt 0) {
    throw "Verification failed:`n$($failures -join [Environment]::NewLine)"
}
