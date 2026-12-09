#!/usr/bin/env pwsh
# Publish AgentBar as a single self-contained .exe (no .NET runtime prerequisite).
# Runs on Windows. (macOS/Linux can compile the project as a check: see README.)
#
#   ./build.ps1                 # Release, win-x64 -> publish/AgentBar.exe
#   ./build.ps1 -Runtime win-arm64
#   ./build.ps1 -Installer      # also publish/AgentBar-Setup-x64.exe; needs Inno Setup 6.3+
#   ./build.ps1 -Step publish -PublishDir publish/win-x64   # the exe only (CI signs it here)
#   ./build.ps1 -Step pack    -PublishDir publish/win-x64   # then the zip and the installer from it
#
# The installer is built whenever ISCC.exe (Inno Setup) is found, -Installer or not;
# -Installer makes a missing ISCC.exe an error instead of a skipped step.
param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [switch]$Installer,
    [ValidateSet("all", "publish", "pack")]
    [string]$Step = "all",
    [string]$PublishDir
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSCommandPath
if (-not $PublishDir) { $PublishDir = "$root/publish" }
# Windows PowerShell 5.1 has no two-argument GetFullPath: anchor a relative path by hand.
if (-not [System.IO.Path]::IsPathRooted($PublishDir)) { $PublishDir = Join-Path (Get-Location).Path $PublishDir }
$PublishDir = [System.IO.Path]::GetFullPath($PublishDir)
New-Item -ItemType Directory -Force -Path "$root/publish" | Out-Null

if ($Step -ne "pack") {
    dotnet publish "$root/src/AgentBar" `
        -c $Configuration -r $Runtime `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -o $PublishDir
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    if ($Step -eq "publish") { Write-Host "Published: $PublishDir/AgentBar.exe"; exit 0 }
}
# IncludeNativeLibrariesForSelfExtract folds WPF's native DLLs (wpfgfx_cor3, PresentationNative_cor3, …)
# into the exe; without it they land beside it and the zip below (exe, hooks, mods and the
# release notes only) would not start.

# Release asset the in-app updater downloads (AgentBar.exe at the root + hooks/, mods/ and
# CHANGELOG.md, which Settings ▸ What's New reads).
$zip = "$root/publish/AgentBar-$Runtime.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path "$PublishDir/AgentBar.exe", "$PublishDir/hooks", "$PublishDir/mods", "$PublishDir/CHANGELOG.md" -DestinationPath $zip

# Per-user installer from the same files (installer/AgentBar.iss).
$iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
if (-not $iscc) {
    $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
              "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
        Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
$setup = $null
if ($iscc) {
    $arch = $Runtime -replace '^win-', ''
    $version = ([xml](Get-Content "$root/src/AgentBar/AgentBar.csproj")).Project.PropertyGroup |
        ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
    if (-not $version) { throw "No <Version> in src/AgentBar/AgentBar.csproj" }
    & $iscc /Q "/DArch=$arch" "/DAppVersion=$version" "/DSourceDir=$PublishDir" "/O$root\publish" "$root\installer\AgentBar.iss"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $setup = "$root/publish/AgentBar-Setup-$arch.exe"
    if (-not (Test-Path $setup)) { throw "ISCC reported success but $setup is missing" }
} elseif ($Installer) {
    throw "-Installer: ISCC.exe not found. Install Inno Setup 6 (winget install JRSoftware.InnoSetup) or put it on PATH."
}

Write-Host "Published: $PublishDir/AgentBar.exe"
Write-Host "Release zip: $zip  (attach to the GitHub release for auto-update)"
if ($setup) { Write-Host "Installer:   $setup" } else { Write-Host "Installer:   skipped (no Inno Setup)" }
Write-Host "The hook scripts and the Claude Code mod sit beside the exe under publish/hooks/ and"
Write-Host "publish/mods/, and are copied to %USERPROFILE%\.agentbar on every launch. Keep them beside the exe."
