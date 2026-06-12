[CmdletBinding()]
param(
    [string]$RegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
)

$ErrorActionPreference = "Stop"

if (Test-Path $RegistryRoot) {
    Remove-ItemProperty -Path $RegistryRoot -Name "SafeOps" -ErrorAction SilentlyContinue
}

Write-Host "SafeOps startup registration removed."
