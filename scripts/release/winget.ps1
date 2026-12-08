#!/usr/bin/env pwsh
# Writes the winget manifests for a release from the setups build.ps1 made.
#
#   ./scripts/release/winget.ps1                       # version from the csproj, setups in publish/
#   ./scripts/release/winget.ps1 -Version 0.2.0 -Dir dist
#
# Copies the newest manifest set under winget/manifests/m/MichalStrnadel/AgentBar/ to a
# folder for -Version and fills in the version, the release URLs, the release date and
# each architecture's InstallerSha256 from AgentBar-Setup-<arch>.exe. Hash the files that
# are (or will be) attached to the GitHub release: winget checks the download against it.
# Submit the folder to microsoft/winget-pkgs (wingetcreate submit <folder>) by hand.
param(
    [string]$Version,
    [string]$Dir
)
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path (Split-Path -Parent $PSCommandPath) "../..")
if (-not $Dir) { $Dir = Join-Path $root "publish" }
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root "src/AgentBar/AgentBar.csproj"))).Project.PropertyGroup |
        ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Not a version: '$Version'" }

$sha = @{}
foreach ($arch in "x64", "arm64") {
    $file = Join-Path $Dir "AgentBar-Setup-$arch.exe"
    if (-not (Test-Path $file)) { throw "Missing $file (build it with ./build.ps1 -Runtime win-$arch -Installer)" }
    $sha[$arch] = (Get-FileHash -Algorithm SHA256 $file).Hash.ToUpperInvariant()
}

$base = Join-Path $root "winget/manifests/m/MichalStrnadel/AgentBar"
$template = Get-ChildItem $base -Directory | Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Name } | Select-Object -Last 1
if (-not $template) { throw "No manifest set under $base" }
$out = Join-Path $base $Version
New-Item -ItemType Directory -Force $out | Out-Null

$today = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd")
foreach ($src in Get-ChildItem $template.FullName -Filter *.yaml) {
    $arch = $null
    $lines = foreach ($line in Get-Content $src.FullName) {
        if ($line -match '^\s*-?\s*Architecture:\s*(\S+)') { $arch = $Matches[1] }
        $line = $line -replace '^PackageVersion: .*$', "PackageVersion: $Version"
        $line = $line -replace '^ReleaseDate: .*$', "ReleaseDate: $today"
        $line = $line -replace '/releases/download/v[^/]+/', "/releases/download/v$Version/"
        $line = $line -replace '/releases/tag/v\S+$', "/releases/tag/v$Version"
        if ($line -match '^(\s*)InstallerSha256:') {
            if (-not $arch -or -not $sha.ContainsKey($arch)) { throw "InstallerSha256 without a known Architecture in $($src.Name)" }
            $line = "$($Matches[1])InstallerSha256: $($sha[$arch])"
        }
        $line
    }
    # winget-pkgs wants UTF-8 without a BOM.
    [IO.File]::WriteAllLines((Join-Path $out $src.Name), [string[]]$lines, (New-Object Text.UTF8Encoding $false))
}

Write-Host "winget manifests for $Version in $out"
foreach ($arch in $sha.Keys) { Write-Host "  $arch  $($sha[$arch])" }
Write-Host "Check: winget validate --manifest `"$out`""
