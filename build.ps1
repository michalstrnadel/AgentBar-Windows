#!/usr/bin/env pwsh
# Publish AgentBar as a single self-contained .exe (no .NET runtime prerequisite).
# Runs on Windows. (macOS/Linux can compile the project as a check: see README.)
#
#   ./build.ps1                 # Release, win-x64 -> publish/AgentBar.exe
#   ./build.ps1 -Runtime win-arm64
param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSCommandPath

dotnet publish "$root/src/AgentBar" `
    -c $Configuration -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o "$root/publish"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# IncludeNativeLibrariesForSelfExtract folds WPF's native DLLs (wpfgfx_cor3, PresentationNative_cor3, …)
# into the exe; without it they land beside it and the zip below (exe + hooks only) would not start.

# Release asset the in-app updater downloads (AgentBar.exe at the root + hooks/).
$zip = "$root/publish/AgentBar-$Runtime.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path "$root/publish/AgentBar.exe", "$root/publish/hooks" -DestinationPath $zip

Write-Host "Published: $root/publish/AgentBar.exe"
Write-Host "Release zip: $zip  (attach to the GitHub release for auto-update)"
Write-Host "The hook scripts sit beside the exe under publish/hooks/ and are copied to"
Write-Host "%USERPROFILE%\.agentbar\hooks on first launch. Keep them beside the exe."
