[CmdletBinding()]
param(
    [string]$PackageRoot = "",
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA "Programs\Safe File Undo"),
    [string]$RegistryRoot = "HKCU:\Software\Classes",
    [string]$StartupRegistryRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run",
    [string]$StartMenuProgramsRoot = (Join-Path ([Environment]::GetFolderPath("StartMenu")) "Programs"),
    [switch]$NoStartup,
    [switch]$NoLaunch,
    [switch]$RegisterSparsePackage,
    [switch]$AllowUnsigned,
    [string]$InstanceSuffix = ""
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
            throw "Safe File Undo installer requires signed binaries. Unsigned file: $($target.FullName)"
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

function Resolve-PackageChecksumPath {
    param(
        [Parameter(Mandatory)]
        [string]$PathText,

        [Parameter(Mandatory)]
        [string]$PackageRootPath,

        [Parameter(Mandatory)]
        [string]$PackageParent
    )

    $normalized = $PathText.Trim()
    if ($normalized.StartsWith(".\")) {
        $normalized = $normalized.Substring(2)
    }

    if ([System.IO.Path]::IsPathRooted($normalized)) {
        return [System.IO.Path]::GetFullPath($normalized)
    }

    $packageLeaf = Split-Path -Leaf $PackageRootPath
    $parts = $normalized -split '[\\/]'
    for ($index = 0; $index -lt $parts.Count; $index++) {
        if ($parts[$index] -ieq $packageLeaf) {
            if ($index -eq ($parts.Count - 1)) {
                return [System.IO.Path]::GetFullPath($PackageRootPath)
            }

            $remaining = @($parts[($index + 1)..($parts.Count - 1)] | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            if ($remaining.Count -eq 0) {
                return [System.IO.Path]::GetFullPath($PackageRootPath)
            }

            return [System.IO.Path]::GetFullPath((Join-Path $PackageRootPath ($remaining -join [System.IO.Path]::DirectorySeparatorChar)))
        }
    }

    return [System.IO.Path]::GetFullPath((Join-Path $PackageParent $normalized))
}

function Test-PackageChecksums {
    param(
        [Parameter(Mandatory)]
        [string]$Root
    )

    $packageParent = Split-Path -Parent $Root
    $checksumsPath = Join-Path $packageParent "SHA256SUMS.txt"
    if (-not (Test-Path $checksumsPath)) {
        throw "SHA256 checksums were not found: $checksumsPath"
    }

    $packageFiles = Get-ChildItem -Path $Root -File -Recurse | Sort-Object FullName -Unique
    $expectedByPath = @{}
    foreach ($file in $packageFiles) {
        $expectedByPath[[System.IO.Path]::GetFullPath($file.FullName).ToLowerInvariant()] = $file.FullName
    }

    $seenPackageFiles = @{}
    $seenEntries = @{}
    $lines = @(Get-Content -Path $checksumsPath | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if ($lines.Count -eq 0) {
        throw "SHA256 checksums file is empty: $checksumsPath"
    }

    foreach ($line in $lines) {
        if ($line -notmatch '^([0-9a-fA-F]{64})\s\s(.+)$') {
            throw "Invalid checksum line: $line"
        }

        $expectedHash = $matches[1].ToLowerInvariant()
        $pathText = $matches[2]
        $targetPath = Resolve-PackageChecksumPath -PathText $pathText -PackageRootPath $Root -PackageParent $packageParent
        $key = $targetPath.ToLowerInvariant()

        if ($seenEntries.ContainsKey($key)) {
            throw "Duplicate checksum entry: $pathText"
        }

        if (-not $expectedByPath.ContainsKey($key)) {
            if (Test-Path -LiteralPath $targetPath) {
                $actualExternalHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $targetPath).Hash.ToLowerInvariant()
                if ($actualExternalHash -ne $expectedHash) {
                    throw "Checksum mismatch for $pathText. Expected $expectedHash, got $actualExternalHash."
                }
            }

            $seenEntries[$key] = $true
            continue
        }

        if (-not (Test-Path -LiteralPath $targetPath)) {
            throw "Checksum target was not found: $pathText"
        }

        $actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $targetPath).Hash.ToLowerInvariant()
        if ($actualHash -ne $expectedHash) {
            throw "Checksum mismatch for $pathText. Expected $expectedHash, got $actualHash."
        }

        $seenPackageFiles[$key] = $true
        $seenEntries[$key] = $true
    }

    foreach ($expectedPath in $expectedByPath.Keys) {
        if (-not $seenPackageFiles.ContainsKey($expectedPath)) {
            throw "SHA256 checksums missing package artifact: $($expectedByPath[$expectedPath])"
        }
    }
}

function Invoke-UpgradeGuard {
    param(
        [Parameter(Mandatory)]
        [string]$SafeFileUndoExe
    )

    & $SafeFileUndoExe --can-upgrade
    if ($LASTEXITCODE -ne 0) {
        throw "Safe File Undo has active transactions. Close Safe File Undo after the active operation completes, then run the installer again."
    }
}

function Stop-InstalledSafeOpsProcesses {
    param(
        [Parameter(Mandatory)]
        [string]$Root
    )

    if (-not (Test-Path -LiteralPath $Root)) {
        return
    }

    $rootPath = [System.IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    $processes = @(Get-Process "Safe File Undo","Safe File Undo.App","Safe File Undo.Desktop",SafeOps,SafeOps.App,SafeOps.Desktop -ErrorAction SilentlyContinue | Where-Object {
        try {
            -not [string]::IsNullOrWhiteSpace($_.Path) -and
                [System.IO.Path]::GetFullPath($_.Path).StartsWith($rootPath, [StringComparison]::OrdinalIgnoreCase)
        }
        catch {
            $false
        }
    })

    foreach ($process in $processes) {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    }

    foreach ($process in $processes) {
        try {
            [void]$process.WaitForExit(5000)
        }
        catch {
        }
    }
}

function Stop-SafeOpsTrayProcesses {
    $processes = @(Get-Process "Safe File Undo.App","Safe File Undo.Desktop",SafeOps.App,SafeOps.Desktop -ErrorAction SilentlyContinue)

    foreach ($process in $processes) {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    }

    foreach ($process in $processes) {
        try {
            [void]$process.WaitForExit(5000)
        }
        catch {
        }
    }
}

function Remove-SafeOpsPathWithRetry {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [int]$Attempts = 8,

        [int]$DelayMilliseconds = 500
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        return $true
    }

    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
            return $true
        }
        catch {
            if ($attempt -eq $Attempts) {
                return $false
            }

            Start-Sleep -Milliseconds $DelayMilliseconds
        }
    }

    return $false
}

