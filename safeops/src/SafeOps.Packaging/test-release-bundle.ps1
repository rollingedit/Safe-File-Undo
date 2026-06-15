[CmdletBinding()]
param(
    [string]$BundlePath = "artifacts\Safe File Undo-win-x64-local-release.zip"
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
$setupPath = Join-Path (Split-Path -Parent $bundleFullPath) "Safe File Undo Setup.exe"
$setupChecksumPath = "$setupPath.sha256"
$setupProject = Join-Path $repoRoot "safeops\src\SafeOps.Setup\SafeOps.Setup.csproj"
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
    throw "Safe File Undo one-file setup executable was not found: $setupPath"
}
if (-not (Test-Path -LiteralPath $setupChecksumPath)) {
    throw "Safe File Undo setup checksum was not found: $setupChecksumPath"
}

[xml]$setupProjectXml = Get-Content -Raw -LiteralPath $setupProject
$setupProperties = $setupProjectXml.Project.PropertyGroup | Select-Object -First 1
if ($setupProperties.OutputType -ne "WinExe" -or
    $setupProperties.PublishSingleFile -ne "true" -or
    $setupProperties.SelfContained -ne "true" -or
    $setupProperties.IncludeNativeLibrariesForSelfExtract -ne "true") {
    throw "Safe File Undo setup must remain a self-contained single-file WinExe so users never see a raw .NET runtime-required prompt."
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
    throw "Safe File Undo setup executable does not expose an associated icon: $setupPath"
}
$setupIcon.Dispose()

$setupUiSelfTest = Start-Process `
    -FilePath $setupPath `
    -ArgumentList @("--self-test-progress-ui") `
    -Wait `
    -PassThru
if ($setupUiSelfTest.ExitCode -ne 0) {
    throw "Safe File Undo Setup.exe progress UI self-test failed with exit code $($setupUiSelfTest.ExitCode)."
}

$setupMaintenanceSelfTest = Start-Process `
    -FilePath $setupPath `
    -ArgumentList @("--self-test-maintenance-actions") `
    -Wait `
    -PassThru
if ($setupMaintenanceSelfTest.ExitCode -ne 0) {
    throw "Safe File Undo Setup.exe maintenance action self-test failed with exit code $($setupMaintenanceSelfTest.ExitCode)."
}

$archive = [System.IO.Compression.ZipFile]::OpenRead($bundleFullPath)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('/', '\') })
}
finally {
    $archive.Dispose()
}

