[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"

$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$paths = @(
    "HKCU:\Software\Classes\*\shell\SafeOps",
    "HKCU:\Software\Classes\Directory\shell\SafeOps",
    "HKCU:\Software\Classes\CLSID\$clsid"
)

foreach ($path in $paths) {
    if (Test-Path $path) {
        Remove-Item -Path $path -Recurse -Force
    }
}

Write-Host "Unregistered SafeOps shell extension for the current user."