function Move-SafeOpsInstallRootAside {
    param(
        [Parameter(Mandatory)]
        [string]$Root
    )

    if (-not (Test-Path -LiteralPath $Root)) {
        return $null
    }

    $parent = Split-Path -Parent $Root
    $leaf = Split-Path -Leaf $Root
    for ($attempt = 1; $attempt -le 8; $attempt++) {
        $staleRoot = Join-Path $parent "$leaf.old-$([guid]::NewGuid().ToString("N"))"
        try {
            Move-Item -LiteralPath $Root -Destination $staleRoot -ErrorAction Stop
            return $staleRoot
        }
        catch {
            if ($attempt -eq 8) {
                throw "Safe File Undo setup could not replace the existing install folder because Windows is still holding it: $($_.Exception.Message)"
            }

            Start-Sleep -Milliseconds 500
        }
    }

    return $null
}

function Invoke-ExistingUninstall {
    param(
        [Parameter(Mandatory)]
        [string]$Root,

        [Parameter(Mandatory)]
        [string]$ClassesRoot,

        [Parameter(Mandatory)]
        [string]$RunRoot,

        [Parameter(Mandatory)]
        [string]$ProgramsRoot
    )

    $existingTools = Join-Path $Root "tools"
    $existingUninstall = Join-Path $existingTools "uninstall.ps1"
    if (Test-Path -LiteralPath $existingUninstall) {
        & $existingUninstall `
            -InstallRoot $Root `
            -RegistryRoot $ClassesRoot `
            -StartupRegistryRoot $RunRoot `
            -StartMenuProgramsRoot $ProgramsRoot `
            -KeepFiles
        if ($LASTEXITCODE -ne 0) {
            throw "Existing Safe File Undo uninstall failed with exit code $LASTEXITCODE."
        }
    }
    else {
        $shortcutPath = Join-Path $ProgramsRoot "Safe File Undo.lnk"
        if (Test-Path -LiteralPath $shortcutPath) {
            Remove-Item -LiteralPath $shortcutPath -Force
        }
    }
}

function Remove-LegacySafeOpsState {
    param(
        [Parameter(Mandatory)]
        [string]$ClassesRoot,

        [Parameter(Mandatory)]
        [string]$RunRoot,

        [Parameter(Mandatory)]
        [string]$ProgramsRoot,

        [Parameter(Mandatory)]
        [string]$CurrentInstallRoot
    )

    Get-AppxPackage SafeOps | Remove-AppxPackage -ErrorAction SilentlyContinue

    foreach ($path in @(
        (Join-Path $ClassesRoot "*\shell\SafeOps"),
        (Join-Path $ClassesRoot "Directory\shell\SafeOps"),
        (Join-Path $ClassesRoot "Directory\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $ClassesRoot "*\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $ClassesRoot "AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $ClassesRoot "safeops")
    )) {
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    if (Test-Path -LiteralPath $RunRoot) {
        Remove-ItemProperty -Path $RunRoot -Name "SafeOps" -ErrorAction SilentlyContinue
    }

    foreach ($shortcut in @(
        (Join-Path $ProgramsRoot "SafeOps.lnk"),
        (Join-Path $ProgramsRoot "Safe File Undo.lnk")
    )) {
        if (Test-Path -LiteralPath $shortcut) {
            Remove-Item -LiteralPath $shortcut -Force -ErrorAction SilentlyContinue
        }
    }

    $legacyManifestRoot = Join-Path $env:LOCALAPPDATA "SafeOps\ExplorerManifests"
    if (Test-Path -LiteralPath $legacyManifestRoot) {
        Remove-Item -LiteralPath $legacyManifestRoot -Recurse -Force -ErrorAction SilentlyContinue
    }

    $legacyInstallRoot = Join-Path $env:LOCALAPPDATA "Programs\SafeOps"
    if ((Test-Path -LiteralPath $legacyInstallRoot) -and
        -not ([System.IO.Path]::GetFullPath($legacyInstallRoot).Equals([System.IO.Path]::GetFullPath($CurrentInstallRoot), [StringComparison]::OrdinalIgnoreCase))) {
        Stop-InstalledSafeOpsProcesses -Root $legacyInstallRoot
        [void](Remove-SafeOpsPathWithRetry -Path $legacyInstallRoot -Attempts 3 -DelayMilliseconds 250)
    }
}

function New-SafeOpsShortcut {
    param(
        [Parameter(Mandatory)]
        [string]$SafeOpsDesktopExe,

        [Parameter(Mandatory)]
        [string]$ProgramsRoot
    )

    New-Item -ItemType Directory -Path $ProgramsRoot -Force | Out-Null
    $shortcutPath = Join-Path $ProgramsRoot "Safe File Undo.lnk"
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $SafeOpsDesktopExe
    $shortcut.Arguments = "--tray-ui"
    $shortcut.WorkingDirectory = Split-Path -Parent $SafeOpsDesktopExe
    $shortcut.IconLocation = "$SafeOpsDesktopExe,0"
    $shortcut.Save()
}

function Assert-SparsePackageTrusted {
    param(
        [Parameter(Mandatory)]
        [string]$Path
    )

    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne "Valid") {
        throw "Sparse package registration requires a trusted signed MSIX. Use Safe File Undo Setup.exe without --register-sparse-package for the no-paid-signing install path. MSIX signature status: $($signature.Status)."
    }
}

if ([string]::IsNullOrWhiteSpace($PackageRoot)) {
    $PackageRoot = Split-Path -Parent $PSScriptRoot
}

$packageRootPath = Resolve-Path $PackageRoot
$safeOpsExe = Join-Path $packageRootPath "Safe File Undo.exe"
$desktopExe = Join-Path $packageRootPath "Safe File Undo.Desktop.exe"
$shellDll = Join-Path $packageRootPath "Safe File Undo.ShellExt.dll"
foreach ($required in @($safeOpsExe, $desktopExe, $shellDll)) {
    if (-not (Test-Path $required)) {
        throw "Required Safe File Undo package file was not found: $required"
    }
}

Assert-PackageManifest -Root $packageRootPath
Test-PackageChecksums -Root $packageRootPath
if (-not $AllowUnsigned) {
    Test-PackageSignatures -Root $packageRootPath
}
$sourceManifest = Get-Content -Raw -LiteralPath (Join-Path $packageRootPath "PACKAGE_MANIFEST.json") | ConvertFrom-Json

Write-Host "Cleaning previous Safe File Undo registrations..."
Remove-LegacySafeOpsState `
    -ClassesRoot $RegistryRoot `
    -RunRoot $StartupRegistryRoot `
    -ProgramsRoot $StartMenuProgramsRoot `
    -CurrentInstallRoot $InstallRoot

$existingExe = Join-Path $InstallRoot "Safe File Undo.exe"
if (Test-Path $existingExe) {
    Invoke-UpgradeGuard -SafeFileUndoExe $existingExe
}

if (Test-Path -LiteralPath $InstallRoot) {
    Write-Host "Stopping old Safe File Undo..."
    Stop-InstalledSafeOpsProcesses -Root $InstallRoot
    Write-Host "Refreshing Safe File Undo registrations..."
    Invoke-ExistingUninstall `
        -Root $InstallRoot `
        -ClassesRoot $RegistryRoot `
        -RunRoot $StartupRegistryRoot `
        -ProgramsRoot $StartMenuProgramsRoot
    Stop-InstalledSafeOpsProcesses -Root $InstallRoot
}

$installParent = Split-Path -Parent $InstallRoot
New-Item -ItemType Directory -Path $installParent -Force | Out-Null
$stagingRoot = "$InstallRoot.installing"
if (Test-Path -LiteralPath $stagingRoot) {
    if (-not (Remove-SafeOpsPathWithRetry -Path $stagingRoot)) {
        throw "Safe File Undo setup could not clear the previous staging folder: $stagingRoot"
    }
}

New-Item -ItemType Directory -Path $stagingRoot -Force | Out-Null
Write-Host "Copying new Safe File Undo files..."
Copy-Item -Path (Join-Path $packageRootPath "*") -Destination $stagingRoot -Recurse -Force

$staleRoot = $null
try {
    if (Test-Path -LiteralPath $InstallRoot) {
        Write-Host "Removing old Safe File Undo files..."
        if (-not (Remove-SafeOpsPathWithRetry -Path $InstallRoot)) {
            Write-Host "Old Safe File Undo files are locked; moving old install aside..."
            $staleRoot = Move-SafeOpsInstallRootAside -Root $InstallRoot
        }
    }

    Write-Host "Activating refreshed Safe File Undo install..."
    Move-Item -LiteralPath $stagingRoot -Destination $InstallRoot
}
catch {
    if (Test-Path -LiteralPath $stagingRoot) {
        [void](Remove-SafeOpsPathWithRetry -Path $stagingRoot -Attempts 3 -DelayMilliseconds 250)
    }

    throw
}

$installedExe = Join-Path $InstallRoot "Safe File Undo.exe"
$installedDesktopExe = Join-Path $InstallRoot "Safe File Undo.Desktop.exe"
$installedTools = Join-Path $InstallRoot "tools"
$installedManifestPath = Join-Path $InstallRoot "PACKAGE_MANIFEST.json"
if (-not (Test-Path -LiteralPath $installedManifestPath)) {
    throw "Safe File Undo install did not copy PACKAGE_MANIFEST.json."
}

$installedManifest = Get-Content -Raw -LiteralPath $installedManifestPath | ConvertFrom-Json
if ($installedManifest.commit -ne $sourceManifest.commit -or
    $installedManifest.builtAtUtc -ne $sourceManifest.builtAtUtc) {
    throw "Safe File Undo install copied a stale or mismatched package. Source commit=$($sourceManifest.commit) builtAt=$($sourceManifest.builtAtUtc); installed commit=$($installedManifest.commit) builtAt=$($installedManifest.builtAtUtc)."
}

& (Join-Path $installedTools "dev-unregister-shell.ps1") -RegistryRoot $RegistryRoot

& (Join-Path $installedTools "register-protocol.ps1") `
    -SafeFileUndoExe $installedExe `
    -RegistryRoot $RegistryRoot

if (-not $NoStartup) {
    & (Join-Path $installedTools "register-startup.ps1") `
        -SafeFileUndoExe $installedDesktopExe `
        -RegistryRoot $StartupRegistryRoot
}

New-SafeOpsShortcut -SafeOpsDesktopExe $installedDesktopExe -ProgramsRoot $StartMenuProgramsRoot

if ($RegisterSparsePackage) {
    $sparsePackage = Join-Path $InstallRoot "Safe File Undo.Sparse.msix"
    if (-not (Test-Path $sparsePackage)) {
        throw "Safe File Undo sparse package was not found: $sparsePackage"
    }

    Assert-SparsePackageTrusted -Path $sparsePackage
    Add-AppxPackage -Path $sparsePackage -ExternalLocation $InstallRoot
}

$receipt = [ordered]@{
    name = "Safe File Undo"
    installRoot = $InstallRoot
    installedAtUtc = (Get-Date).ToUniversalTime().ToString("O")
    startupRegistered = -not $NoStartup
}
$receipt | ConvertTo-Json | Set-Content -Path (Join-Path $InstallRoot "INSTALL_RECEIPT.json")

if (-not $NoLaunch) {
    Stop-SafeOpsTrayProcesses

    $previousInstanceSuffix = [Environment]::GetEnvironmentVariable("SAFEOPS_INSTANCE_SUFFIX", "Process")
    if (-not [string]::IsNullOrWhiteSpace($InstanceSuffix)) {
        [Environment]::SetEnvironmentVariable("SAFEOPS_INSTANCE_SUFFIX", $InstanceSuffix, "Process")
    }

    try {
        $trayProcess = Start-Process -FilePath $installedDesktopExe -ArgumentList @("--tray-ui") -WorkingDirectory $InstallRoot -PassThru
    }
    finally {
        if (-not [string]::IsNullOrWhiteSpace($InstanceSuffix)) {
            [Environment]::SetEnvironmentVariable("SAFEOPS_INSTANCE_SUFFIX", $previousInstanceSuffix, "Process")
        }
    }

    Start-Sleep -Milliseconds 1500
    try {
        $trayProcess.Refresh()
    }
    catch {
    }

    if ($trayProcess.HasExited) {
        throw "Safe File Undo tray exited immediately after install with exit code $($trayProcess.ExitCode). Ctrl+Z protection is not running."
    }

    Write-Host "Safe File Undo tray started."
}

if (-not [string]::IsNullOrWhiteSpace($staleRoot) -and (Test-Path -LiteralPath $staleRoot)) {
    if (Remove-SafeOpsPathWithRetry -Path $staleRoot -Attempts 3 -DelayMilliseconds 250) {
        Write-Host "Removed old Safe File Undo files."
    }
    else {
        Write-Host "Old locked Safe File Undo files were moved aside for later cleanup: $staleRoot"
    }
}

Write-Host "Safe File Undo installed."
Write-Host "InstallRoot: $InstallRoot"
