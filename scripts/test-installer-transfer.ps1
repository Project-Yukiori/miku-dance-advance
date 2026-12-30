#Requires -Version 5.1
# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Offline only. The store is in memory and the "binaries" are tiny UTF-8 strings.
param([Parameter(Mandatory)][string]$WorkDirectory)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../installer/transfer.ps1')
$workspace = [IO.Path]::GetFullPath($WorkDirectory)
Assert-LocalPath $workspace
if ([IO.Directory]::Exists($workspace)) { throw 'Supply a new, private work directory' }

function Assert-That([bool]$Condition, [string]$Reason) {
    if (!$Condition) { throw $Reason }
}

function Expect-Error([scriptblock]$Operation, [string]$Reason) {
    try { & $Operation } catch {
        if ($_.Exception.Message -notmatch $Reason) { throw }
        return
    }
    throw "Expected rejection: $Reason"
}

function Write-Text([string]$Path, [string]$Text) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($false))
}

function Write-Sample([string]$Root, [string]$Prefix, [string]$Version) {
    $names = @('runtime.dll', 'plugins/mda.style.star-rail/Mda.StylePlugin.StarRail.dll',
        'plugins/mda.style.star-rail/Mda.StylePlugin.StarRail.deps.json', 'plugins/mda.style.star-rail/mda-plugin.json',
        "$Prefix.App.exe", "$Prefix.App.dll", "$Prefix.App.deps.json", "$Prefix.App.runtimeconfig.json")
    if ($Prefix -eq 'Mmd.Modern') {
        $names += @('plugins/mda.style.genshin/Mda.StylePlugin.Genshin.dll',
            'plugins/mda.style.genshin/Mda.StylePlugin.Genshin.deps.json', 'plugins/mda.style.genshin/mda-plugin.json')
    }
    foreach ($relative in $classicComponentRequiredFiles) { $names += $relative.Replace('Mda.', "$Prefix.") }
    if ($Prefix -eq 'Mda') { $names += 'release-acceptance.json' }
    $files = foreach ($name in $names) {
        $path = Join-Path $Root $name
        Write-Text $path "$name-$Version"
        @{ path = $name; sha256 = (Get-FileHash -LiteralPath $path).Hash }
    }
    Write-Text "$Root\package-manifest.json" (@{
        schemaVersion = 1; product = 'MDA'; version = $Version; runtime = 'win-x64'
        selfContained = $true; files = $files
    } | ConvertTo-Json -Depth 4)
    if ($Prefix -ne 'Mda') {
        Write-Text "$Root\release-acceptance.json" ('{"mode":"ci-prerelease","status":"passed","payload":{"fileCount":' + $files.Count + '}}')
    }
}

function New-Fixture([string]$Case, [string]$Prefix = 'Mmd.Modern', [switch]$Move, [switch]$Modern) {
    $root = Join-Path $workspace $Case
    $script:old = "$root\old"
    $script:to = if ($Move) { "$root\new path" } else { $old }
    $script:package = "$root\incoming"
    $script:manifestPath = "$package\package-manifest.json"
    $script:selection = if ($Modern) { 'no' } else { 'yes' }
    $script:registration = $null
    $script:memory = [pscustomobject]@{ value = $null }
    $memory | Add-Member ScriptMethod GetValue { param($key) $this.value }
    $memory | Add-Member ScriptMethod SetValue { param($key,$data) $this.value = $data }
    $memory | Add-Member ScriptMethod DeleteValue { param($key) $this.value = $null }
    Write-Sample $package 'Mda' '2.0.0'
    if ($Prefix) {
        Write-Sample $old $Prefix '1.0.0'
        $script:registration = [pscustomobject]@{
            InstallLocation = "$old\"; DisplayVersion = '1.0.0'; UninstallString = '"' + $old + '\unins000.exe"'
        }
        Write-Text "$old\unins000.exe" 'original uninstaller'
        Write-Text "$old\unins000.dat" 'original log'
    }
    Write-Text "$old\project.pmc" 'project'
    Write-Text "$old\mine\Mmd.Modern.App.exe" 'unrelated'
    Write-Text "$root\data\Plugins\old.dll" 'private'
    Write-Text "$root\data\Plugins-v3\grants.json" 'opaque'
    Write-Text "$root\data\Config\editor-preferences.json" 'old preferences'
}

function Run-Step([string]$Action) {
    Invoke-Transfer $memory $registration $Action $to $selection $manifestPath '2.0.0' | Out-Null
}

function Check-Private {
    $data = (Split-Path -Parent $old) + '\data'
    Assert-That ([IO.File]::ReadAllText("$old\project.pmc") -ceq 'project') 'project'
    Assert-That ([IO.File]::ReadAllText("$old\mine\Mmd.Modern.App.exe") -ceq 'unrelated') 'foreign file'
    Assert-That ([IO.File]::ReadAllText("$data\Plugins\old.dll") -ceq 'private') 'old plugin'
    Assert-That ([IO.File]::ReadAllText("$data\Plugins-v3\grants.json") -ceq 'opaque') 'grants'
    Assert-That ([IO.File]::ReadAllText("$data\Config\editor-preferences.json") -ceq 'old preferences') 'preferences'
}

function Finish-Install([switch]$StageOnly) {
    $newFiles = (Get-ChildItem -LiteralPath $package -Recurse -File)
    foreach ($item in $newFiles) {
        $name = $item.FullName.Substring($package.Length + 1)
        if ($selection -eq 'no' -and $name -match '^(tools\\classic|classic-host)\\') { continue }
        Write-Text "$to\$name" ([IO.File]::ReadAllText($item.FullName))
    }
    if ($StageOnly) { return }
    Run-Step Verify
    Run-Step Commit
    Assert-That ($null -eq $memory.value) 'pending state'
    Assert-That ([IO.File]::ReadAllText("$to\Mda.App.exe") -ceq 'Mda.App.exe-2.0.0') 'entry'
    foreach ($name in 'Mmd.Modern.App.exe','Mmd.Modern.App.dll','Mmd.Modern.App.runtimeconfig.json',
        'Mmd.Modern.App.deps.json','classic-host\Mmd.Modern.ViewOutput.D3D9.Compatibility.dll','tools\classic\Mmd.Modern.D3D9.Compatibility.dll',
        'plugins\mda.style.genshin\Mda.StylePlugin.Genshin.dll') {
        Assert-That (![IO.File]::Exists("$old\$name")) "retired $name"
    }
    Assert-ClassicPayload $to ($selection -eq 'yes')
    foreach ($relative in $classicComponentRequiredFiles) {
        $legacy = $relative.Replace('Mda.', 'Mmd.Modern.')
        if ($legacy -ne $relative) { Assert-That (![IO.File]::Exists("$old\$legacy")) "old $legacy" }
        if ($selection -eq 'yes') {
            Assert-That ([IO.File]::ReadAllText("$to\$relative") -ceq "$relative-2.0.0") "wrong $relative"
        }
    }
    Assert-That (![IO.File]::Exists("$to\plugins\old.dll")) 'old plugin copied'
    Assert-That (@(Get-ChildItem -LiteralPath $old -Force -Filter '.mda-backup-*').Count -eq 0) 'backup residue'
    Check-Private
}

function Test-Case([string]$Name, [scriptblock]$Body) {
    & $Body
    Write-Output "PASS $Name"
}

Test-Case missingChildStillChecksParent {
    $parent = Join-Path $workspace 'file-as-parent'
    Assert-LocalPath "$parent\missing\item"
    Write-Text $parent 'untouched'
    Expect-Error { Assert-LocalPath "$parent\missing\item" } 'Not a directory'
    Assert-That ([IO.File]::ReadAllText($parent) -ceq 'untouched') 'parent changed'
}

