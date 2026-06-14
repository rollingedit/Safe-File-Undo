[CmdletBinding()]
param(
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA "Programs\Safe File Undo"),
    [string]$RegistryRoot = "HKCU:\Software\Classes",
    [string]$StartupRegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run",
    [string]$StartMenuProgramsRoot = (Join-Path ([Environment]::GetFolderPath("StartMenu")) "Programs"),
    [string]$DataRoot = (Join-Path $env:LOCALAPPDATA "Safe File Undo"),
    [switch]$KeepFiles,
    [switch]$RemoveData
)

$ErrorActionPreference = "Stop"

Get-AppxPackage SafeOps | Remove-AppxPackage -ErrorAction SilentlyContinue

$toolsRoot = Join-Path $InstallRoot "tools"
if (Test-Path -LiteralPath (Join-Path $toolsRoot "dev-unregister-shell.ps1")) {
    & (Join-Path $toolsRoot "dev-unregister-shell.ps1") -RegistryRoot $RegistryRoot
}

if (Test-Path -LiteralPath (Join-Path $toolsRoot "unregister-protocol.ps1")) {
    & (Join-Path $toolsRoot "unregister-protocol.ps1") -RegistryRoot $RegistryRoot
}

if (Test-Path -LiteralPath (Join-Path $toolsRoot "unregister-startup.ps1")) {
    & (Join-Path $toolsRoot "unregister-startup.ps1") -RegistryRoot $StartupRegistryRoot
}

$shortcutPath = Join-Path $StartMenuProgramsRoot "Safe File Undo.lnk"
if (Test-Path -LiteralPath $shortcutPath) {
    Remove-Item -LiteralPath $shortcutPath -Force
}

$legacyShortcutPath = Join-Path $StartMenuProgramsRoot "SafeOps.lnk"
if (Test-Path -LiteralPath $legacyShortcutPath) {
    Remove-Item -LiteralPath $legacyShortcutPath -Force
}

if (-not $KeepFiles -and (Test-Path -LiteralPath $InstallRoot)) {
    Remove-Item -LiteralPath $InstallRoot -Recurse -Force
}

if ($RemoveData -and (Test-Path -LiteralPath $DataRoot)) {
    Remove-Item -LiteralPath $DataRoot -Recurse -Force
}

$legacyManifestRoot = Join-Path $env:LOCALAPPDATA "SafeOps\ExplorerManifests"
if (Test-Path -LiteralPath $legacyManifestRoot) {
    Remove-Item -LiteralPath $legacyManifestRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Safe File Undo uninstalled."
