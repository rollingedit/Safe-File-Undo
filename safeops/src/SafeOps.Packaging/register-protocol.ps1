[CmdletBinding()]
param(
    [string]$SafeFileUndoExe = "",
    [string]$RegistryRoot = "HKCU:\Software\Classes"
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($SafeFileUndoExe)) {
    $SafeFileUndoExe = Join-Path (Split-Path -Parent $PSScriptRoot) "Safe File Undo.exe"
}

if (-not (Test-Path $SafeFileUndoExe)) {
    throw "Safe File Undo.exe was not found: $SafeFileUndoExe"
}

$safeOpsExePath = (Resolve-Path $SafeFileUndoExe).Path
$protocolRoot = Join-Path $RegistryRoot "safefileundo"
$commandRoot = Join-Path $protocolRoot "shell\open\command"
$defaultIconRoot = Join-Path $protocolRoot "DefaultIcon"

New-Item -ItemType Directory -Path $commandRoot -Force | Out-Null
New-Item -ItemType Directory -Path $defaultIconRoot -Force | Out-Null
New-ItemProperty -Path $protocolRoot -Name "(default)" -Value "URL:Safe File Undo" -PropertyType String -Force | Out-Null
New-ItemProperty -Path $protocolRoot -Name "URL Protocol" -Value "" -PropertyType String -Force | Out-Null
New-ItemProperty -Path $defaultIconRoot -Name "(default)" -Value "`"$safeOpsExePath`",0" -PropertyType String -Force | Out-Null
New-ItemProperty -Path $commandRoot -Name "(default)" -Value "`"$safeOpsExePath`" --ui --handle-notification `"%1`"" -PropertyType String -Force | Out-Null

Write-Host "Safe File Undo protocol registration updated."
