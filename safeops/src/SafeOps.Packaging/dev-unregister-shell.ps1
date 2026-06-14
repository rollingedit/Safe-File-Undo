[CmdletBinding()]
param(
    [string]$RegistryRoot = "HKCU:\Software\Classes"
)

$ErrorActionPreference = "Stop"

$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$paths = @(
    (Join-Path $RegistryRoot "*\shell\Safe File Undo"),
    (Join-Path $RegistryRoot "Directory\shell\Safe File Undo"),
    (Join-Path $RegistryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
    (Join-Path $RegistryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
    (Join-Path $RegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo"),
    (Join-Path $RegistryRoot "CLSID\$clsid")
)

foreach ($path in $paths) {
    if (Test-Path $path) {
        Remove-Item -Path $path -Recurse -Force
    }
}

Write-Host "Unregistered Safe File Undo shell extension for the current user."
