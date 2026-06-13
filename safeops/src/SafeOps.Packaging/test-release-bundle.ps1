[CmdletBinding()]
param(
    [string]$BundlePath = "artifacts\SafeOps-win-x64-local-release.zip"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Resolve-InputPath {
    param(
        [Parameter(Mandatory)]
        [string]$Path
    )

    if ([System.IO.Path]::IsPathRooted($Path)) {
        return (Resolve-Path $Path).Path
    }

    return (Resolve-Path (Join-Path $repoRoot $Path)).Path
}

$bundleFullPath = Resolve-InputPath $BundlePath
$bundleChecksumPath = "$bundleFullPath.sha256"
$setupPath = Join-Path (Split-Path -Parent $bundleFullPath) "SafeOpsSetup.exe"
$setupChecksumPath = "$setupPath.sha256"
$testRoot = Join-Path $env:TEMP ("SafeOpsReleaseBundleTest-" + [guid]::NewGuid().ToString("N"))
$extractRoot = Join-Path $testRoot "Extracted"
$installRoot = Join-Path $testRoot "InstallRoot"
$setupInstallRoot = Join-Path $testRoot "SetupInstallRoot"
$registryRoot = "HKCU:\Software\Classes\SafeOpsReleaseBundleTest-$([guid]::NewGuid().ToString("N"))"
$setupRegistryRoot = "HKCU:\Software\Classes\SafeOpsSetupTest-$([guid]::NewGuid().ToString("N"))"
$startupRegistryRoot = "HKCU:\Software\SafeOpsReleaseBundleStartupTest-$([guid]::NewGuid().ToString("N"))\Run"
$setupStartupRegistryRoot = "HKCU:\Software\SafeOpsSetupStartupTest-$([guid]::NewGuid().ToString("N"))\Run"
$startMenuProgramsRoot = Join-Path $testRoot "StartMenu"
$setupStartMenuProgramsRoot = Join-Path $testRoot "SetupStartMenu"
$instanceEnvironment = @{
    "SAFEOPS_INSTANCE_SUFFIX" = ".ReleaseBundleTest-$([guid]::NewGuid().ToString("N"))"
}

function Invoke-WithEnvironment {
    param(
        [Parameter(Mandatory)]
        [scriptblock]$Command,

        [Parameter(Mandatory)]
        [hashtable]$Environment
    )

    $previousValues = @{}
    foreach ($key in $Environment.Keys) {
        $previousValues[$key] = [Environment]::GetEnvironmentVariable($key, "Process")
        [Environment]::SetEnvironmentVariable($key, $Environment[$key], "Process")
    }

    try {
        & $Command
    }
    finally {
        foreach ($key in $Environment.Keys) {
            [Environment]::SetEnvironmentVariable($key, $previousValues[$key], "Process")
        }
    }
}

if (-not (Test-Path -LiteralPath $bundleChecksumPath)) {
    throw "Bundle checksum was not found: $bundleChecksumPath"
}
if (-not (Test-Path -LiteralPath $setupPath)) {
    throw "SafeOps one-file setup executable was not found: $setupPath"
}
if (-not (Test-Path -LiteralPath $setupChecksumPath)) {
    throw "SafeOps setup checksum was not found: $setupChecksumPath"
}

$expectedLine = Get-Content -Path $bundleChecksumPath -TotalCount 1
$expectedHash = ($expectedLine -split '\s+')[0]
$actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $bundleFullPath).Hash.ToLowerInvariant()
if (-not [string]::Equals($expectedHash, $actualHash, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Bundle checksum mismatch for $bundleFullPath"
}

$expectedSetupLine = Get-Content -Path $setupChecksumPath -TotalCount 1
$expectedSetupHash = ($expectedSetupLine -split '\s+')[0]
$actualSetupHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $setupPath).Hash.ToLowerInvariant()
if (-not [string]::Equals($expectedSetupHash, $actualSetupHash, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Setup checksum mismatch for $setupPath"
}

$setupIcon = [System.Drawing.Icon]::ExtractAssociatedIcon($setupPath)
if ($null -eq $setupIcon) {
    throw "SafeOps setup executable does not expose an associated icon: $setupPath"
}
$setupIcon.Dispose()

$archive = [System.IO.Compression.ZipFile]::OpenRead($bundleFullPath)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('/', '\') })
}
finally {
    $archive.Dispose()
}

$requiredEntries = @(
    "SafeOps-win-x64\SafeOps.exe",
    "SafeOps-win-x64\SafeOps.Desktop.exe",
    "SafeOps-win-x64\SafeOps.ShellExt.dll",
    "SafeOps-win-x64\SafeOps.ico",
    "SafeOps-win-x64\PACKAGE_MANIFEST.json",
    "SafeOps-win-x64\RELEASE_NOTES.txt",
    "SafeOps-win-x64\tools\install.ps1",
    "SafeOps-win-x64\tools\uninstall.ps1",
    "SafeOps-win-x64\docs\privacy.md",
    "SHA256SUMS.txt",
    "SafeOps-win-x64-symbols.zip",
    "LOCAL_RELEASE_README.txt"
)

foreach ($entry in $requiredEntries) {
    if ($entries -notcontains $entry) {
        throw "Release bundle is missing required entry: $entry"
    }
}

try {
    New-Item -ItemType Directory -Path $extractRoot -Force | Out-Null
    [System.IO.Compression.ZipFile]::ExtractToDirectory($bundleFullPath, $extractRoot)

    $extractedPackageRoot = Join-Path $extractRoot "SafeOps-win-x64"
    $installScript = Join-Path $extractedPackageRoot "tools\install.ps1"
    $uninstallScript = Join-Path $extractedPackageRoot "tools\uninstall.ps1"
    $safeOpsExe = Join-Path $installRoot "SafeOps.exe"
    $safeOpsIcon = Join-Path $extractedPackageRoot "SafeOps.ico"
    if (-not (Test-Path -LiteralPath $safeOpsIcon)) {
        throw "Extracted release package is missing SafeOps.ico"
    }

    & $installScript `
        -PackageRoot $extractedPackageRoot `
        -InstallRoot $installRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot `
        -NoLaunch `
        -AllowUnsigned

    if (-not (Test-Path -LiteralPath $safeOpsExe)) {
        throw "Extracted release bundle installer did not copy SafeOps.exe to $installRoot"
    }

    & $safeOpsExe --self-test-launch
    if ($LASTEXITCODE -ne 0) {
        throw "Installed SafeOps launch smoke failed with exit code $LASTEXITCODE."
    }

    & $safeOpsExe --self-test-single-instance
    if ($LASTEXITCODE -ne 0) {
        throw "Installed SafeOps single-instance smoke failed with exit code $LASTEXITCODE."
    }

    & $safeOpsExe --self-test-owned-explorer-operation
    if ($LASTEXITCODE -ne 0) {
        throw "Installed SafeOps owned Explorer operation smoke failed with exit code $LASTEXITCODE."
    }

    Invoke-WithEnvironment -Environment $instanceEnvironment -Command { & $safeOpsExe --ui --self-test-desktop-layout }
    if ($LASTEXITCODE -ne 0) {
        throw "Installed SafeOps desktop layout smoke failed with exit code $LASTEXITCODE."
    }

    Invoke-WithEnvironment -Environment $instanceEnvironment -Command { & $safeOpsExe --ui --self-test-notification-undo-ui }
    if ($LASTEXITCODE -ne 0) {
        throw "Installed SafeOps notification undo UI smoke failed with exit code $LASTEXITCODE."
    }

    Invoke-WithEnvironment -Environment $instanceEnvironment -Command { & $safeOpsExe --ui --self-test-explorer-ctrl-z-ui }
    if ($LASTEXITCODE -ne 0) {
        throw "Installed SafeOps Explorer Ctrl+Z UI smoke failed with exit code $LASTEXITCODE."
    }

    & $uninstallScript `
        -InstallRoot $installRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot

    if (Test-Path -LiteralPath $installRoot) {
        throw "Extracted release bundle uninstaller left install root behind: $installRoot"
    }

    & $setupPath `
        --quiet `
        --install-root $setupInstallRoot `
        --registry-root $setupRegistryRoot `
        --startup-registry-root $setupStartupRegistryRoot `
        --start-menu-programs-root $setupStartMenuProgramsRoot
    if ($LASTEXITCODE -ne 0) {
        throw "SafeOpsSetup.exe failed with exit code $LASTEXITCODE."
    }

    $setupInstalledExe = Join-Path $setupInstallRoot "SafeOps.exe"
    if (-not (Test-Path -LiteralPath $setupInstalledExe)) {
        throw "SafeOpsSetup.exe did not install SafeOps.exe to $setupInstallRoot"
    }

    Invoke-WithEnvironment -Environment $instanceEnvironment -Command { & $setupInstalledExe --ui --self-test-explorer-ctrl-z-ui }
    if ($LASTEXITCODE -ne 0) {
        throw "SafeOpsSetup.exe installed app failed Explorer Ctrl+Z UI smoke with exit code $LASTEXITCODE."
    }
}
finally {
    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }

    if (Test-Path $registryRoot) {
        Remove-Item -Path $registryRoot -Recurse -Force
    }

    if (Test-Path $setupRegistryRoot) {
        Remove-Item -Path $setupRegistryRoot -Recurse -Force
    }

    $startupRoot = Split-Path -Parent $startupRegistryRoot
    if (Test-Path $startupRoot) {
        Remove-Item -Path $startupRoot -Recurse -Force
    }

    $setupStartupRoot = Split-Path -Parent $setupStartupRegistryRoot
    if (Test-Path $setupStartupRoot) {
        Remove-Item -Path $setupStartupRoot -Recurse -Force
    }
}

Write-Host "SafeOps local release bundle validation passed."
Write-Host "Bundle: $bundleFullPath"
