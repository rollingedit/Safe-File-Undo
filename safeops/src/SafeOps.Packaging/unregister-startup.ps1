[CmdletBinding()]
param(
    [string]$RegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
)

$ErrorActionPreference = "Stop"

if (Test-Path $RegistryRoot) {
    Remove-ItemProperty -Path $RegistryRoot -Name "Safe File Undo" -ErrorAction SilentlyContinue
}

Write-Host "Safe File Undo startup registration removed."