Test-Case digest {
    $path = "$workspace\hash [sample].bin"
    Write-Text $path ''
    Assert-That ((Get-Digest $path) -ceq 'E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855') 'empty SHA256'
    Write-Text $path 'abc'
    Assert-That ((Get-Digest $path) -ceq 'BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD') 'abc SHA256'
    $locked = [IO.File]::Open($path, 'Open', 'Read', 'None')
    try {
        try { Get-Digest $path; throw 'Accepted an unreadable file' }
        catch [IO.IOException] {}
    } finally { $locked.Dispose() }
    [IO.File]::Delete($path)
    try { Get-Digest $path; throw 'Accepted a missing file' }
    catch [IO.FileNotFoundException] {}
}
Test-Case withoutFileHash {
    New-Fixture withoutFileHash -Modern
    # Setup may inherit a module path without the Windows PowerShell hash function.
    # Only shadow it after building the independent manifest.
    function Get-FileHash { throw 'Unexpected dependency on Get-FileHash' }
    Run-Step Prepare
    Run-Step Rollback
    Assert-That ([IO.File]::ReadAllText("$old\Mmd.Modern.App.exe") -ceq 'Mmd.Modern.App.exe-1.0.0') 'rollback entry'
    Run-Step Prepare
    Finish-Install -StageOnly
    Write-Text "$to\Mda.App.exe" 'changed'
    Expect-Error { Run-Step Verify } 'Incomplete install: Mda\.App\.exe'
    Expect-Error { Run-Step Commit } 'Incomplete install: Mda\.App\.exe'
    Assert-That ($null -ne $memory.value) 'discarded pending state'
    Write-Text "$to\Mda.App.exe" 'Mda.App.exe-2.0.0'
    Run-Step Prepare
    Finish-Install
}
function Assert-Failure([scriptblock]$Operation, [string]$Kind, [string]$Path) {
    try { & $Operation } catch {
        $report = @(Get-TransferFailure $_.Exception $to)
        Assert-That ($report.Count -eq 3 -and $report[0] -ceq $Kind) "Expected $Kind, got $report"
        Assert-That ($report[1] -ceq $Path -and $report[2]) "Wrong transfer detail: $report"
        return
    }
    throw "Expected transfer failure: $Kind"
}

function Add-Notice([string]$Root, [string]$Name, [string]$Text) {
    $receipt = "$Root\package-manifest.json"
    $data = [IO.File]::ReadAllText($receipt) | ConvertFrom-Json
    $path = Get-PayloadPath $Root $Name
    Write-Text $path $Text
    $data.files += @{ path = $Name; sha256 = (Get-Digest $path) }
    Write-Text $receipt ($data | ConvertTo-Json -Depth 5)
    if ($Root -eq $old) {
        Write-Text "$Root\release-acceptance.json" ('{"mode":"ci-prerelease","status":"passed","payload":{"fileCount":' + $data.files.Count + '}}')
    }
}

foreach ($move in $false,$true) {
    foreach ($identical in $false,$true) {
        Test-Case "notice-$move-$identical" {
            if ($move) { New-Fixture "notice-$move-$identical" -Move }
            else { New-Fixture "notice-$move-$identical" '' }
            $name = 'licenses/FFmpeg/COPYING.GPLv3'
            Add-Notice $package $name 'package'
            $item = Get-PayloadPath $to $name
            $text = if ($identical) { 'package' } else { 'local' }
            Write-Text $item $text
            Run-Step Prepare
            Assert-That (![IO.File]::Exists($item)) 'not staged'
            Run-Step Rollback
            Assert-That ([IO.File]::ReadAllText($item) -ceq $text) 'wrong rollback'
            Run-Step Prepare
            Finish-Install
            Assert-That ([IO.File]::ReadAllText($item) -ceq 'package') 'wrong installed notice'
            $kept = @(Get-ChildItem -LiteralPath $to -Force -Directory -Filter '.mda-preserved-*')
            Assert-That ($kept.Count -eq 1) 'missing backup'
            $copy = Get-PayloadPath $kept[0].FullName "$name.bak"
            Assert-That ([IO.File]::ReadAllText($copy) -ceq $text) 'lost foreign file'
        }
    }

    Test-Case "registeredNotice-$move" {
        New-Fixture "registeredNotice-$move" 'Mmd.Modern' -Move:$move
        $registration | Add-Member NoteProperty AppPath $old
        $registration.InstallLocation = $null
        foreach ($name in 'licenses/FFmpeg/COPYING.GPLv3','licenses/other/notice.txt') {
            Add-Notice $old $name 'original'
            Add-Notice $package $name 'original'
        }
        $path = Get-PayloadPath $old $name
        Write-Text $path 'edited'
        if ($move) { Assert-Failure { Run-Step Prepare } Changed $path }
        else { Run-Step Prepare; Run-Step Rollback }
        Assert-That ([IO.File]::ReadAllText($path) -ceq 'edited') 'changed modified file'
        Write-Text $path 'original'
        Run-Step Prepare
        Assert-That (![IO.File]::Exists($path)) 'old notice not staged'
        Run-Step Rollback
        Assert-That ([IO.File]::ReadAllText($path) -ceq 'original') 'bad rollback'
        Run-Step Prepare
        Finish-Install
        Write-Text "$to\unins000.exe" 'v2 uninstaller'
        Write-Text "$to\unins000.dat" 'v2 journal'
        $registration = [pscustomobject]@{
            InstallLocation = "$to\"; AppPath = $to; DisplayVersion = '2.0.0'; UninstallString = '"' + $to + '\unins000.exe"'
        }
        Run-Step Prepare
        Run-Step Rollback
        Assert-That ([IO.File]::ReadAllText((Get-PayloadPath $to $name)) -ceq 'original') 'lost v2 notice'
    }
}

Test-Case staleRegistration {
    New-Fixture staleRegistration -Move
    $registration | Add-Member NoteProperty AppPath "$old-moved"
    Assert-Failure { Run-Step Prepare } Registration "$old / $old-moved"
    $registration.InstallLocation = $null
    Assert-Failure { Run-Step Prepare } Registration "$old-moved"
    $registration.UninstallString = '"' + "$old-moved" + '\unins000.exe"'
    Assert-Failure { Run-Step Prepare } PreviousFolder "$old-moved"
    $registration.UninstallString = '"' + $old + '\unins000.exe"'
    $registration.AppPath = $old
    $registration.InstallLocation = [string[]]@($old)
    Assert-Failure { Run-Step Prepare } Registration 'InstallLocation'
    $registration.InstallLocation = $null
    $registration.UninstallString += ' /unexpected'
    Assert-Failure { Run-Step Prepare } Registration $old
    Assert-That (!$memory.value -and [IO.File]::Exists("$old\Mmd.Modern.App.exe")) 'touched original'
    Check-Private
}

Test-Case transferDiagnostic {
    New-Fixture transferDiagnostic
    $path = "$old\runtime.dll"
    $lock = [IO.File]::Open($path, 'Open', 'Read', 'None')
    try { Assert-Failure { Run-Step Prepare } Busy $path } finally { $lock.Dispose() }
    Assert-Failure { throw [IO.DriveNotFoundException]::new('offline') } Drive $to
    Assert-Failure { throw [UnauthorizedAccessException]::new('test') } Denied $to
    Run-Step Prepare
    $original = $to
    $to = "$old-other"
    Assert-Failure { Run-Step Prepare } Retry $original
    $to = $original
    Run-Step Rollback
    Check-Private
}

