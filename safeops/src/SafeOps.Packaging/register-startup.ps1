[CmdletBinding()]
param(
    [string]$SafeOpsExe = "",
    [string]$RegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($SafeOpsExe)) {
    $SafeOpsExe = Join-Path (Split-Path -Parent $PSScriptRoot) "SafeOps.exe"
}

if (-not (Test-Path $SafeOpsExe)) {
    throw "SafeOps.exe was not found: $SafeOpsExe"
}

$safeOpsExePath = (Resolve-Path $SafeOpsExe).Path
$startupCommand = "`"$safeOpsExePath`" --tray-background"

New-Item -ItemType Directory -Path $RegistryRoot -Force | Out-Null
New-ItemProperty -Path $RegistryRoot -Name "SafeOps" -Value $startupCommand -PropertyType String -Force | Out-Null

Write-Host "SafeOps startup registration updated."
