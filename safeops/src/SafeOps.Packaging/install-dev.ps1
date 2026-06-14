[CmdletBinding()]
param(
    [string]$PackageRoot = "",
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA "Safe File Undo\App"),
    [string]$RegistryRoot = "HKCU:\Software\Classes",
    [string]$StartupRegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run",
    [switch]$NoStartup
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($PackageRoot)) {
    $PackageRoot = Split-Path -Parent $PSScriptRoot
}

$packageRootPath = Resolve-Path $PackageRoot
$safeOpsExe = Join-Path $packageRootPath "SafeOps.exe"
$shellDll = Join-Path $packageRootPath "SafeOps.ShellExt.dll"
if (-not (Test-Path $safeOpsExe)) {
    throw "SafeOps.exe was not found in package root: $safeOpsExe"
}

if (-not (Test-Path $shellDll)) {
    throw "SafeOps.ShellExt.dll was not found in package root: $shellDll"
}

if (Test-Path $InstallRoot) {
    Remove-Item -LiteralPath $InstallRoot -Recurse -Force
}

New-Item -ItemType Directory -Path $InstallRoot -Force | Out-Null
Copy-Item -Path (Join-Path $packageRootPath "*") -Destination $InstallRoot -Recurse -Force

$installedExe = Join-Path $InstallRoot "SafeOps.exe"
$installedDesktopExe = Join-Path $InstallRoot "SafeOps.Desktop.exe"
$installedShellDll = Join-Path $InstallRoot "SafeOps.ShellExt.dll"
& (Join-Path $PSScriptRoot "repair-shell-registration.ps1") `
    -SafeFileUndoExe $installedExe `
    -ShellDll $installedShellDll `
    -RegistryRoot $RegistryRoot

& (Join-Path $PSScriptRoot "register-protocol.ps1") `
    -SafeFileUndoExe $installedExe `
    -RegistryRoot $RegistryRoot

if (-not $NoStartup) {
    & (Join-Path $PSScriptRoot "register-startup.ps1") `
        -SafeFileUndoExe $installedDesktopExe `
        -RegistryRoot $StartupRegistryRoot
}

Write-Host "Safe File Undo developer package installed."
Write-Host "InstallRoot: $InstallRoot"