Test-Case missingPreviousFolder {
    New-Fixture lostSource -Move
    [void][IO.Directory]::CreateDirectory($to)
    $moved = "$old-moved"
    [IO.Directory]::Move($old, $moved)
    Assert-Failure { Run-Step Prepare } PreviousFolder $old
    Assert-That (!$memory.value -and ![IO.Directory]::Exists($old)) 'lost registration was treated as fresh'
    Assert-That (![IO.Directory]::GetFileSystemEntries($to).Length) 'touched empty destination'
    # Simulate restoring the intact original to the registered location.
    [IO.Directory]::Move($moved, $old)
    $receipt = "$old\package-manifest.json"
    [IO.File]::Move($receipt, "$receipt.before")
    Write-Text "$old\unknown.txt" 'private'
    Assert-Failure { Run-Step Prepare } PreviousManifest $receipt
    Assert-That (!$memory.value -and [IO.File]::Exists("$old\Mmd.Modern.App.exe")) 'staged without manifest'
    [IO.File]::Move("$receipt.before", $receipt)
    Run-Step Prepare
    Finish-Install
    Assert-That ([IO.File]::ReadAllText("$old\unknown.txt") -ceq 'private') 'claimed unrelated file'
}

function Confirm-Fresh {
    Invoke-Transfer $memory $registration Prepare $to $selection $manifestPath '2.0.0' $old
}

function Get-FixtureProof([string]$Root) {
    return (@(Get-ChildItem -LiteralPath $Root -Force -File -Recurse | Sort-Object FullName |
        ForEach-Object { $_.FullName + ':' + (Get-Digest $_.FullName) }) -join '|')
}

foreach ($missing in $false,$true) {
    Test-Case "separateInstall-$missing" {
        $prefix = if ($missing) { 'Mmd.Modern' } else { '' }
        New-Fixture "separateInstall-$missing" $prefix -Move
        $saved = "$old-preserved"
        Write-Text "$old\.mda-backup-prior\original.bak" 'prior'
        if ($missing) {
            [IO.Directory]::Move($old, $saved)
        } else {
            $registration = $null
            $saved = $old
            $name = 'licenses/FFmpeg/COPYING.GPLv3'
            Add-Notice $package $name 'notice'
            Write-Text "$old\$name" 'notice'
        }
        $data = (Split-Path -Parent $old) + '\data'
        $proof = Get-FixtureProof $saved
        $personal = Get-FixtureProof $data
        [void][IO.Directory]::CreateDirectory($to)
        if ($missing) {
            Assert-Failure { Run-Step Prepare } PreviousFolder $old
            Assert-That (!$memory.value) 'claimed source without consent'
            $receipt = Confirm-Fresh
            Assert-That (!$receipt.Entry -and !$receipt.Resume) 'inherited shortcut or association'
            $state = $memory.value | ConvertFrom-Json
            Assert-That (!$state.source -and !$state.files.Count) 'retired moved files'
            $journal = $memory.value
            Assert-Failure { Confirm-Fresh } Retry $to
            Assert-That ($journal -ceq $memory.value) 'replaced pending transaction'
        } else {
            $empty = $to
            $to = $old
            Assert-Failure { Run-Step Prepare } Recovery "$old\.mda-backup-prior"
            Assert-That ((Get-FixtureProof $saved) -ceq $proof) 'lost notice'
            $to = $empty
            Run-Step Prepare
        }
        # Simulate a failed shell precheck and then an explicit retry.
        Run-Step Rollback
        Assert-That (!$memory.value -and ![IO.Directory]::GetFileSystemEntries($to).Length) 'rollback'
        if ($missing) { Confirm-Fresh | Out-Null } else { Run-Step Prepare }
        Finish-Install -StageOnly
        Run-Step Verify
        Run-Step Commit
        Assert-That (!$memory.value -and [IO.File]::Exists("$to\Mda.App.exe")) 'fresh install'

        # Model Inno publishing the new uninstall entry. A later upgrade and
        # simulated uninstall must account for only this new installation.
        Write-Text "$to\unins000.exe" 'v2 uninstaller'
        Write-Text "$to\unins000.dat" 'v2 journal'
        $registration = [pscustomobject]@{
            InstallLocation = "$to\"; AppPath = $to; DisplayVersion = '2.0.0'; UninstallString = '"' + $to + '\unins000.exe"'
        }
        Run-Step Prepare
        Assert-That (($memory.value | ConvertFrom-Json).source -eq $to) 'wrong upgrade source'
        Finish-Install -StageOnly
        Run-Step Verify
        Run-Step Commit
        Write-Text "$to\unins000.exe" 'replacement'
        Write-Text "$to\unins000.dat" 'replacement log'
        $owned = @(Get-OldPayload $registration $to)
        foreach ($file in $owned) { [IO.File]::Delete((Get-PayloadPath $to $file.name)) }
        Assert-That (!(Get-FixtureProof $to) -and !$memory.value) 'uninstall residue'
        Assert-That ((Get-FixtureProof $saved) -ceq $proof) 'changed preserved files'
        Assert-That ((Get-FixtureProof $data) -ceq $personal) 'changed personal files'
        if ($missing) { Assert-That (![IO.Directory]::Exists($old)) 'recreated registered folder' }
    }
}

Test-Case freshRecheck {
    New-Fixture freshRecheck -Move
    $saved = "$old-preserved"
    [IO.Directory]::Move($old, $saved)
    $initial = $to
    Assert-Failure { Run-Step Prepare } PreviousFolder $old
    Write-Text "$to\unrelated.txt" 'keep'
    Assert-Failure { Confirm-Fresh } Occupied $to
    $to = $old
    $receipt = Confirm-Fresh
    Assert-That ($receipt.Entry -eq "$old\Mda.App.exe" -and !$receipt.Resume) 'registered shell path'
    Run-Step Rollback
    Write-Text "$old\new.txt" 'unexpected'
    Assert-Failure { Confirm-Fresh } Occupied $old
    [IO.Directory]::Move($old, "$old-changed")
    $to = "$old\child"
    Assert-Failure { Confirm-Fresh } Overlap "$old / $to"
    $to = "$initial-other"
    $registration.UninstallString += ' /unexpected'
    Assert-Failure { Confirm-Fresh } Registration $old
    $registration.UninstallString = '"' + $old + '\unins000.exe"'
    [IO.Directory]::Move($saved, $old)
    Assert-Failure { Confirm-Fresh } Registration $old
    [IO.File]::Move("$old\package-manifest.json", "$old\saved.json")
    Assert-Failure { Confirm-Fresh } Registration $old
    Assert-Failure { Run-Step Prepare } PreviousManifest "$old\package-manifest.json"
    Assert-That (!$memory.value -and [IO.File]::ReadAllText("$initial\unrelated.txt") -ceq 'keep') 'changed target'
    Check-Private
}

foreach ($empty in $false,$true) {
    Test-Case "reinstall-$empty" {
        New-Fixture "reinstall-$empty" 'Mda'
        $saved = "$old-moved"
        [IO.Directory]::Move($old, $saved)
        $proof = Get-FixtureProof $saved
        if ($empty) { [void][IO.Directory]::CreateDirectory($old) }
        $receipt = Invoke-Transfer $memory $registration Prepare $to $selection $manifestPath '2.0.0'
        $state = $memory.value | ConvertFrom-Json
        Assert-That ($receipt.Entry -eq "$old\Mda.App.exe" -and !$receipt.Resume) 'missing shell target'
        Assert-That (!$state.source -and !$state.files.Count) 'unexpected source'
        Run-Step Rollback
        Run-Step Prepare
        Finish-Install -StageOnly
        Run-Step Verify
        Run-Step Commit
        Write-Text "$to\unins000.exe" 'new'
        Write-Text "$to\unins000.dat" 'new log'
        $registration.DisplayVersion = '2.0.0'
        Run-Step Prepare
        Finish-Install -StageOnly
        Run-Step Verify
        Run-Step Commit
        Write-Text "$to\unins000.exe" 'next'
        Write-Text "$to\unins000.dat" 'next log'
        foreach ($file in @(Get-OldPayload $registration $to)) { [IO.File]::Delete((Get-PayloadPath $to $file.name)) }
        Assert-That (!(Get-FixtureProof $to) -and (Get-FixtureProof $saved) -ceq $proof) 'reinstall ownership'
    }
}

