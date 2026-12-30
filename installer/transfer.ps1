#Requires -Version 5.1
# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Extracted by Setup only. Never import, load or run anything from either installation.
param(
    [ValidateSet('Prepare','Verify','Commit','Rollback')][string]$Phase,
    [string]$Destination,
    [string]$ClassicSelection,
    [string]$PackageVersion,
    [int]$Attempt,
    [string]$FreshFrom
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Setup extracts the same component reader and table used for staging.
$componentReader = if ($Phase) { 'installer-components.ps1' } else { '../scripts/installer-components.ps1' }
. (Join-Path $PSScriptRoot $componentReader) -InstallerComponentManifest (Join-Path $PSScriptRoot 'components.ini')

function Assert-LocalPath([string]$Path) {
    if ($Path -notmatch '^[a-z]:\\[^\\]' -or $Path.Substring(3) -match '[:*?"<>|/\x00-\x1f]|[. ](\\|$)|\\\\' -or
        [IO.Path]::GetFullPath($Path) -ne $Path) { Stop-Transfer 'Unsafe' $Path "Invalid setup path: $Path" }
    $volume = [IO.Path]::GetPathRoot($Path)
    for ($item = $Path; $item; $item = [IO.Path]::GetDirectoryName($item)) {
        try {
            # Missing destination and backup components are normal. Ask for fresh metadata
            # without throwing per miss. Call the getter directly so access errors propagate.
            if ($item -eq $volume) { $attributes = [IO.File]::GetAttributes($item) }
            else {
                $attributes = [IO.FileInfo]::new($item).get_Attributes()
                if ([int]$attributes -eq -1) { continue }
            }
        }
        catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException], [IO.DriveNotFoundException] {
            if ($item -eq $volume) { Stop-Transfer 'Drive' $Path "Drive unavailable: $item" }
            continue
        }
        catch { $_.Exception.GetBaseException().Data['Path'] = $item; throw }
        if ($attributes -band [IO.FileAttributes]::ReparsePoint) { Stop-Transfer 'Unsafe' $item "Redirected path: $item" }
        if ($item -ne $Path -and !($attributes -band [IO.FileAttributes]::Directory)) { Stop-Transfer 'Occupied' $item "Not a directory: $item" }
    }
}

function Get-PayloadPath([string]$Root, [string]$Name) {
    if ($Name -notmatch '^[^/\\]' -or $Name -match '\\|//|/$|(^|/)(con|prn|aux|nul|com\d|lpt\d)(\.|/|$)') {
        throw "Invalid relative path: $Name"
    }
    $path = $Root + '\' + $Name.Replace('/', '\')
    Assert-LocalPath $path
    if ([IO.Directory]::Exists($path)) { Stop-Transfer 'Occupied' $path "File expected: $path" }
    return $path
}

function Get-Digest([string]$Path) {
    # Setup can inherit a module path where Windows PowerShell cannot find Get-FileHash.
    try { $stream = [IO.File]::OpenRead($Path) }
    catch { $_.Exception.GetBaseException().Data['Path'] = $Path; throw }
    try {
        $sha256 = [Security.Cryptography.SHA256]::Create()
        try {
            return [BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '')
        } finally { $sha256.Dispose() }
    } finally { $stream.Dispose() }
}

# Both PowerShell versions report malformed JSON as ArgumentException.
# Only an unfinished object is eligible. Reject recognizable foreign headers
# even when cut short. Never recover file names or hashes from the fragment.
function Test-InterruptedReceipt([string]$Text, [string]$Version) {
    if ($Text -notmatch '^\s*\{\s*("|$)') { return $false }
    $tokens = $Text -replace '"(?:[^"\\]|\\.)*(?:"|$)', ''
    if ([regex]::Matches($tokens, '\{').Count -le [regex]::Matches($tokens, '\}').Count) { return $false }
    $expected = @{ product = '"MDA"'; schemaVersion = '1'; runtime = '"win-x64"'; version = '"' + $Version + '"'; selfContained = 'true' }
    foreach ($field in $expected.Keys) {
        foreach ($match in [regex]::Matches($Text, '(?i)"' + $field + '"\s*:\s*("[^"]*"|[^"\s,}\]]+)(?=\s*(?:[,}\]]|$))')) {
            if ($match.Groups[1].Value -cne $expected[$field]) { return $false }
        }
    }
    return $true
}

