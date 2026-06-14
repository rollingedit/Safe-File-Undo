[CmdletBinding()]
param(
    [string]$SafeFileUndoExe = "",
    [string]$RegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($SafeFileUndoExe)) {
    $packageRoot = Split-Path -Parent $PSScriptRoot
    $desktopExe = Join-Path $packageRoot "Safe File Undo.Desktop.exe"
    $SafeFileUndoExe = $desktopExe
}

if (-not (Test-Path $SafeFileUndoExe)) {
    throw "Safe File Undo desktop startup executable was not found: $SafeFileUndoExe"
}

$safeOpsExePath = (Resolve-Path $SafeFileUndoExe).Path
$startupLeaf = Split-Path -Leaf $safeOpsExePath
if ($startupLeaf -ine "Safe File Undo.Desktop.exe") {
    throw "Safe File Undo startup must use Safe File Undo.Desktop.exe, not $startupLeaf"
}

$startupCommand = "`"$safeOpsExePath`" --tray-ui"
New-Item -ItemType Directory -Path $RegistryRoot -Force | Out-Null
New-ItemProperty -Path $RegistryRoot -Name "Safe File Undo" -Value $startupCommand -PropertyType String -Force | Out-Null

Write-Host "Safe File Undo startup registration updated."