foreach ($receipt in 'missing','partial','complete') {
    Test-Case "repair-$receipt" {
        New-Fixture "repair-$receipt" 'Mda'
        $path = "$old\package-manifest.json"
        if ($receipt -eq 'missing') { [IO.File]::Delete($path) }
        if ($receipt -eq 'partial') {
            $data = [IO.File]::ReadAllText($path) | ConvertFrom-Json
            $data.files = @($data.files | Where-Object path -ne 'Mda.App.dll')
            Write-Text $path ($data | ConvertTo-Json -Depth 5)
        }
        [IO.File]::Delete("$old\Mda.App.exe")
        Write-Text "$old\runtime.dll" 'custom'
        $before = Get-FixtureProof $old
        Run-Step Prepare
        Run-Step Rollback
        Assert-That ((Get-FixtureProof $old) -ceq $before) 'repair rollback'
        Run-Step Prepare
        Finish-Install -StageOnly
        Expect-Error { Run-Step Rollback } 'Occupied rollback path'
        Run-Step Prepare
        Finish-Install
        $dir = @(Get-ChildItem -LiteralPath $old -Directory -Force -Filter '.mda-preserved-*')
        Assert-That ($dir.Count -eq 1) 'backup count'
        $backup = Get-FixtureProof $dir[0].FullName
        Assert-That ([IO.File]::ReadAllText($dir[0].FullName + '\runtime.dll.bak') -ceq 'custom') 'lost modified runtime'
        $registration.DisplayVersion = '2.0.0'
        Write-Text "$old\unins000.exe" 'new'
        Write-Text "$old\unins000.dat" 'new log'
        Run-Step Prepare
        Finish-Install
        Write-Text "$old\unins000.exe" 'next'
        Write-Text "$old\unins000.dat" 'next log'
        foreach ($file in @(Get-OldPayload $registration $old)) { [IO.File]::Delete((Get-PayloadPath $old $file.name)) }
        Assert-That ((Get-FixtureProof $dir[0].FullName) -ceq $backup) 'backup lost on uninstall'
        Check-Private
    }
}

foreach ($kind in 'empty','blank','cut','unfinished') {
    Test-Case "receipt-$kind" {
        New-Fixture "receipt-$kind" 'Mda'
        $path = "$old\package-manifest.json"
        $fragment = switch ($kind) {
            empty { '' }
            blank { '   ' }
            cut { '{"schemaVersion":1,"product":"MDA","files":[' }
            unfinished { '{"files":[{"path":"runtime.dll","sha256":"' + (Get-Digest "$old\runtime.dll") + '"}' }
        }
        Write-Text $path $fragment
        $original = Get-FixtureProof $old
        Run-Step Prepare
        Run-Step Rollback
        Assert-That ((Get-FixtureProof $old) -ceq $original) 'fragment rollback'
        Run-Step Prepare
        Finish-Install
        $dir = @(Get-ChildItem -LiteralPath $old -Directory -Force -Filter '.mda-preserved-*')
        Assert-That ($dir.Count -eq 1) 'missing retained files'
        $root = $dir[0].FullName
        Assert-That ([IO.File]::ReadAllText("$root\package-manifest.json.bak") -ceq $fragment) 'lost fragment'
        Assert-That ([IO.File]::ReadAllText("$root\runtime.dll.bak") -ceq 'runtime.dll-1.0.0') 'trusted fragment'
        Assert-That ((Get-Digest $path) -eq (Get-Digest $manifestPath)) 'wrong installed receipt'
    }
}

Test-Case receiptBoundaries {
    New-Fixture receiptBoundaries 'Mda'
    $path = "$old\package-manifest.json"
    $cut = '{"schemaVersion":1,"product":"MDA","files":['
    $full = [IO.File]::ReadAllText($path)
    foreach ($bad in $full.Replace('"MDA"','"Other"'), $full.Replace('"win-x64"','"other"'),
        $cut.Replace('"MDA"','"Other"'), '{"product":"Other"', '{"schemaVersion":2,"files":[', '{bad}', '{}') {
        Write-Text $path $bad
        $before = Get-FixtureProof $old
        Expect-Error { Run-Step Prepare } '.+'
        Assert-That (!$memory.value -and (Get-FixtureProof $old) -ceq $before) 'accepted invalid identity'
    }
    Write-Text $path $cut
    $lock = [IO.File]::Open($path, 'Open', 'Read', 'None')
    try { Assert-Failure { Run-Step Prepare } Busy $path } finally { $lock.Dispose() }
    $to = "$old-other"
    Expect-Error { Run-Step Prepare } '.+'
    $to = $old
    Write-Text "$old\plugins\other.dll" 'private'
    Assert-Failure { Run-Step Prepare } Occupied "$old\plugins\other.dll"
    Assert-That (!$memory.value -and [IO.File]::ReadAllText($path) -ceq $cut) 'staged invalid source'
    New-Fixture noRegistration ''
    $to = $old
    Write-Text "$old\package-manifest.json" $cut
    Assert-Failure { Run-Step Prepare } Occupied "$old\package-manifest.json"
    New-Fixture badIncoming 'Mda'
    $to = $old
    Write-Text $manifestPath $cut
    Expect-Error { Run-Step Prepare } '.+'
    Assert-That (!$memory.value) 'accepted broken package'
}

Test-Case preservedConflict {
    New-Fixture preservedConflict 'Mda'
    Write-Text "$old\runtime.dll" 'edited'
    Run-Step Prepare
    $moves = @(Get-Moves ($memory.value | ConvertFrom-Json) | Where-Object keep)
    Assert-That ($moves.Count -eq 1) 'wrong retention set'
    Write-Text $moves[0].backup 'conflict'
    Assert-Failure { Run-Step Prepare } Recovery $moves[0].backup
    Assert-Failure { Run-Step Rollback } Recovery $moves[0].backup
    Assert-That ([IO.File]::ReadAllText($moves[0].backup) -ceq 'conflict') 'backup overwritten'
    Write-Text $moves[0].backup 'edited'
    Run-Step Rollback
    Assert-That ([IO.File]::ReadAllText("$old\runtime.dll") -ceq 'edited') 'lost original'
}

Test-Case oldJournal {
    New-Fixture oldJournal 'Mda'
    Run-Step Prepare
    $state = $memory.value | ConvertFrom-Json
    $state.PSObject.Properties.Remove('entry')
    foreach ($file in $state.files) { $file.PSObject.Properties.Remove('keep') }
    $memory.value = $state | ConvertTo-Json -Depth 5 -Compress
    $retry = Invoke-Transfer $memory $registration Prepare $to $selection $manifestPath '2.0.0'
    Assert-That ($retry.Entry -ceq "$old\Mda.App.exe" -and $retry.Resume) 'lost original pending entry'
    Finish-Install
}

Test-Case uninstallerConflict {
    New-Fixture uninstallerConflict 'Mda'
    [IO.File]::Move("$old\unins000.dat", "$old\saved")
    Assert-Failure { Run-Step Prepare } Registration "$old\unins000.dat"
    [IO.File]::Move("$old\saved", "$old\unins000.dat")
    Write-Text "$old\unins001.exe" 'other'
    Assert-Failure { Run-Step Prepare } Occupied "$old\unins001.exe"
    Assert-That (!$memory.value -and [IO.File]::ReadAllText("$old\unins001.exe") -ceq 'other') 'adopted other installer'
}

