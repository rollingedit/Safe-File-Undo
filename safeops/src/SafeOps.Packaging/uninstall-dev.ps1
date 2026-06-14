[CmdletBinding()]
param(
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA "Safe File Undo\App"),
    [string]$RegistryRoot = "HKCU:\Software\Classes",
    [string]$StartupRegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run",
    [string]$StartMenuProgramsRoot = (Join-Path ([Environment]::GetFolderPath("StartMenu")) "Programs"),
    [switch]$KeepFiles
)

$ErrorActionPreference = "Stop"

& (Join-Path $PSScriptRoot "dev-unregister-shell.ps1") -RegistryRoot $RegistryRoot
& (Join-Path $PSScriptRoot "unregister-protocol.ps1") -RegistryRoot $RegistryRoot
& (Join-Path $PSScriptRoot "unregister-startup.ps1") -RegistryRoot $StartupRegistryRoot

$shortcutPath = Join-Path $StartMenuProgramsRoot "Safe File Undo.lnk"
if (Test-Path $shortcutPath) {
    Remove-Item -LiteralPath $shortcutPath -Force
}

if (-not $KeepFiles -and (Test-Path $InstallRoot)) {
    Remove-Item -LiteralPath $InstallRoot -Recurse -Force
}

Write-Host "Safe File Undo developer package uninstalled."
