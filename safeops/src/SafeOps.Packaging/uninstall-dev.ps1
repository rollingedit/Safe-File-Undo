[CmdletBinding()]
param(
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA "SafeOps\App"),
    [string]$RegistryRoot = "HKCU:\Software\Classes",
    [string]$StartupRegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run",
    [switch]$KeepFiles
)

$ErrorActionPreference = "Stop"

& (Join-Path $PSScriptRoot "dev-unregister-shell.ps1") -RegistryRoot $RegistryRoot
& (Join-Path $PSScriptRoot "unregister-protocol.ps1") -RegistryRoot $RegistryRoot
& (Join-Path $PSScriptRoot "unregister-startup.ps1") -RegistryRoot $StartupRegistryRoot

if (-not $KeepFiles -and (Test-Path $InstallRoot)) {
    Remove-Item -LiteralPath $InstallRoot -Recurse -Force
}

Write-Host "SafeOps developer package uninstalled."