foreach ($prefix in 'Mda','Mmd.Modern') {
    Test-Case "associationRollback-$prefix" {
        New-Fixture "associationRollback-$prefix" $prefix -Move
        $proof = Get-FixtureProof $old
        $entry = "$old\$prefix.App.exe"
        $command = '"' + $entry + '" --open "%1"'
        $shell = @{ pma = $command; application = $command; pmcIcon = 'other' }
        $plan = Invoke-Transfer $memory $registration Prepare $to $selection $manifestPath '2.0.0'
        Assert-That ($plan.Entry -ceq $entry -and ![IO.File]::Exists($entry)) 'entry not staged'
        # Model Inno declining to skip associations that would lose their target.
        if ($shell.pmcIcon -eq 'other' -and $shell.pma -ceq ('"' + $plan.Entry + '" --open "%1"')) {
            Run-Step Rollback
        }
        Assert-That (!$memory.value -and (Get-FixtureProof $old) -ceq $proof) 'association rollback'
        Assert-That ($shell.application -ceq $command -and [IO.File]::Exists($entry)) 'broken command'
        Run-Step Prepare
        Finish-Install
    }
}

Test-Case shellContract {
    $iss = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../installer/MDA.iss'))
    foreach ($rule in @(
        "SameUserDataPath(ExtractFileDir(PreviousEntry), ExpandConstant('{app}'))",
        "CompareText(Exe, AddBackslash(ExpandConstant('{app}')) + LegacyEditor) = 0",
        "EditorPathMatches(Target) and (Arguments = '')",
        "CompareText(WorkingDir, ExtractFileDir(Target)) = 0",
        "EditorPathMatches(Exe) and (CompareText(Command, OpenCommand(Exe)) = 0)",
        "EditorPathMatches(Exe) and (CompareText(Value, IconValue(Exe)) = 0)",
        "if SkipAssociations and RetiresPreviousEntry then ReconcileShell(CheckRetiring);",
        "if ManagedCommand(Key, Exe) and (CompareText(Exe, PreviousEntry) = 0) then",
        "CheckRetiringCommand(AppKey);",
        "CheckRetiringCommand(LegacyKey);",
        "if Mode = CheckRetiring then",
        "CheckRetiringCommand(Key);",
        "if not SkipAssociations then ReconcileShell(ApplyShell)",
        "else if Owned and (Mode <> CheckShell) then",
        "RemoveMatching(Key + '\DefaultIcon', '', IconValue(Exe));",
        "RemoveMatching(Key + OpenVerb, '', OpenCommand(Exe));",
        "if ManagedCommand(AppKey, Exe) then",
        "if OwnedLink(Path, False) and not DeleteFile(Path) then",
        "if not TransferComplete then Result := 1;"
    )) { Assert-That ($iss.Contains($rule)) $rule }
}

Test-Case uninstallAfterConflict {
    $iss = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../installer/MDA.iss'))
    $remove = $iss.Substring($iss.IndexOf('procedure CurUninstallStepChanged'))
    Assert-That ($iss -notmatch 'MdaSkip(Associations|Group)') 'installation conflict suppressed uninstall'
    Assert-That ($remove -match 'AllowCurrent := True;\s+ReconcileShell\(RemoveShell\);\s+RemoveLink\(ExpandConstant\(''\{group\}\\MDA\.lnk''\)\);') 'live shell cleanup'
    Assert-That ($remove.Contains("EditorPathMatches(DesktopTarget) then RemoveLink(ExpandConstant('{autodesktop}\MDA.lnk'))")) 'desktop ownership'
}

Test-Case setupDiagnostics {
    # Do not launch Setup or read the registry here. Check the connection
    # between the helper's reason codes, localized messages and Inno's log.
    $iss = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../installer/MDA.iss'))
    Assert-That ($iss -match '(?m)^SetupLogging=yes\r?$') 'default logging'
    Assert-That ($iss.Contains("Path := ExpandConstant('{log}');")) 'actual Inno log path'
    Assert-That ($iss.Contains("if (Path <> '') and FileExists(Path) then")) 'unavailable log'
    Assert-That ($iss.Contains("ReportPath := ExpandConstant('{tmp}\transfer-') + IntToStr(TransferAttempt)")) 'isolated errors'
    Assert-That ($iss.Contains("if Recovery <> '' then Result := Recovery")) 'rollback detail'
    Assert-That ($iss.Contains('DisableProgramGroupPage=no')) 'alternative Start Menu folder'
    Assert-That ($iss.Contains("and not WizardSilent and IsPlainLocalUserDataPath(Lines[1])")) 'no silent consent'
    Assert-That ($iss.Contains('MB_YESNO or MB_DEFBUTTON2) = IDYES')) 'explicit consent'
    Assert-That ($iss.Contains("Result := RunTransfer('Prepare', Lines[1]);")) 'recheck registered path'
    foreach ($language in 'english','chinesesimplified','japanese') {
        foreach ($reason in 'Occupied','Changed','Busy','Denied','Missing','Registration','Overlap','Unsafe',
            'PreviousFolder','Fresh','Skipped','PreviousManifest','Drive','DataOverlap','Retry','Incomplete','Recovery','Launch','Shortcut','Association','Registry',
            'Transfer','Receipt','Log','NoLog','Keep','PreparingFiles','VerifyingFiles','FinishingFiles') {
            $lines = [regex]::Matches($iss, "(?m)^$language\.Setup$reason=(.+)$")
            Assert-That ($lines.Count -eq 1) "$language $reason"
            $text = $lines[0].Groups[1].Value
            Assert-That (($text.Contains('%1')) -eq ($reason -eq 'Log')) "log placeholder: $language $reason"
        }
    }
}

