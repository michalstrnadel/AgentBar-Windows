#!/usr/bin/env pwsh
# The Microsoft Store package: an MSIX per architecture, then one .msixbundle for
# Partner Center. Runs on Windows with the Windows 10/11 SDK (makeappx.exe).
#
#   ./build.ps1 -Runtime win-x64                          # first: publish/AgentBar.exe + hooks + mods
#   ./installer/msix/pack.ps1 -Runtime win-x64            # -> publish/msix/AgentBar-x64.msix
#   ./installer/msix/pack.ps1 -Bundle                     # every publish/msix/*.msix -> AgentBar.msixbundle
#   ./installer/msix/pack.ps1 -Runtime win-arm64 -LayoutOnly   # the folder only, for
#       Add-AppxPackage -Register <layout>\AppxManifest.xml (Developer Mode, no signing)
#
# The package identity comes from Partner Center ▸ the app ▸ Product identity. Pass it,
# or set MSIX_IDENTITY_NAME, MSIX_PUBLISHER and MSIX_PUBLISHER_DISPLAY_NAME. Without them
# the package gets a local test identity that the Store will refuse.
# The packages are unsigned: the Store signs what it publishes.
param(
    [string]$Runtime = "win-x64",
    [string]$SourceDir,
    [string]$OutDir,
    [string]$IdentityName = $env:MSIX_IDENTITY_NAME,
    [string]$Publisher = $env:MSIX_PUBLISHER,
    [string]$PublisherDisplayName = $env:MSIX_PUBLISHER_DISPLAY_NAME,
    [switch]$LayoutOnly,
    [switch]$Bundle
)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $PSCommandPath
$root = Resolve-Path "$here/../.."
if (-not $SourceDir) { $SourceDir = "$root/publish" }
if (-not $OutDir) { $OutDir = "$root/publish/msix" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function Find-SdkTool([string]$name) {
    $onPath = Get-Command $name -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    $kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    $hostArch = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "arm64" } else { "x64" }
    $found = Get-ChildItem $kits -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^10\.' } | Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { Join-Path $_.FullName "$hostArch\$name"; Join-Path $_.FullName "x64\$name" } |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $found) { throw "$name not found. Install the Windows SDK (winget install Microsoft.WindowsSDK.10.0.26100)." }
    return $found
}

if ($Bundle) {
    $makeappx = Find-SdkTool "makeappx.exe"
    $packages = Get-ChildItem $OutDir -Filter "*.msix"
    if ($packages.Count -eq 0) { throw "No .msix in $OutDir to bundle." }
    $stage = Join-Path $OutDir "bundle-in"
    if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
    New-Item -ItemType Directory -Path $stage | Out-Null
    $packages | Copy-Item -Destination $stage
    $out = Join-Path $OutDir "AgentBar.msixbundle"
    if (Test-Path $out) { Remove-Item $out }
    # No /bv: makeappx stamps the bundle with the build time (2026.1209.1722.0), and the
    # Store already holds that. A bundle version may never go down, so never switch to
    # the app's 0.x version here.
    & $makeappx bundle /o /d $stage /p $out
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "Bundle: $out  (upload to Partner Center ▸ Packages)"
    exit 0
}

if (-not $IdentityName) { $IdentityName = "AgentBar.LocalTest" }
if (-not $Publisher) { $Publisher = "CN=AgentBar Local Test" }
if (-not $PublisherDisplayName) { $PublisherDisplayName = "AgentBar (local test)" }

$arch = $Runtime -replace '^win-', ''
$version = ([xml](Get-Content "$root/src/AgentBar/AgentBar.csproj")).Project.PropertyGroup |
    ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in src/AgentBar/AgentBar.csproj" }
# The Store wants four parts with the last one 0.
$msixVersion = "$version.0"

if (-not (Test-Path "$SourceDir/AgentBar.exe")) { throw "No AgentBar.exe in $SourceDir. Run ./build.ps1 -Runtime $Runtime first." }

$layout = Join-Path $OutDir "layout-$arch"
if (Test-Path $layout) { Remove-Item -Recurse -Force $layout }
New-Item -ItemType Directory -Path $layout | Out-Null
# The same files the zip carries: the exe, the hooks and the mod it copies to
# ~/.agentbar, and the release notes Settings ▸ What's New reads.
Copy-Item "$SourceDir/AgentBar.exe", "$SourceDir/CHANGELOG.md" -Destination $layout
Copy-Item "$SourceDir/hooks", "$SourceDir/mods" -Destination $layout -Recurse
Copy-Item "$here/Assets" -Destination $layout -Recurse

$manifest = Get-Content "$here/AppxManifest.xml" -Raw
$values = @{
    'IdentityName' = $IdentityName; 'Publisher' = $Publisher
    'PublisherDisplayName' = $PublisherDisplayName; 'Version' = $msixVersion; 'Arch' = $arch
}
foreach ($k in $values.Keys) {
    $manifest = $manifest.Replace("`$$k`$", [System.Security.SecurityElement]::Escape($values[$k]))
}
if ($manifest -match '\$[A-Za-z]+\$') { throw "Unfilled token in AppxManifest.xml: $($Matches[0])" }
Set-Content -Path "$layout/AppxManifest.xml" -Value $manifest -Encoding utf8

if ($LayoutOnly) {
    Write-Host "Layout: $layout"
    Write-Host "Try it (Developer Mode on): Add-AppxPackage -Register `"$layout\AppxManifest.xml`""
    exit 0
}

$makeappx = Find-SdkTool "makeappx.exe"
$msix = Join-Path $OutDir "AgentBar-$arch.msix"
if (Test-Path $msix) { Remove-Item $msix }
& $makeappx pack /o /d $layout /p $msix
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Package: $msix  ($IdentityName $msixVersion, $arch)"
