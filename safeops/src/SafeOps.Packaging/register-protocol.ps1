[CmdletBinding()]
param(
    [string]$SafeOpsExe = "",
    [string]$RegistryRoot = "HKCU:\Software\Classes"
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($SafeOpsExe)) {
    $SafeOpsExe = Join-Path (Split-Path -Parent $PSScriptRoot) "SafeOps.exe"
}

if (-not (Test-Path $SafeOpsExe)) {
    throw "SafeOps.exe was not found: $SafeOpsExe"
}

$safeOpsExePath = (Resolve-Path $SafeOpsExe).Path
$protocolRoot = Join-Path $RegistryRoot "safeops"
$commandRoot = Join-Path $protocolRoot "shell\open\command"
$defaultIconRoot = Join-Path $protocolRoot "DefaultIcon"

New-Item -ItemType Directory -Path $commandRoot -Force | Out-Null
New-Item -ItemType Directory -Path $defaultIconRoot -Force | Out-Null
New-ItemProperty -Path $protocolRoot -Name "(default)" -Value "URL:SafeOps" -PropertyType String -Force | Out-Null
New-ItemProperty -Path $protocolRoot -Name "URL Protocol" -Value "" -PropertyType String -Force | Out-Null
New-ItemProperty -Path $defaultIconRoot -Name "(default)" -Value "`"$safeOpsExePath`",0" -PropertyType String -Force | Out-Null
New-ItemProperty -Path $commandRoot -Name "(default)" -Value "`"$safeOpsExePath`" --ui --handle-notification `"%1`"" -PropertyType String -Force | Out-Null

Write-Host "SafeOps protocol registration updated."
