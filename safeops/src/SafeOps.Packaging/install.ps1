[CmdletBinding()]
param(
    [string]$PackageRoot = "",
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA "Programs\SafeOps"),
    [string]$RegistryRoot = "HKCU:\Software\Classes",
    [string]$StartupRegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run",
    [string]$StartMenuProgramsRoot = (Join-Path ([Environment]::GetFolderPath("StartMenu")) "Programs"),
    [switch]$NoStartup,
    [switch]$RegisterSparsePackage,
    [switch]$AllowUnsigned
)

$ErrorActionPreference = "Stop"

function Test-PackageSignatures {
    param(
        [Parameter(Mandatory)]
        [string]$Root
    )

    $targets = Get-ChildItem -Path $Root -File -Recurse |
        Where-Object { $_.Extension -in ".exe", ".dll" }
    foreach ($target in $targets) {
        $signature = Get-AuthenticodeSignature -LiteralPath $target.FullName
        if ($signature.Status -ne "Valid") {
            throw "SafeOps installer requires signed binaries. Unsigned file: $($target.FullName)"
        }
    }
}

function Assert-PackageManifest {
    param(
        [Parameter(Mandatory)]
        [string]$Root
    )

    $manifestPath = Join-Path $Root "PACKAGE_MANIFEST.json"
    if (-not (Test-Path $manifestPath)) {
        throw "Package manifest was not found: $manifestPath"
    }

    $manifest = Get-Content -Raw -Path $manifestPath | ConvertFrom-Json
    foreach ($requiredFile in $manifest.requiredFiles) {
        $requiredPath = Join-Path $Root ($requiredFile -replace '/', [System.IO.Path]::DirectorySeparatorChar)
        if (-not (Test-Path $requiredPath)) {
            throw "Required package file was not found: $requiredFile"
        }
    }
}

function Invoke-UpgradeGuard {
    param(
        [Parameter(Mandatory)]
        [string]$SafeOpsExe
    )

    & $SafeOpsExe --can-upgrade
    if ($LASTEXITCODE -ne 0) {
        throw "SafeOps has active transactions. Close SafeOps after the active operation completes, then run the installer again."
    }
}

function New-SafeOpsShortcut {
    param(
        [Parameter(Mandatory)]
        [string]$SafeOpsExe,

        [Parameter(Mandatory)]
        [string]$ProgramsRoot
    )

    New-Item -ItemType Directory -Path $ProgramsRoot -Force | Out-Null
    $shortcutPath = Join-Path $ProgramsRoot "SafeOps.lnk"
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $SafeOpsExe
    $shortcut.Arguments = "--ui"
    $shortcut.WorkingDirectory = Split-Path -Parent $SafeOpsExe
    $shortcut.IconLocation = "$SafeOpsExe,0"
    $shortcut.Save()
}

if ([string]::IsNullOrWhiteSpace($PackageRoot)) {
    $PackageRoot = Split-Path -Parent $PSScriptRoot
}

$packageRootPath = Resolve-Path $PackageRoot
$safeOpsExe = Join-Path $packageRootPath "SafeOps.exe"
$desktopExe = Join-Path $packageRootPath "SafeOps.Desktop.exe"
$shellDll = Join-Path $packageRootPath "SafeOps.ShellExt.dll"
foreach ($required in @($safeOpsExe, $desktopExe, $shellDll)) {
    if (-not (Test-Path $required)) {
        throw "Required SafeOps package file was not found: $required"
    }
}

Assert-PackageManifest -Root $packageRootPath
if (-not $AllowUnsigned) {
    Test-PackageSignatures -Root $packageRootPath
}

$existingExe = Join-Path $InstallRoot "SafeOps.exe"
if (Test-Path $existingExe) {
    Invoke-UpgradeGuard -SafeOpsExe $existingExe
}

$installParent = Split-Path -Parent $InstallRoot
New-Item -ItemType Directory -Path $installParent -Force | Out-Null
$stagingRoot = "$InstallRoot.installing"
$backupRoot = "$InstallRoot.previous"
if (Test-Path $stagingRoot) {
    Remove-Item -LiteralPath $stagingRoot -Recurse -Force
}

if (Test-Path $backupRoot) {
    Remove-Item -LiteralPath $backupRoot -Recurse -Force
}

New-Item -ItemType Directory -Path $stagingRoot -Force | Out-Null
Copy-Item -Path (Join-Path $packageRootPath "*") -Destination $stagingRoot -Recurse -Force

try {
    if (Test-Path $InstallRoot) {
        Move-Item -LiteralPath $InstallRoot -Destination $backupRoot
    }

    Move-Item -LiteralPath $stagingRoot -Destination $InstallRoot
}
catch {
    if ((-not (Test-Path $InstallRoot)) -and (Test-Path $backupRoot)) {
        Move-Item -LiteralPath $backupRoot -Destination $InstallRoot
    }

    throw
}

$installedExe = Join-Path $InstallRoot "SafeOps.exe"
$installedShellDll = Join-Path $InstallRoot "SafeOps.ShellExt.dll"
$installedTools = Join-Path $InstallRoot "tools"

& (Join-Path $installedTools "repair-shell-registration.ps1") `
    -SafeOpsExe $installedExe `
    -ShellDll $installedShellDll `
    -RegistryRoot $RegistryRoot

& (Join-Path $installedTools "register-protocol.ps1") `
    -SafeOpsExe $installedExe `
    -RegistryRoot $RegistryRoot

if (-not $NoStartup) {
    & (Join-Path $installedTools "register-startup.ps1") `
        -SafeOpsExe $installedExe `
        -RegistryRoot $StartupRegistryRoot
}

New-SafeOpsShortcut -SafeOpsExe $installedExe -ProgramsRoot $StartMenuProgramsRoot

if ($RegisterSparsePackage) {
    $sparsePackage = Join-Path $InstallRoot "SafeOps.Sparse.msix"
    if (-not (Test-Path $sparsePackage)) {
        throw "SafeOps sparse package was not found: $sparsePackage"
    }

    Add-AppxPackage -Path $sparsePackage -ExternalLocation $InstallRoot
}

$receipt = [ordered]@{
    name = "SafeOps"
    installRoot = $InstallRoot
    installedAtUtc = (Get-Date).ToUniversalTime().ToString("O")
    startupRegistered = -not $NoStartup
}
$receipt | ConvertTo-Json | Set-Content -Path (Join-Path $InstallRoot "INSTALL_RECEIPT.json")

if (Test-Path $backupRoot) {
    Remove-Item -LiteralPath $backupRoot -Recurse -Force
}

Write-Host "SafeOps installed."
Write-Host "InstallRoot: $InstallRoot"
