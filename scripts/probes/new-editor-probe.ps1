# Copyright (c) 2026 luochen Yukitsune.
# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

param([Parameter(Mandatory)][ValidateSet('Shell', 'Texture')][string]$Kind)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$cache = if ($env:ModernCacheRoot) {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($env:ModernCacheRoot)
} else {
    Join-Path (Split-Path $root -Parent) '.dev-cache'
}
$folder = Join-Path $cache ("gui-$($Kind.ToLowerInvariant())-verification/" + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($folder)
$app = [Security.SecurityElement]::Escape((Join-Path $root 'src/Mda.App/Mda.App.csproj'))
$name = 'Probe.csproj'
$properties = ''
if ($Kind -eq 'Texture') {
    $name = 'TextureProbe.csproj'
    $bin = [Security.SecurityElement]::Escape((Join-Path $folder 'bin') + [IO.Path]::DirectorySeparatorChar)
    $properties = @"
    <AssemblyName>EditorTextureProbe</AssemblyName><UseSharedCompilation>false</UseSharedCompilation>
    <OutputPath>$bin</OutputPath><AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
"@
}
$project = Join-Path $folder $name
$xml = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
    $properties
  </PropertyGroup>
  <ItemGroup><ProjectReference Include="$app" /></ItemGroup>
</Project>
"@
[IO.File]::WriteAllText($project, $xml)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Editor${Kind}Probe.cs") -Destination (Join-Path $folder 'Program.cs')
$project
