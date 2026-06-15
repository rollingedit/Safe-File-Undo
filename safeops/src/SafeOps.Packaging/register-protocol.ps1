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

function Invoke-RegistryRetry {
    param(
        [scriptblock]$Operation,
        [string]$Description
    )

    $lastError = $null
    for ($attempt = 1; $attempt -le 6; $attempt++) {
        try {
            & $Operation
            return
        }
        catch {
            $lastError = $_
            Start-Sleep -Milliseconds (150 * $attempt)
        }
    }

    throw "Safe File Undo could not update protocol registration while trying to $Description. $($lastError.Exception.Message)"
}

Invoke-RegistryRetry { New-Item -ItemType Directory -Path $commandRoot -Force | Out-Null } "create $commandRoot"
Invoke-RegistryRetry { New-Item -ItemType Directory -Path $defaultIconRoot -Force | Out-Null } "create $defaultIconRoot"
Invoke-RegistryRetry { New-ItemProperty -Path $protocolRoot -Name "(default)" -Value "URL:Safe File Undo" -PropertyType String -Force | Out-Null } "set protocol display name"
Invoke-RegistryRetry { New-ItemProperty -Path $protocolRoot -Name "URL Protocol" -Value "" -PropertyType String -Force | Out-Null } "set protocol marker"
Invoke-RegistryRetry { New-ItemProperty -Path $defaultIconRoot -Name "(default)" -Value "`"$safeOpsExePath`",0" -PropertyType String -Force | Out-Null } "set protocol icon"
Invoke-RegistryRetry { New-ItemProperty -Path $commandRoot -Name "(default)" -Value "`"$safeOpsExePath`" --ui --handle-notification `"%1`"" -PropertyType String -Force | Out-Null } "set protocol command"

Write-Host "Safe File Undo protocol registration updated."