function Read-Receipt([string]$Manifest, [string]$Version, [bool]$Repair) {
    $text = [IO.File]::ReadAllText($Manifest)
    if ($Repair -and [string]::IsNullOrWhiteSpace($text)) { return $null }
    try { $data = ConvertFrom-Json -InputObject $text }
    catch [ArgumentException] {
        if ($Repair -and (Test-InterruptedReceipt $text $Version)) { return $null }
        throw
    }
    if (!$data -or $data.schemaVersion -ne 1 -or $data.product -cne 'MDA' -or $data.runtime -ne 'win-x64' -or
        !$data.version -or ($Version -and $data.version -ne $Version) -or !$data.selfContained) { throw 'Invalid package identity' }
    return $data
}

function Read-Payload([string]$Manifest, [string]$Version, [bool]$Incoming, [bool]$WithClassic, [switch]$Partial) {
    if (!$Version) { throw 'Invalid package identity' }
    $data = Read-Receipt $Manifest $Version ($Partial -and !$Incoming)
    if ($null -eq $data) { return @{} }
    $files = @{}
    foreach ($file in $data.files) {
        $name = $file.path
        if ($name -isnot [string] -or $file.sha256 -isnot [string] -or $file.sha256 -notmatch '^[a-f0-9]{64}$' -or
            $name -match '^\.mda-(backup|preserved)-|(^|/)(unins\d+\.(exe|dat|msg)|package-manifest\.json)$|\.(pma|pmc|pmx|pmd|pmm|vmd|vpd|lnk)$') {
            throw "Invalid file identity: $name"
        }
        if ($Incoming -and $name -match '(^|/)Mmd\.Modern\..*\.(exe|dll|deps\.json|runtimeconfig\.json)$') {
            throw "Retired binary in package: $name"
        }
        if ($Incoming -and !$WithClassic -and $name -match '^(classic-host|tools/classic)/') { continue }
        $files.Add($name, $file.sha256)
    }
    $prefix = if ($files.ContainsKey('Mmd.Modern.App.exe')) { 'Mmd.Modern.App' } else { 'Mda.App' }
    foreach ($suffix in '.exe','.dll','.deps.json','.runtimeconfig.json') {
        if ((!$Partial -and !$files.ContainsKey($prefix + $suffix)) -or
            ($prefix -eq 'Mmd.Modern.App' -and $files.ContainsKey('Mda.App' + $suffix))) { throw 'Ambiguous editor payload' }
    }
    $files.Add('package-manifest.json', (Get-Digest $Manifest))
    return $files
}