Test-Case fresh { New-Fixture fresh ''; Run-Step Prepare; Finish-Install }
Test-Case legacy { New-Fixture legacy; Run-Step Prepare; Finish-Install }
Test-Case addClassic {
    New-Fixture addClassic
    foreach ($relative in $classicComponentRequiredFiles) {
        $legacy = $relative.Replace('Mda.', 'Mmd.Modern.')
        [IO.File]::Delete("$old\$legacy")
    }
    Run-Step Prepare
    Finish-Install
}
Test-Case modern { New-Fixture modern -Modern; Run-Step Prepare; Finish-Install }
Test-Case relocate { New-Fixture relocate -Move; Run-Step Prepare; Finish-Install }
Test-Case repeat { New-Fixture repeat 'Mda' -Modern; Run-Step Prepare; Finish-Install }
Test-Case rollback {
    New-Fixture rollback
    $before = @(Get-ChildItem $old -Recurse -File | Get-FileHash)
    Run-Step Prepare
    Run-Step Rollback
    foreach ($file in $before) { Assert-That ((Get-FileHash $file.Path).Hash -ceq $file.Hash) 'rollback bytes' }
    Assert-That ($null -eq $memory.value) 'failed rollback'
    Check-Private
}
Test-Case occupied {
    New-Fixture occupied ''
    Write-Text "$old\Mmd.Modern.App.exe" 'foreign'
    Expect-Error { Run-Step Prepare } 'Unmanaged component'
    Assert-That ([IO.File]::ReadAllText("$old\Mmd.Modern.App.exe") -ceq 'foreign') 'foreign exe'
}
Test-Case changed {
    New-Fixture changed
    Write-Text "$old\Mmd.Modern.App.exe" 'foreign'
    Expect-Error { Run-Step Prepare } 'Previous file changed'
    Assert-That ([IO.File]::ReadAllText("$old\Mmd.Modern.App.exe") -ceq 'foreign') 'foreign exe'
}
Test-Case unregistered {
    New-Fixture unregistered
    $registration = $null
    Expect-Error { Run-Step Prepare } 'Unrecognized uninstaller'
}
Test-Case wrongCommand {
    New-Fixture wrongCommand
    $registration.UninstallString += ' /other'
    Expect-Error { Run-Step Prepare } 'Unexpected uninstall registration'
}
Test-Case plugin {
    New-Fixture plugin
    Write-Text "$old\plugins\mda.style.genshin\Mda.StylePlugin.Genshin.dll" 'different'
    Expect-Error { Run-Step Prepare } 'Previous file changed'
    Check-Private
}
Test-Case retiredStyle {
    New-Fixture retiredStyle
    $dir = "$old\plugins\mda.style.genshin"
    $proof = Get-FixtureProof $old
    Run-Step Prepare
    Assert-That (![IO.Directory]::GetFileSystemEntries($dir).Length) 'retired plugin still active'
    Run-Step Rollback
    Assert-That ((Get-FixtureProof $old) -ceq $proof) 'retired plugin rollback'
    Run-Step Prepare
    Finish-Install
    Assert-That (![IO.Directory]::Exists($dir)) 'retired plugin directory'
    $active = 'plugins/mda.style.star-rail/Mda.StylePlugin.StarRail.dll'
    Assert-That ((Get-Digest "$old\$active") -eq (Get-Digest "$package\$active")) 'missing active style'
}
foreach ($leaf in 'Mda.StylePlugin.Genshin.dll','Mda.StylePlugin.Genshin.deps.json','mda-plugin.json') {
    Test-Case "retiredGuard-$leaf" {
        New-Fixture "guard-$leaf"
        $name = "plugins/mda.style.genshin/$leaf"
        $path = Get-PayloadPath $old $name
        Write-Text $path 'modified'
        Assert-Failure { Run-Step Prepare } Changed $path
        $receipt = "$old\package-manifest.json"
        $payload = [IO.File]::ReadAllText($receipt) | ConvertFrom-Json
        $payload.files = @($payload.files | Where-Object path -ne $name)
        Write-Text $receipt ($payload | ConvertTo-Json -Depth 5)
        Assert-Failure { Run-Step Prepare } Occupied $path
        Assert-That (!$memory.value -and [IO.File]::ReadAllText($path) -ceq 'modified') 'claimed edited file'
    }
}
Test-Case trackedForeignStyle {
    foreach ($name in 'plugins/mda.style.genshin/extra.dll','plugins/mda.style.genshin/Mmd.Modern.User.dll',
        'plugins/mda.style.test/Mmd.Modern.Style.dll','plugins/other/Mda.StylePlugin.Genshin.dll') {
        New-Fixture ('foreign-' + [IO.Path]::GetFileName($name))
        Add-Notice $old $name 'private'
        $path = Get-PayloadPath $old $name
        Assert-Failure { Run-Step Prepare } Occupied $path
        Assert-That (!$memory.value -and [IO.File]::ReadAllText($path) -ceq 'private') 'claimed private file'
    }
}
Test-Case stray {
    New-Fixture stray
    Write-Text "$old\plugins\unknown\legacy.dll" 'keep'
    Expect-Error { Run-Step Prepare } 'Unmanaged component'
    Assert-That ([IO.File]::ReadAllText("$old\plugins\unknown\legacy.dll") -ceq 'keep') 'unlisted plugin'
}
Test-Case pathEscape {
    New-Fixture pathEscape
    $payload = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    $payload.files[0].path = '../data/Plugins/old.dll'
    Write-Text $manifestPath ($payload | ConvertTo-Json -Depth 4)
    Expect-Error { Run-Step Prepare } 'Invalid setup path'
    Check-Private
}
Test-Case partial {
    New-Fixture partial
    Run-Step Prepare
    Write-Text "$to\Mda.App.exe" 'Mda.App.exe-2.0.0'
    Expect-Error { Run-Step Verify } 'Incomplete install'
    Expect-Error { Run-Step Commit } 'Incomplete install'
    Expect-Error { Run-Step Rollback } 'Partial output retained'
    Run-Step Prepare
    Finish-Install
}
Test-Case retryConflict {
    New-Fixture retryConflict
    Run-Step Prepare
    Write-Text "$to\Mda.App.exe" 'other'
    Expect-Error { Run-Step Prepare } 'Occupied target'
    Assert-That ([IO.File]::ReadAllText("$to\Mda.App.exe") -ceq 'other') 'changed target'
    $selection = 'no'
    Expect-Error { Run-Step Prepare } 'Retry with'
}
Test-Case interruptedMove {
    New-Fixture interruptedMove
    $state = New-Transfer $registration $to (Read-Payload $manifestPath '2.0.0' $true $true) $selection
    $memory.value = $state | ConvertTo-Json -Depth 5 -Compress
    $moves = @(Get-Moves $state)
    foreach ($move in $moves) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($move.backup))
        [IO.File]::Move($move.path, $move.backup)
        Assert-Destination ($memory.value | ConvertFrom-Json) (Read-Payload $manifestPath '2.0.0' $true $true) $true $false
    }
    Run-Step Prepare
    Finish-Install
}
Test-Case lockedFile {
    New-Fixture lockedFile
    $locked = [IO.File]::Open("$old\runtime.dll", 'Open', 'Read', 'Read')
    try {
        try { Run-Step Prepare; throw 'Moved an in-use file' }
        catch [IO.IOException] { Assert-That ($null -ne $memory.value) 'missing journal' }
        Assert-That (![IO.File]::Exists("$old\Mmd.Modern.App.exe")) 'failure did not interrupt staging'
    } finally { $locked.Dispose() }
    Run-Step Rollback
    Assert-That ([IO.File]::ReadAllText("$old\Mmd.Modern.App.exe") -ceq 'Mmd.Modern.App.exe-1.0.0') 'rollback entry'
    Run-Step Prepare
    Finish-Install
}
Test-Case rollbackCollision {
    New-Fixture rollbackCollision
    Run-Step Prepare
    Write-Text "$old\Mmd.Modern.App.exe" 'changed'
    Expect-Error { Run-Step Rollback } 'Occupied rollback path'
    Assert-That ([IO.File]::ReadAllText("$old\Mmd.Modern.App.exe") -ceq 'changed') 'rollback overwrite'
    Assert-That (![IO.File]::Exists("$old\Mmd.Modern.App.dll")) 'partial restore'
}
Test-Case editedBackup {
    New-Fixture editedBackup
    Run-Step Prepare
    $moves = @(Get-Moves ($memory.value | ConvertFrom-Json))
    Write-Text $moves[0].backup 'other'
    Expect-Error { Run-Step Prepare } 'Backup changed'
    Assert-That ([IO.File]::ReadAllText($moves[0].backup) -ceq 'other') 'changed backup'
}
Test-Case mismatchedPackage {
    New-Fixture mismatchedPackage
    Run-Step Prepare
    Write-Text $manifestPath ([IO.File]::ReadAllText($manifestPath) + ' ')
    Expect-Error { Run-Step Prepare } 'Retry with'
}
Test-Case overlap {
    New-Fixture overlap
    $to = "$old\new"
    Expect-Error { Run-Step Prepare } 'Overlapping installations'
}
Test-Case strayClassic {
    New-Fixture strayClassic -Modern
    Write-Text "$old\tools\classic\unrelated.dll" 'keep'
    Expect-Error { Run-Step Prepare } 'Unmanaged component'
    Assert-That ([IO.File]::ReadAllText("$old\tools\classic\unrelated.dll") -ceq 'keep') 'foreign classic file'
}
Test-Case unexpectedOldEntry {
    New-Fixture unexpectedOldEntry 'Mda' -Move
    Write-Text "$old\Mmd.Modern.App.exe" 'other'
    Expect-Error { Run-Step Prepare } 'Unmanaged component'
    Assert-That ([IO.File]::ReadAllText("$old\Mmd.Modern.App.exe") -ceq 'other') 'old entry collision'
}
Test-Case entryProof {
    New-Fixture entryProof -Move
    $first = Invoke-Transfer $memory $registration Prepare $to $selection $manifestPath '2.0.0'
    Assert-That ($first.Entry -ceq "$old\Mmd.Modern.App.exe" -and !$first.Resume) 'previous identity'
    $retry = Invoke-Transfer $memory $null Prepare $to $selection $manifestPath '2.0.0'
    Assert-That ($retry.Entry -ceq $first.Entry -and $retry.Resume) 'lost recovery identity'
    Finish-Install
}
function Check-ClassicConflict([string]$Step, [string]$Path) {
    $receipt = $memory.value
    $backups = if ($receipt) { Get-Moves ($receipt | ConvertFrom-Json) }
    $bytes = [IO.File]::ReadAllText($Path)
    Expect-Error { Run-Step $Step } ('^Misplaced Classic managed file: ' + [regex]::Escape($Path) + '$')
    Assert-That ($memory.value -ceq $receipt) "receipt changed during $Step"
    Assert-That ([IO.File]::ReadAllText($Path) -ceq $bytes) "conflict changed during $Step"
    if ($receipt) {
        foreach ($item in $backups) {
            Assert-That ((Get-FileHash -LiteralPath $item.backup).Hash -eq $item.hash) "missing backup during $Step"
        }
    } else {
        Assert-That ([IO.File]::ReadAllText("$old\Mmd.Modern.App.exe") -ceq 'Mmd.Modern.App.exe-1.0.0') 'lost old entry'
    }
    Check-Private
}

