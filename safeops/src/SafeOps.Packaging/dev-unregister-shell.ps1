[CmdletBinding()]
param(
    [string]$RegistryRoot = "HKCU:\Software\Classes"
)

$ErrorActionPreference = "Stop"

$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$paths = @(
    (Join-Path $RegistryRoot "*\shell\SafeOps"),
    (Join-Path $RegistryRoot "Directory\shell\SafeOps"),
    (Join-Path $RegistryRoot "Directory\shellex\CopyHookHandlers\SafeOps"),
    (Join-Path $RegistryRoot "*\shellex\CopyHookHandlers\SafeOps"),
    (Join-Path $RegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps"),
    (Join-Path $RegistryRoot "CLSID\$clsid")
)

foreach ($path in $paths) {
    if (Test-Path $path) {
        Remove-Item -Path $path -Recurse -Force
    }
}

Write-Host "Unregistered SafeOps shell extension for the current user."
