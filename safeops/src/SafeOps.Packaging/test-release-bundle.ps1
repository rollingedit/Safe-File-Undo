[CmdletBinding()]
param(
    [string]$BundlePath = "artifacts\SafeOps-win-x64-local-release.zip"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")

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
$testRoot = Join-Path $env:TEMP ("SafeOpsReleaseBundleTest-" + [guid]::NewGuid().ToString("N"))
$extractRoot = Join-Path $testRoot "Extracted"
$installRoot = Join-Path $testRoot "InstallRoot"
$registryRoot = "HKCU:\Software\Classes\SafeOpsReleaseBundleTest-$([guid]::NewGuid().ToString("N"))"
$startupRegistryRoot = "HKCU:\Software\SafeOpsReleaseBundleStartupTest-$([guid]::NewGuid().ToString("N"))\Run"
$startMenuProgramsRoot = Join-Path $testRoot "StartMenu"

if (-not (Test-Path -LiteralPath $bundleChecksumPath)) {
    throw "Bundle checksum was not found: $bundleChecksumPath"
}

$expectedLine = Get-Content -Path $bundleChecksumPath -TotalCount 1
$expectedHash = ($expectedLine -split '\s+')[0]
$actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $bundleFullPath).Hash.ToLowerInvariant()
if (-not [string]::Equals($expectedHash, $actualHash, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Bundle checksum mismatch for $bundleFullPath"
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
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

    & $installScript `
        -PackageRoot $extractedPackageRoot `
        -InstallRoot $installRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot `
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

    & $safeOpsExe --ui --self-test-desktop-layout
    if ($LASTEXITCODE -ne 0) {
        throw "Installed SafeOps desktop layout smoke failed with exit code $LASTEXITCODE."
    }

    & $safeOpsExe --ui --self-test-notification-undo-ui
    if ($LASTEXITCODE -ne 0) {
        throw "Installed SafeOps notification undo UI smoke failed with exit code $LASTEXITCODE."
    }

    & $uninstallScript `
        -InstallRoot $installRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot

    if (Test-Path -LiteralPath $installRoot) {
        throw "Extracted release bundle uninstaller left install root behind: $installRoot"
    }
}
finally {
    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }

    if (Test-Path $registryRoot) {
        Remove-Item -Path $registryRoot -Recurse -Force
    }

    $startupRoot = Split-Path -Parent $startupRegistryRoot
    if (Test-Path $startupRoot) {
        Remove-Item -Path $startupRoot -Recurse -Force
    }
}

Write-Host "SafeOps local release bundle validation passed."
Write-Host "Bundle: $bundleFullPath"