$caseId = 0
foreach ($move in $false,$true) {
    foreach ($managedName in $classicHostFiles) {
        foreach ($dir in '', 'runtimes/win-x64/native/') {
            $case = "classic-$move-" + $dir.Replace('/','-') + $managedName
            $caseId++
            Test-Case $case {
                New-Fixture "c$caseId" -Move:$move
                $path = [IO.Path]::GetFullPath("$to\$dir$managedName")
                $identical = [IO.File]::ReadAllText("$package\classic-host\$managedName")
                Write-Text "$path.notes" 'keep'
                Write-Text $path $identical
                Check-ClassicConflict Prepare $path
                # Only the fixture owner clears the conflict, never the transfer.
                [IO.File]::Move($path, "$path.before")
                Run-Step Prepare
                Finish-Install -StageOnly
                Write-Text $path 'after prepare'
                Check-ClassicConflict Verify $path
                [IO.File]::Move($path, "$path.verify")
                Run-Step Verify
                Write-Text $path 'after verify'
                Check-ClassicConflict Commit $path
                Check-ClassicConflict Prepare $path
                [IO.File]::Move($path, "$path.commit")
                Run-Step Prepare
                Finish-Install
                Assert-That ([IO.File]::ReadAllText("$path.notes") -ceq 'keep') 'changed neighbor'
            }
        }
    }
}

Test-Case trackedClassic {
    New-Fixture trackedClassic
    $source = "$old\package-manifest.json"
    $manifest = [IO.File]::ReadAllText($source) | ConvertFrom-Json
    foreach ($name in $classicHostFiles) {
        foreach ($relative in $name, "runtimes/win-x64/native/$name") {
            Write-Text "$old\$relative" 'old managed'
            $manifest.files += @{ path = $relative; sha256 = (Get-FileHash -LiteralPath "$old\$relative").Hash }
        }
    }
    Write-Text $source ($manifest | ConvertTo-Json -Depth 4)
    Write-Text "$old\release-acceptance.json" ('{"mode":"ci-prerelease","status":"passed","payload":{"fileCount":' + $manifest.files.Count + '}}')
    # Interrupt before the first move. A journal alone cannot establish
    # ownership if one of the pending files has since been replaced.
    $state = New-Transfer $registration $to (Read-Payload $manifestPath '2.0.0' $true $true) $selection
    $memory.value = $state | ConvertTo-Json -Depth 5 -Compress
    $changed = "$old\runtimes\win-x64\native\$($classicHostFiles[0])"
    Write-Text $changed 'replacement'
    Expect-Error { Run-Step Prepare } ([regex]::Escape($changed))
    Assert-That ([IO.File]::ReadAllText($changed) -ceq 'replacement') 'changed pending file'
    Assert-That (![IO.Directory]::Exists("$old\$($state.folder)")) 'moved before validating pending files'
    Write-Text $changed 'old managed'
    Run-Step Prepare
    foreach ($name in $classicHostFiles) {
        foreach ($relative in $name, "runtimes/win-x64/native/$name") {
            Assert-That (![IO.File]::Exists("$old\$relative")) "tracked file not moved: $relative"
        }
    }
    $again = "$old\$($classicHostFiles[0])"
    Write-Text $again 'old managed'
    Check-ClassicConflict Prepare $again
    [IO.File]::Move($again, "$again.notes")
    Run-Step Prepare
    Finish-Install
}

Test-Case misplacedInPackage {
    New-Fixture misplacedInPackage
    $manifest = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    $relative = $classicHostFiles[0]
    $manifest.files += @{ path = $relative; sha256 = (Get-FileHash "$package\classic-host\$relative").Hash }
    Write-Text $manifestPath ($manifest | ConvertTo-Json -Depth 4)
    Expect-Error { Run-Step Prepare } ([regex]::Escape("$to\$relative"))
    Assert-That (!$memory.value -and [IO.File]::Exists("$old\Mmd.Modern.App.exe")) 'prepared a malformed package'
}

Test-Case packaging {
    foreach ($name in 'Mmd.Modern.App.exe','Mmd.Modern.Style.dll','Mmd.Modern.D3D9.Compatibility.dll',
        'Mmd.Modern.ViewOutput.D3D9.Compatibility.deps.json','Mmd.Modern.Plugins.Contracts.dll') {
        Assert-That (Test-ExcludedEditorBinary $name) $name
    }
    foreach ($name in 'Mda.App.exe','Yukiori.Plugins.Contracts.dll','Mda.D3D9.Compatibility.dll') {
        Assert-That (!(Test-ExcludedEditorBinary $name)) $name
    }
}

function New-DirectoryJunction([string]$LinkPath, [string]$TargetPath) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($LinkPath))
    # Use New-Item -ItemType Junction directly so creation is non-elevated and immune to PS 7.3+ native quoting changes.
    New-Item -ItemType Junction -Path $LinkPath -Target $TargetPath | Out-Null
    $attrs = [IO.File]::GetAttributes($LinkPath)
    Assert-That (($attrs -band [IO.FileAttributes]::ReparsePoint) -ne 0) "Expected ReparsePoint on $LinkPath"
}

function Remove-DirectoryJunction([string]$LinkPath) {
    if (![IO.Directory]::Exists($LinkPath)) {
        return
    }
    $attrs = [IO.File]::GetAttributes($LinkPath)
    Assert-That (($attrs -band [IO.FileAttributes]::ReparsePoint) -ne 0) "Refusing to remove non-reparse directory: $LinkPath"
    [IO.Directory]::Delete($LinkPath, $false)
    Assert-That (![IO.Directory]::Exists($LinkPath)) "Failed to remove directory junction: $LinkPath"
}

