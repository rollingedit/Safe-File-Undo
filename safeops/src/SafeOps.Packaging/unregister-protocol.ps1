[CmdletBinding()]
param(
    [string]$RegistryRoot = "HKCU:\Software\Classes"
)

$ErrorActionPreference = "Stop"

$protocolRoots = @(
    (Join-Path $RegistryRoot "safefileundo"),
    (Join-Path $RegistryRoot "safeops")
)

foreach ($protocolRoot in $protocolRoots) {
    if (Test-Path -LiteralPath $protocolRoot) {
        Remove-Item -LiteralPath $protocolRoot -Recurse -Force
    }
}

Write-Host "Safe File Undo protocol registration removed."