# Both values are published by Inno. Never infer ownership from the chosen
# destination, a matching file, an unregistered manifest or a shortcut.
function Get-RegisteredRoot($Registration) {
    $install = $Registration.PSObject.Properties['InstallLocation']
    $appPath = $Registration.PSObject.Properties['AppPath']
    foreach ($field in $install, $appPath) {
        if ($field -and $null -ne $field.Value -and $field.Value -isnot [string]) {
            Stop-Transfer 'Registration' $field.Name 'Invalid installation directory value'
        }
    }
    $location = if ($install) { ([string]$install.Value).TrimEnd('\') } else { '' }
    $registered = if ($appPath) { ([string]$appPath.Value).TrimEnd('\') } else { '' }
    if (!$install -or $null -eq $install.Value -or $install.Value -ceq '') { $location = $registered }
    if (!$location -or ($registered -and $registered -ne $location)) {
        Stop-Transfer 'Registration' "$location / $registered" 'Inconsistent installation registration'
    }
    Assert-LocalPath $location
    return $location
}

function Stop-Transfer([string]$Kind, [string]$Item, [string]$Reason) {
    $failure = [InvalidOperationException]::new($Reason)
    $failure.Data['Kind'] = $Kind
    $failure.Data['Item'] = $Item
    throw $failure
}

# Return one bounded-format record per phase. Keep the native diagnostic in
# the log, but classify sharing violations by error code, not translated text.
function Get-TransferFailure([Exception]$Failure, [string]$Target) {
    $cause = $Failure.GetBaseException()
    $kind = 'Transfer'
    $item = $Target
    if ($Failure.Data['Kind']) {
        $kind = $Failure.Data['Kind']
        $item = $Failure.Data['Item']
    } elseif ($cause -is [UnauthorizedAccessException] -or $cause -is [Security.SecurityException]) {
        $kind = 'Denied'
    } elseif ($cause -is [IO.DriveNotFoundException] -or
        ($cause -is [IO.IOException] -and ($cause.HResult -band 65535) -in 15,21,55,1167)) {
        $kind = 'Drive'
    } elseif ($cause -is [IO.IOException] -and ($cause.HResult -band 65535) -in 32,33) {
        $kind = 'Busy'
    } elseif ($cause -is [IO.FileNotFoundException] -or $cause -is [IO.DirectoryNotFoundException]) {
        $kind = 'Missing'
    }
    if ($cause.Data['Path']) { $item = $cause.Data['Path'] }
    return @($kind, ($item -replace '[\r\n]', ' '), ($Failure.Message -replace '[\r\n]', ' '))
}

function Get-UninstallerName($Registration, [string]$root) {
    # Bind the Inno metadata to the registered path. Never execute UninstallString.
    if ($Registration.UninstallString -isnot [string] -or
        $Registration.UninstallString -notmatch ('^"' + [regex]::Escape($root) + '\\(unins\d{3})\.exe"$')) {
        Stop-Transfer 'Registration' $root 'Unexpected uninstall registration'
    }
    return $Matches[1]
}

# Never turn an access error, an offline device or a redirected folder into
# evidence of absence. Check the first missing component against its parent.
function Test-SetupDirectory([string]$Path) {
    Assert-LocalPath $Path
    $volume = [IO.Path]::GetPathRoot($Path)
    $drive = [IO.DriveInfo]::new($volume)
    if (!$drive.IsReady -or $drive.DriveType -notin 'Fixed','Removable') {
        Stop-Transfer 'Drive' $Path "Unavailable local volume: $volume"
    }
    $parent = $volume
    foreach ($part in $Path.Substring($volume.Length).Split('\')) {
        $child = [IO.Path]::Combine($parent, $part)
        try { $attributes = [IO.File]::GetAttributes($child) }
        catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {
            try { $found = [IO.Directory]::GetFileSystemEntries($parent, $part) }
            catch { $_.Exception.GetBaseException().Data['Path'] = $parent; throw }
            if ($found.Length) { Stop-Transfer 'Unsafe' $child 'Path changed during setup' }
            return $false
        }
        catch { $_.Exception.GetBaseException().Data['Path'] = $child; throw }
        if (($attributes -band [IO.FileAttributes]::ReparsePoint) -or
            !($attributes -band [IO.FileAttributes]::Directory)) {
            Stop-Transfer 'Unsafe' $child 'Expected a local directory'
        }
        $parent = $child
    }
    return $true
}

function Assert-MissingSource($Registration, [string]$root) {
    [void](Get-UninstallerName $Registration $root)
    if ($Registration.DisplayVersion -isnot [string] -or [string]::IsNullOrWhiteSpace($Registration.DisplayVersion) -or
        (Test-SetupDirectory $root)) {
        Stop-Transfer 'Registration' $root 'Cannot confirm missing installation'
    }
}

function Get-OldPayload($Registration, [string]$root) {
    $manifest = Get-PayloadPath $root 'package-manifest.json'
    try { $files = Read-Payload $manifest $Registration.DisplayVersion $false $false }
    catch [IO.DirectoryNotFoundException] {
        Assert-MissingSource $Registration $root
        Stop-Transfer 'PreviousFolder' $root "Missing registered installation: $root"
    }
    catch [IO.FileNotFoundException] { Stop-Transfer 'PreviousManifest' $manifest "Missing previous manifest: $manifest" }
    catch { $_.Exception.GetBaseException().Data['Path'] = $manifest; throw }
    # Earlier CI wrote acceptance after enumerating the manifest.
    if (!$files.ContainsKey('release-acceptance.json')) {
        $acceptance = Get-PayloadPath $root 'release-acceptance.json'
        try { $evidence = [IO.File]::ReadAllText($acceptance) | ConvertFrom-Json }
        catch { $_.Exception.GetBaseException().Data['Path'] = $acceptance; throw }
        if ($evidence.mode -ne 'ci-prerelease' -or $evidence.status -ne 'passed' -or
            $evidence.payload.fileCount -ne ($files.Count - 1)) { Stop-Transfer 'Registration' $acceptance 'Unknown acceptance receipt' }
        $files.Add('release-acceptance.json', (Get-Digest $acceptance))
    }
    $baseName = Get-UninstallerName $Registration $root
    foreach ($suffix in '.exe','.dat','.msg') {
        $path = Get-PayloadPath $root ($baseName + $suffix)
        if ($suffix -eq '.msg' -and ![IO.File]::Exists($path)) { continue }
        $files.Add($baseName + $suffix, (Get-Digest $path))
    }
    $old = [Collections.Generic.List[object]]::new()
    foreach ($name in ($files.Keys | Sort-Object)) {
        $path = Get-PayloadPath $root $name
        if (![IO.File]::Exists($path) -and $name -match '^(classic-host|tools/classic)/') { continue }
        if ((Get-Digest $path) -ne $files[$name]) { Stop-Transfer 'Changed' $path "Previous file changed: $name" }
        $old.Add([pscustomobject]@{ name = $name; hash = $files[$name] })
    }
    foreach ($entry in 'Mmd.Modern.App.exe','Mda.App.exe') {
        if (!$files.ContainsKey($entry) -and [IO.File]::Exists((Get-PayloadPath $root $entry))) {
            Stop-Transfer 'Registration' (Get-PayloadPath $root $entry) "Unmanaged component: $entry"
        }
    }
    return $old
}

# Only migrate from a different root when the complete original can be
# verified. In place, the new package determines the write set. A partial
# old receipt can identify retired binaries, never arbitrary files to delete.
function Get-RepairPayload($Registration, [string]$Root, $Incoming) {
    $known = @{}
    $retire = @{}
    if ($Registration) {
        $base = Get-UninstallerName $Registration $Root
        $manifest = Get-PayloadPath $Root 'package-manifest.json'
        if ([IO.File]::Exists($manifest)) {
            try { $known = Read-Payload $manifest $Registration.DisplayVersion $false $false -Partial }
            catch { $_.Exception.GetBaseException().Data['Path'] = $manifest; throw }
        }
        $hasUninstaller = [IO.File]::Exists((Get-PayloadPath $Root ($base + '.exe'))) -or
            [IO.File]::Exists((Get-PayloadPath $Root ($base + '.dat')))
        foreach ($suffix in '.exe','.dat','.msg') {
            if (!$hasUninstaller) { break }
            $name = $base + $suffix
            $path = Get-PayloadPath $Root $name
            if ($suffix -eq '.msg' -and ![IO.File]::Exists($path)) { continue }
            if (![IO.File]::Exists($path)) { Stop-Transfer 'Registration' $path 'Incomplete previous uninstaller' }
            $known.Add($name, (Get-Digest $path))
            $retire[$name] = $true
        }
        foreach ($name in $known.Keys) {
            if ($name -match '^(classic-host/|tools/classic/|Mmd\.Modern\..+\.(exe|dll|deps\.json|runtimeconfig\.json)$)') {
                $retire[$name] = $true
            }
        }
        # The retired bundled style shipped exactly these three files.
        # Neither a plugin directory nor an assembly prefix proves ownership.
        foreach ($leaf in 'Mda.StylePlugin.Genshin.dll','Mda.StylePlugin.Genshin.deps.json','mda-plugin.json') {
            $name = 'plugins/mda.style.genshin/' + $leaf
            if ($known.ContainsKey($name)) { $retire[$name] = $true }
        }
        foreach ($file in $classicHostFiles) {
            foreach ($name in $file, "runtimes/win-x64/native/$file") {
                if ($known.ContainsKey($name)) { $retire[$name] = $true }
            }
        }
    }
    foreach ($name in (@($Incoming.Keys) + @($retire.Keys) | Sort-Object -Unique)) {
        $path = Get-PayloadPath $Root $name
        if (![IO.File]::Exists($path)) { continue }
        if (!$Registration -and $name -eq 'package-manifest.json') {
            # A destination receipt without a matching registration confers
            # no ownership. In particular, never repair an unreadable one.
            try { [void](Read-Receipt $path '' $false) }
            catch [ArgumentException] { Stop-Transfer 'Occupied' $path 'Invalid unregistered receipt' }
            catch { $_.Exception.GetBaseException().Data['Path'] = $path; throw }
        }
        $digest = Get-Digest $path
        $keep = !$known.ContainsKey($name) -or $known[$name] -ne $digest
        if ($keep -and !$Incoming.ContainsKey($name)) {
            Stop-Transfer 'Changed' $path "Previous file changed: $name"
        }
        [pscustomobject]@{ name = $name; hash = $digest; keep = $keep }
    }
}

function New-Transfer($Registration, [string]$Target, $Incoming, [string]$Selection, [string]$ConfirmedMissing) {
    $exists = Test-SetupDirectory $Target
    $root = ''
    $entry = ''
    $files = @()
    if ($Registration) {
        $root = Get-RegisteredRoot $Registration
        if ($root -ne $Target -and (($root + '\').StartsWith($Target + '\', [StringComparison]::OrdinalIgnoreCase) -or
            ($Target + '\').StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase))) {
            Stop-Transfer 'Overlap' "$root / $Target" 'Overlapping installations'
        }
        if ($Registration.DisplayVersion -isnot [string] -or [string]::IsNullOrWhiteSpace($Registration.DisplayVersion)) {
            Stop-Transfer 'Registration' $root 'Missing installation version'
        }
        [void](Get-UninstallerName $Registration $root)
    }
    if ($ConfirmedMissing) {
        if ($root -ne $ConfirmedMissing) { Stop-Transfer 'Registration' $ConfirmedMissing 'Registration changed' }
        if ($root -ne $Target) { Assert-MissingSource $Registration $root }
        if ($exists -and [IO.Directory]::GetFileSystemEntries($Target).Length) {
            Stop-Transfer 'Occupied' $Target 'Fresh installation needs an empty folder'
        }
    }
    if ($root -and $root -ne $Target) {
        if ($ConfirmedMissing) { $root = '' }
        else {
            $files = @(Get-OldPayload $Registration $root)
            foreach ($file in $files) {
                if ($file.name -in 'Mda.App.exe','Mmd.Modern.App.exe') { $entry = $root + '\' + $file.name }
            }
            if ($exists) {
                $files += @(foreach ($item in Get-RepairPayload $null $Target $Incoming) {
                    $item | Add-Member NoteProperty destination $true -PassThru
                })
            }
        }
    } elseif ($Registration -and (!$exists -or ![IO.Directory]::GetFileSystemEntries($Target).Length)) {
        # Same registered path on a ready drive. No source files to retire.
        $entry = $Target + '\Mda.App.exe'
        $root = ''
    } elseif ($exists) {
        $files = @(Get-RepairPayload $Registration $Target $Incoming)
        if ($files.Count) { $root = $Target }
        if ($Registration) {
            $entry = $Target + '\Mda.App.exe'
            if ([IO.File]::Exists((Get-PayloadPath $Target 'Mmd.Modern.App.exe'))) { $entry = $Target + '\Mmd.Modern.App.exe' }
        }
    }
    if ($exists) {
        foreach ($path in [IO.Directory]::EnumerateFileSystemEntries($Target)) {
            $name = [IO.Path]::GetFileName($path)
            if ($name -match '^\.mda-backup-') { Stop-Transfer 'Recovery' $path 'Unresolved backup' }
            if ($name -match '^unins\d+\.(exe|dat|msg)$' -and
                (!$Registration -or $root -ne $Target -or $name -notin @($files | ForEach-Object { $_.name }))) {
                Stop-Transfer 'Occupied' $path 'Unrecognized uninstaller'
            }
        }
    }
    return [pscustomobject]@{
        source = $root; target = $Target; package = $Incoming['package-manifest.json']; selection = $Selection
        folder = '.mda-backup-' + [guid]::NewGuid().ToString('N')
        files = $files; committed = $false; entry = $entry
    }
}

function Get-Moves($State) {
    if ($State.source) { Assert-LocalPath $State.source }
    if (!$State.source -and $State.files.Count) { throw 'Missing previous installation' }
    if ($State.folder -notmatch '^\.mda-backup-[a-f0-9]{32}$') { throw 'Unknown backup' }
    $i = 0
    foreach ($file in $State.files) {
        $origin = if ($file.PSObject.Properties['destination']) { $State.target } else { $State.source }
        $path = Get-PayloadPath $origin $file.name
        # Old pending records have no keep flag. Retain unknown originals
        # under their relative names, outside Inno's uninstall file list.
        $keep = $file.PSObject.Properties['keep'] -and $file.keep
        $relative = if ($keep) { $State.folder.Replace('-backup-', '-preserved-') + '/' + $file.name + '.bak' }
                    else { $State.folder + '/' + $i + '.bak' }
        $backup = Get-PayloadPath $origin $relative
        [pscustomobject]@{ path = $path; backup = $backup; hash = $file.hash; keep = $keep; origin = $origin }
        $i++
    }
}

function Assert-Destination($State, $Incoming, [bool]$Resume, [bool]$Installed) {
    Assert-LocalPath $State.target
    $owned = @{}
    if (!$Installed) {
        foreach ($move in Get-Moves $State) {
            if (![IO.File]::Exists($move.backup)) { $owned.Add($move.path, $move.hash) }
        }
    }
    # ResolveManagedHostDirectory rejects even byte-identical copies outside
    # classic-host in these two locations. Only pending, verified moves may remain.
    foreach ($file in $classicHostFiles) {
        foreach ($relative in $file, "runtimes/win-x64/native/$file") {
            $path = Get-PayloadPath $State.target $relative
            if ($Incoming.ContainsKey($relative) -or
                ([IO.File]::Exists($path) -and
                 (!$owned.ContainsKey($path) -or (Get-Digest $path) -ne $owned[$path]))) {
                Stop-Transfer 'Occupied' $path "Misplaced Classic managed file: $path"
            }
        }
    }
    $expected = @{}
    foreach ($name in $Incoming.Keys) {
        $path = Get-PayloadPath $State.target $name
        $expected.Add($path, $Incoming[$name])
        if ($Installed) {
            if (![IO.File]::Exists($path) -or (Get-Digest $path) -ne $Incoming[$name]) { Stop-Transfer 'Incomplete' $path "Incomplete install: $name" }
        } elseif ([IO.File]::Exists($path) -and !$owned.ContainsKey($path) -and
            !($Resume -and (Get-Digest $path) -eq $Incoming[$name])) {
            $kind = if ($Resume) { 'Retry' } else { 'Occupied' }
            Stop-Transfer $kind $path "Occupied target: $name"
        }
    }
    # An unlisted legacy apphost, optional runtime or plugin must not survive into the active layout.
    foreach ($dir in '', 'classic-host', 'tools/classic', 'plugins') {
        $path = $State.target
        if ($dir) { $path += '\' + $dir.Replace('/', '\') }
        Assert-LocalPath $path
        if (![IO.Directory]::Exists($path)) { continue }
        $queue = [Collections.Generic.Queue[string]]::new()
        $queue.Enqueue($path)
        while ($queue.Count) {
            foreach ($item in [IO.Directory]::EnumerateFileSystemEntries($queue.Dequeue())) {
                if (!$dir -and [IO.Path]::GetFileName($item) -notmatch '^(Mmd\.Modern\..+|Mda\.App)\.(exe|dll|deps\.json|runtimeconfig\.json)$') { continue }
                Assert-LocalPath $item
                if ([IO.Directory]::Exists($item)) {
                    if ($dir) { $queue.Enqueue($item) }
                } elseif (!$expected.ContainsKey($item) -and !$owned.ContainsKey($item)) {
                    Stop-Transfer 'Occupied' $item "Unmanaged component: $item"
                }
            }
        }
    }
}

function Move-PreviousPayload($State) {
    if (!$State.files.Count) { return }
    $moves = @(Get-Moves $State)
    foreach ($move in $moves) {
        if ([IO.File]::Exists($move.backup)) {
            if ((Get-Digest $move.backup) -ne $move.hash) { Stop-Transfer 'Recovery' $move.backup 'Backup changed' }
        } else {
            if ((Get-Digest $move.path) -ne $move.hash) { Stop-Transfer 'Changed' $move.path 'Source changed' }
            try {
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($move.backup))
                [IO.File]::Move($move.path, $move.backup)
            }
            catch { $_.Exception.GetBaseException().Data['Path'] = $move.path; throw }
        }
    }
}

function Close-Transfer($State) {
    foreach ($move in Get-Moves $State) {
        if (![IO.File]::Exists($move.backup)) {
            if ($State.committed -and $move.keep) { Stop-Transfer 'Recovery' $move.backup 'Missing preserved file' }
            if (!$State.committed -and (Get-Digest $move.path) -ne $move.hash) { throw 'Cannot locate original' }
            continue
        }
        if ((Get-Digest $move.backup) -ne $move.hash) { Stop-Transfer 'Recovery' $move.backup 'Backup changed' }
        if ($State.committed) {
            if (!$move.keep) { [IO.File]::Delete($move.backup) }
        } else {
            # Never replace a file left by a partial install. The same package can resume.
            [IO.File]::Move($move.backup, $move.path)
            if ($move.keep) {
                $dir = [IO.Path]::GetDirectoryName($move.backup)
                while ($dir -ne $move.origin -and ![IO.Directory]::GetFileSystemEntries($dir).Length) {
                    [IO.Directory]::Delete($dir, $false)
                    $dir = [IO.Path]::GetDirectoryName($dir)
                }
            }
        }
    }
    if ($State.committed) {
        # Deselecting Classic must also remove its empty directories. Only
        # consider parents of files that were actually accounted for.
        $parents = @{}
        foreach ($file in $State.files) {
            if ($file.PSObject.Properties['destination']) { continue }
            $parent = [IO.Path]::GetDirectoryName((Get-PayloadPath $State.source $file.name))
            while ($parent -ne $State.source) {
                $parents[$parent] = $true
                $parent = [IO.Path]::GetDirectoryName($parent)
            }
        }
        foreach ($parent in ($parents.Keys | Sort-Object -Descending)) {
            Assert-LocalPath $parent
            if ([IO.Directory]::Exists($parent) -and ![IO.Directory]::GetFileSystemEntries($parent).Length) {
                [IO.Directory]::Delete($parent, $false)
            }
        }
    }
    if ($State.source) {
        $folder = $State.source + '\' + $State.folder
        if ([IO.Directory]::Exists($folder)) { [IO.Directory]::Delete($folder, $false) }
    }
}

# One durable record per per-user AppId, including both roots and the exact incoming receipt.
# Multiple launches are serialized by SetupMutex. Do not take a caller-supplied recovery file.
function Invoke-Transfer($Store, $Registration, [string]$Action, [string]$Target, [string]$Selection,
    [string]$Manifest, [string]$Version, [string]$ConfirmedMissing) {
    $key = 'PendingSetup'
    $raw = $Store.GetValue($key)
    if ($ConfirmedMissing -and ($Action -ne 'Prepare' -or $raw)) {
        Stop-Transfer 'Retry' $Target 'Another transfer is pending'
    }
    $state = if ($raw) { $raw | ConvertFrom-Json }
    if ($state -and $state.committed) {
        if ($Action -notin 'Prepare','Rollback') { throw 'Transfer already committed' }
        Close-Transfer $state
        $Store.DeleteValue($key)
        $state = $null
    }
    if ($Action -eq 'Rollback' -and !$state) { return }
    $incoming = Read-Payload $Manifest $Version $true ($Selection -eq 'yes')
    $hash = $incoming['package-manifest.json']
    $resume = $null -ne $state
    if ($resume) {
        if ($state.PSObject.Properties['entry'] -and $state.entry) {
            $registered = if ($state.source) { $state.source } else { $state.target }
            if ($state.entry -notin ($registered + '\Mda.App.exe'), ($registered + '\Mmd.Modern.App.exe')) {
                Stop-Transfer 'Retry' $state.target 'Invalid pending entry'
            }
        }
        if ($state.target -ne $Target -or $state.selection -ne $Selection -or $state.package -ne $hash) {
            Stop-Transfer 'Retry' $state.target 'Retry with the original installer, destination and component selection'
        }
    } elseif ($Action -eq 'Prepare') {
        $state = New-Transfer $Registration $Target $incoming $Selection $ConfirmedMissing
    } else { throw 'Missing upgrade receipt' }

    if ($Action -in 'Verify','Commit') {
        Assert-Destination $state $incoming $true $true
        if ($state.source -and $state.source -ne $Target) {
            foreach ($entry in 'Mda.App.exe','Mmd.Modern.App.exe') {
                if ([IO.File]::Exists((Get-PayloadPath $state.source $entry))) { throw 'Previous entry still present' }
            }
        }
    }
    switch ($Action) {
        'Prepare' {
            Assert-Destination $state $incoming $resume $false
            if (!$resume) {
                foreach ($folder in $state.folder, $state.folder.Replace('-backup-', '-preserved-')) {
                    foreach ($base in $state.source, $Target) {
                        if (!$base) { continue }
                        $path = $base + '\' + $folder
                        Assert-LocalPath $path
                        if ([IO.Directory]::Exists($path) -or [IO.File]::Exists($path)) {
                            Stop-Transfer 'Recovery' $path 'Backup destination already exists'
                        }
                    }
                }
                $Store.SetValue($key, ($state | ConvertTo-Json -Depth 5 -Compress))
            }
            Move-PreviousPayload $state
            Assert-Destination $state $incoming $resume $false
            $previous = ''
            if ($state.PSObject.Properties['entry']) {
                $previous = $state.entry
            } else {
                # Resume a journal written before the shell target was separated.
                foreach ($file in $state.files) {
                    if ($file.name -in 'Mda.App.exe','Mmd.Modern.App.exe') { $previous = $state.source + '\' + $file.name }
                }
            }
            return [pscustomobject]@{ Entry = $previous; Resume = $resume }
        }
        'Commit' {
            foreach ($move in Get-Moves $state) {
                if ((Get-Digest $move.backup) -ne $move.hash) { Stop-Transfer 'Recovery' $move.backup 'Backup changed' }
            }
            $state.committed = $true
            $Store.SetValue($key, ($state | ConvertTo-Json -Depth 5 -Compress))
            Close-Transfer $state
            $Store.DeleteValue($key)
        }
        'Rollback' {
            # Inno normally removes partial output first. Keep the journal if it did
            # not, so that a retry recognizes those files without restoring two hosts.
            $untouched = @{}
            foreach ($move in Get-Moves $state) {
                if (![IO.File]::Exists($move.backup)) {
                    if ((Get-Digest $move.path) -ne $move.hash) { Stop-Transfer 'Changed' $move.path 'Source changed' }
                    $untouched.Add($move.path, $true)
                } elseif ([IO.File]::Exists($move.path)) { Stop-Transfer 'Recovery' $move.path 'Occupied rollback path' }
                elseif ((Get-Digest $move.backup) -ne $move.hash) { Stop-Transfer 'Recovery' $move.backup 'Backup changed' }
            }
            foreach ($name in $incoming.Keys) {
                $path = Get-PayloadPath $state.target $name
                if ([IO.File]::Exists($path) -and !$untouched.ContainsKey($path)) { Stop-Transfer 'Recovery' $path 'Partial output retained' }
            }
            Close-Transfer $state
            $Store.DeleteValue($key)
        }
    }
}

if ($Phase) {
    $store = $uninstall = $null
    try {
        $user = [Microsoft.Win32.Registry]::CurrentUser
        $store = $user.CreateSubKey('Software\MDA\MikuDanceAdvance')
        $uninstall = $user.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Uninstall\MDA.MikuDanceAdvance_is1')
        $registration = if ($uninstall) {
            [pscustomobject]@{
                InstallLocation = $uninstall.GetValue('InstallLocation')
                AppPath = $uninstall.GetValue('Inno Setup: App Path')
                DisplayVersion = $uninstall.GetValue('DisplayVersion')
                UninstallString = $uninstall.GetValue('UninstallString')
            }
        }
        $manifest = Join-Path $PSScriptRoot 'mda-incoming.json'
        $source = Invoke-Transfer $store $registration $Phase $Destination $ClassicSelection $manifest $PackageVersion $FreshFrom
        if ($Phase -eq 'Prepare') {
            [IO.File]::WriteAllLines((Join-Path $PSScriptRoot 'previous.txt'), [string[]]@(('entry=' + $source.Entry), ('resume=' + $source.Resume)), [Text.Encoding]::UTF8)
        }
    } catch {
        $report = Get-TransferFailure $_.Exception $Destination
        [IO.File]::WriteAllLines((Join-Path $PSScriptRoot "transfer-$Attempt.txt"), [string[]]$report, [Text.Encoding]::UTF8)
        throw
    } finally {
        if ($uninstall) { $uninstall.Dispose() }
        if ($store) { $store.Dispose() }
    }
}