Test-Case reparseTarget {
    New-Fixture reparseTarget '' -Move
    $outside = Join-Path (Split-Path -Parent $old) 'outside-target'
    Write-Text "$outside\secret.txt" 'do-not-touch'
    New-DirectoryJunction $to $outside
    try {
        Expect-Error { Run-Step Prepare } 'Redirected path'
        Assert-That ([IO.File]::ReadAllText("$outside\secret.txt") -ceq 'do-not-touch') 'modified external target'
        Check-Private
    } finally {
        Remove-DirectoryJunction $to
    }
}

Test-Case reparseSource {
    New-Fixture reparseSource 'Mda' -Move
    $root = Split-Path -Parent $old
    $linkOld = "$root\old-junction"
    New-DirectoryJunction $linkOld $old
    try {
        $registration.InstallLocation = "$linkOld\"
        $registration.UninstallString = '"' + $linkOld + '\unins000.exe"'
        Expect-Error { Run-Step Prepare } 'Redirected path'
        Assert-That ([IO.File]::ReadAllText("$old\Mda.App.exe") -ceq 'Mda.App.exe-1.0.0') 'source altered'
        Check-Private
    } finally {
        Remove-DirectoryJunction $linkOld
    }
}

Test-Case reparseNestedPlugin {
    New-Fixture reparseNestedPlugin 'Mda'
    $outside = Join-Path (Split-Path -Parent $old) 'outside-plugin'
    Write-Text "$outside\keep.dll" 'external-plugin'
    $linkPlugin = "$old\plugins\redirected"
    New-DirectoryJunction $linkPlugin $outside
    try {
        Expect-Error { Run-Step Prepare } 'Redirected path'
        Assert-That ([IO.File]::ReadAllText("$outside\keep.dll") -ceq 'external-plugin') 'external plugin altered'
        Check-Private
    } finally {
        Remove-DirectoryJunction $linkPlugin
    }
}

Test-Case pathBoundaries {
    foreach ($entry in @(
        @{ path = 'con'; pattern = 'Invalid relative path' },
        @{ path = 'nul.txt'; pattern = 'Invalid relative path' },
        @{ path = 'plugins//double.dll'; pattern = 'Invalid relative path' },
        @{ path = 'plugins\backslash.dll'; pattern = 'Invalid relative path' },
        @{ path = 'trailing/'; pattern = 'Invalid relative path' },
        @{ path = '/leading.dll'; pattern = 'Invalid relative path' },
        @{ path = '\\server\share\file.dll'; pattern = 'Invalid relative path' },
        @{ path = 'X:/drive.dll'; pattern = 'Invalid setup path' },
        @{ path = 'plugins/trailing '; pattern = 'Invalid setup path' },
        @{ path = 'plugins/trailing.'; pattern = 'Invalid setup path' }
    )) {
        $caseName = 'pb-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
        New-Fixture $caseName ''
        $payload = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
        $payload.files[0].path = $entry.path
        Write-Text $manifestPath ($payload | ConvertTo-Json -Depth 4)
        Expect-Error { Run-Step Prepare } $entry.pattern
        Assert-That ($null -eq $memory.value) "pending state leaked for $($entry.path)"
        Check-Private
    }
    foreach ($forbidden in 'Mmd.Modern.App.exe', 'project.pma', 'scene.pmc') {
        $caseName = 'pf-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
        New-Fixture $caseName ''
        $payload = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
        $payload.files += @{ path = $forbidden; sha256 = (Get-Digest "$package\runtime.dll").ToLowerInvariant() }
        Write-Text $manifestPath ($payload | ConvertTo-Json -Depth 4)
        $pattern = if ($forbidden -like 'Mmd.Modern.*') { 'Retired binary in package' } else { 'Invalid file identity' }
        Expect-Error { Run-Step Prepare } $pattern
        Assert-That ($null -eq $memory.value) "pending state leaked for $forbidden"
        Check-Private
    }
}

Test-Case portableUpgradeRollbackAndUninstall {
    New-Fixture portableLifecycle ''
    # 1. Fresh install of 2.0.0 via installer/transfer.ps1
    Run-Step Prepare
    Finish-Install
    Write-Text "$to\unins000.exe" 'portable uninstaller'
    Write-Text "$to\unins000.dat" 'portable log'
    $registration = [pscustomobject]@{
        InstallLocation = "$to\"; DisplayVersion = '2.0.0'; UninstallString = '"' + $to + '\unins000.exe"'
    }

    # Capture complete recursive SHA-256 baseline of every file in $to before v3 upgrade Prepare.
    $beforeRollback = @{}
    foreach ($file in (Get-ChildItem -LiteralPath $to -Recurse -File)) {
        $beforeRollback[$file.FullName] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    Assert-That ($beforeRollback.Count -gt 0) 'empty v2 baseline before upgrade prepare'

    # 2. Prepare upgrade to 3.0.0, simulate failure before staging new files, and verify full byte-exact rollback to 2.0.0
    $packageV3 = (Split-Path -Parent $package) + '\incoming-v3'
    Write-Sample $packageV3 'Mda' '3.0.0'
    $manifestV3 = "$packageV3\package-manifest.json"
    Invoke-Transfer $memory $registration Prepare $to $selection $manifestV3 '3.0.0' | Out-Null
    Assert-That (![IO.File]::Exists("$to\Mda.App.exe")) 'v2 entry should be moved to backup during prepare'
    Invoke-Transfer $memory $registration Rollback $to $selection $manifestV3 '3.0.0' | Out-Null
    Assert-That ($null -eq $memory.value) 'pending state not cleared after rollback'
    Assert-That (@(Get-ChildItem -LiteralPath $to -Force -Filter '.mda-backup-*').Count -eq 0) 'backup residue after rollback'
    $afterRollback = @(Get-ChildItem -LiteralPath $to -Recurse -File)
    Assert-That ($afterRollback.Count -eq $beforeRollback.Count) "rollback file count mismatch: expected $($beforeRollback.Count), got $($afterRollback.Count)"
    foreach ($entry in $beforeRollback.GetEnumerator()) {
        Assert-That ([IO.File]::Exists($entry.Key)) "missing restored file after rollback: $($entry.Key)"
        Assert-That ((Get-FileHash -LiteralPath $entry.Key).Hash -ceq $entry.Value) "rollback byte mismatch: $($entry.Key)"
    }
    Check-Private

    # 3. Manifest-tracked cleanup boundary check: portable builds have no standalone uninstaller script in installer/
    # (registered uninstall is executed by Inno Setup), so this step verifies that Read-Payload/Get-PayloadPath
    # enumerates every tracked payload file for clean removal while keeping private user projects/data untouched.
    $tracked = Read-Payload "$to\package-manifest.json" '2.0.0' $false ($selection -eq 'yes')
    Assert-That ($tracked.Count -gt 0) 'empty tracked payload'
    foreach ($rel in $tracked.Keys) {
        $path = Get-PayloadPath $to $rel
        if ([IO.File]::Exists($path)) { [IO.File]::Delete($path) }
    }
    [IO.File]::Delete("$to\unins000.exe")
    [IO.File]::Delete("$to\unins000.dat")
    foreach ($rel in $tracked.Keys) {
        $path = Get-PayloadPath $to $rel
        Assert-That (![IO.File]::Exists($path)) "tracked payload left after uninstall: $rel"
    }
    Assert-That (![IO.File]::Exists("$to\unins000.exe")) 'unins000.exe left after uninstall'
    Assert-That (![IO.File]::Exists("$to\unins000.dat")) 'unins000.dat left after uninstall'
    Check-Private
}