$requiredEntries = @(
    "Safe File Undo-win-x64\Safe File Undo.exe",
    "Safe File Undo-win-x64\Safe File Undo.Desktop.exe",
    "Safe File Undo-win-x64\Safe File Undo.ShellExt.dll",
    "Safe File Undo-win-x64\Safe File Undo.ico",
    "Safe File Undo-win-x64\PACKAGE_MANIFEST.json",
    "Safe File Undo-win-x64\RELEASE_NOTES.txt",
    "Safe File Undo-win-x64\tools\install.ps1",
    "Safe File Undo-win-x64\tools\uninstall.ps1",
    "Safe File Undo-win-x64\docs\privacy.md",
    "SHA256SUMS.txt",
    "Safe File Undo-win-x64-symbols.zip",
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

    $extractedPackageRoot = Join-Path $extractRoot "Safe File Undo-win-x64"
    $installScript = Join-Path $extractedPackageRoot "tools\install.ps1"
    $uninstallScript = Join-Path $extractedPackageRoot "tools\uninstall.ps1"
    $safeOpsExe = Join-Path $installRoot "Safe File Undo.exe"
    $safeOpsIcon = Join-Path $extractedPackageRoot "Safe File Undo.ico"
    $releaseNotes = Get-Content -Raw -Path (Join-Path $extractedPackageRoot "RELEASE_NOTES.txt")
    $localReleaseReadme = Get-Content -Raw -Path (Join-Path $extractRoot "LOCAL_RELEASE_README.txt")
    foreach ($releaseText in @($releaseNotes, $localReleaseReadme)) {
        if ($releaseText.IndexOf("not ready for user audit", [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            throw "Release notes contain stale not-ready-for-user-audit wording."
        }

        if ($releaseText.IndexOf("Current automated release gates have passed; user manual audit and push approval are still required.", [StringComparison]::Ordinal) -lt 0) {
            throw "Release notes do not describe the current manual-audit approval status."
        }

        if ($releaseText.IndexOf("Active Explorer undo with no exact Safe File Undo record is a tracking miss, not a shippable fallback.", [StringComparison]::Ordinal) -lt 0) {
            throw "Release notes do not preserve the strict Ctrl+Z tracking-miss contract."
        }
    }

    if (-not (Test-Path -LiteralPath $safeOpsIcon)) {
        throw "Extracted release package is missing Safe File Undo.ico"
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
        throw "Extracted release bundle installer did not copy Safe File Undo.exe to $installRoot"
    }

    & $safeOpsExe --self-test-launch
    if ($LASTEXITCODE -ne 0) {
        throw "Installed Safe File Undo launch smoke failed with exit code $LASTEXITCODE."
    }

    & $safeOpsExe --self-test-single-instance
    if ($LASTEXITCODE -ne 0) {
        throw "Installed Safe File Undo single-instance smoke failed with exit code $LASTEXITCODE."
    }

    & $safeOpsExe --self-test-owned-explorer-operation
    if ($LASTEXITCODE -ne 0) {
        throw "Installed Safe File Undo owned Explorer operation smoke failed with exit code $LASTEXITCODE."
    }

    Invoke-WithEnvironment -Environment $instanceEnvironment -Command { & $safeOpsExe --ui --self-test-explorer-ctrl-z-ui }
    if ($LASTEXITCODE -ne 0) {
        throw "Installed Safe File Undo Explorer Ctrl+Z UI smoke failed with exit code $LASTEXITCODE."
    }

    & $uninstallScript `
        -InstallRoot $installRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot

    if (Test-Path -LiteralPath $installRoot) {
        throw "Extracted release bundle uninstaller left install root behind: $installRoot"
    }

    $setupProcess = Start-Process `
        -FilePath $setupPath `
        -ArgumentList @(
            "--quiet",
            "--install-root", $setupInstallRoot,
            "--registry-root", $setupRegistryRoot,
            "--startup-registry-root", $setupStartupRegistryRoot,
            "--start-menu-programs-root", $setupStartMenuProgramsRoot
        ) `
        -Wait `
        -PassThru
    if ($setupProcess.ExitCode -ne 0) {
        throw "Safe File Undo Setup.exe failed with exit code $($setupProcess.ExitCode)."
    }

    $setupInstalledExe = Join-Path $setupInstallRoot "Safe File Undo.exe"
    $setupInstalledDesktopExe = Join-Path $setupInstallRoot "Safe File Undo.Desktop.exe"
    $setupInstalledManifestPath = Join-Path $setupInstallRoot "PACKAGE_MANIFEST.json"
    if (-not (Test-Path -LiteralPath $setupInstalledExe)) {
        throw "Safe File Undo Setup.exe did not install the broker executable to $setupInstallRoot"
    }
    if (-not (Test-Path -LiteralPath $setupInstalledManifestPath)) {
        throw "Safe File Undo Setup.exe did not install PACKAGE_MANIFEST.json to $setupInstallRoot"
    }

    $sourceManifest = Get-Content -Raw -LiteralPath (Join-Path $extractedPackageRoot "PACKAGE_MANIFEST.json") | ConvertFrom-Json
    $setupInstalledManifest = Get-Content -Raw -LiteralPath $setupInstalledManifestPath | ConvertFrom-Json
    if ($setupInstalledManifest.commit -ne $sourceManifest.commit -or
        $setupInstalledManifest.builtAtUtc -ne $sourceManifest.builtAtUtc) {
        throw "Safe File Undo Setup.exe installed stale payload metadata. Source commit=$($sourceManifest.commit) builtAt=$($sourceManifest.builtAtUtc); installed commit=$($setupInstalledManifest.commit) builtAt=$($setupInstalledManifest.builtAtUtc)."
    }

    $setupStaleFile = Join-Path $setupInstallRoot "stale-old-setup-build.txt"
    Set-Content -Path $setupStaleFile -Value "stale setup install content"
    $setupTray = Start-Process -FilePath $setupInstalledDesktopExe -ArgumentList @("--tray-ui") -WorkingDirectory $setupInstallRoot -PassThru
    Start-Sleep -Milliseconds 750

    $setupRefreshProcess = Start-Process `
        -FilePath $setupPath `
        -ArgumentList @(
            "--quiet",
            "--install-root", $setupInstallRoot,
            "--registry-root", $setupRegistryRoot,
            "--startup-registry-root", $setupStartupRegistryRoot,
            "--start-menu-programs-root", $setupStartMenuProgramsRoot
        ) `
        -Wait `
        -PassThru
    if ($setupRefreshProcess.ExitCode -ne 0) {
        throw "Safe File Undo Setup.exe refresh install failed with exit code $($setupRefreshProcess.ExitCode)."
    }

    try {
        $setupTray.Refresh()
        if (-not $setupTray.HasExited) {
            throw "Safe File Undo Setup.exe refresh install did not stop the previous tray process."
        }
    }
    catch [System.InvalidOperationException] {
    }

    if (Test-Path -LiteralPath $setupStaleFile) {
        throw "Safe File Undo Setup.exe refresh install left stale installed content behind: $setupStaleFile"
    }

    if (-not (Test-Path -LiteralPath $setupInstalledExe)) {
        throw "Safe File Undo Setup.exe refresh install did not leave the broker executable installed at $setupInstallRoot"
    }

    $setupInstalledManifest = Get-Content -Raw -LiteralPath $setupInstalledManifestPath | ConvertFrom-Json
    if ($setupInstalledManifest.commit -ne $sourceManifest.commit -or
        $setupInstalledManifest.builtAtUtc -ne $sourceManifest.builtAtUtc) {
        throw "Safe File Undo Setup.exe refresh install installed stale payload metadata. Source commit=$($sourceManifest.commit) builtAt=$($sourceManifest.builtAtUtc); installed commit=$($setupInstalledManifest.commit) builtAt=$($setupInstalledManifest.builtAtUtc)."
    }

    Invoke-WithEnvironment -Environment $instanceEnvironment -Command { & $setupInstalledExe --ui --self-test-explorer-ctrl-z-ui }
    if ($LASTEXITCODE -ne 0) {
        throw "Safe File Undo Setup.exe installed app failed Explorer Ctrl+Z UI smoke with exit code $LASTEXITCODE."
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

Write-Host "Safe File Undo local release bundle validation passed."
Write-Host "Bundle: $bundleFullPath"
