[CmdletBinding()]
param(
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA "SafeOps\App"),
    [string]$RegistryRoot = "HKCU:\Software\Classes",
    [switch]$KeepFiles
)

$ErrorActionPreference = "Stop"

& (Join-Path $PSScriptRoot "dev-unregister-shell.ps1") -RegistryRoot $RegistryRoot

if (-not $KeepFiles -and (Test-Path $InstallRoot)) {
    Remove-Item -LiteralPath $InstallRoot -Recurse -Force
}

Write-Host "SafeOps developer package uninstalled."
