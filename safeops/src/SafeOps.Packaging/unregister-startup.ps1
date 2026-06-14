[CmdletBinding()]
param(
    [string]$RegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
)

$ErrorActionPreference = "Stop"

if (Test-Path -LiteralPath $RegistryRoot) {
    Remove-ItemProperty -LiteralPath $RegistryRoot -Name "Safe File Undo" -ErrorAction SilentlyContinue
    Remove-ItemProperty -LiteralPath $RegistryRoot -Name "SafeOps" -ErrorAction SilentlyContinue
}

Write-Host "Safe File Undo startup registration removed."
