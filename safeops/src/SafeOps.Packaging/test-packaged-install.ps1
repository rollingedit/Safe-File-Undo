[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageRoot
)

$ErrorActionPreference = "Stop"

$packageRootPath = Resolve-Path $PackageRoot
$toolsRoot = Join-Path $packageRootPath "tools"
$releaseInstallScript = Join-Path $toolsRoot "install.ps1"
$releaseUninstallScript = Join-Path $toolsRoot "uninstall.ps1"
$installScript = Join-Path $toolsRoot "install-dev.ps1"
$uninstallScript = Join-Path $toolsRoot "uninstall-dev.ps1"
$packageManifest = Join-Path $packageRootPath "PACKAGE_MANIFEST.json"
$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$testRoot = Join-Path $env:TEMP "SafeOpsInstallTest-$([guid]::NewGuid().ToString("N"))"
$installRoot = Join-Path $testRoot "App"
$releaseInstallRoot = Join-Path $testRoot "ReleaseApp"
$dataRoot = Join-Path $testRoot "Data"
$dataSentinel = Join-Path $dataRoot "safeops.db"
$releaseDataRoot = Join-Path $testRoot "ReleaseData"
$releaseDataSentinel = Join-Path $releaseDataRoot "safeops.db"
$releasePayloadSentinel = Join-Path $releaseDataRoot "Payloads\payload-sentinel.txt"
$startMenuProgramsRoot = Join-Path $testRoot "StartMenu\Programs"
$toastShortcut = Join-Path $startMenuProgramsRoot "SafeOps.lnk"
$registryRoot = "HKCU:\Software\Classes\SafeOpsInstallTest-$([guid]::NewGuid().ToString("N"))"
$startupRegistryRoot = "HKCU:\Software\SafeOpsStartupTest-$([guid]::NewGuid().ToString("N"))\Run"
$releaseRegistryRoot = "HKCU:\Software\Classes\SafeOpsReleaseInstallTest-$([guid]::NewGuid().ToString("N"))"
$releaseStartupRegistryRoot = "HKCU:\Software\SafeOpsReleaseStartupTest-$([guid]::NewGuid().ToString("N"))\Run"
$instanceEnvironment = @{
    "SAFEOPS_INSTANCE_SUFFIX" = ".PackageInstallTest-$([guid]::NewGuid().ToString("N"))"
}

function Assert-RegistryValue {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Name,

        [Parameter(Mandatory)]
        [AllowEmptyString()]
        [string]$Expected
    )

    if (-not (Test-Path $Path)) {
        throw "Expected registry key was not found: $Path"
    }

    $actual = (Get-ItemProperty -Path $Path -Name $Name).$Name
    if ($actual -ne $Expected) {
        throw "Registry value mismatch for $Path [$Name]. Expected '$Expected', got '$actual'."
    }
}

function Invoke-InstalledSafeOps {
    param(
        [Parameter(Mandatory)]
        [string]$Exe,

        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Installed SafeOps command failed with exit code ${LASTEXITCODE}: $Exe $($Arguments -join ' ')"
    }
}

function Invoke-InstalledSafeOpsWithEnvironment {
    param(
        [Parameter(Mandatory)]
        [string]$Exe,

        [Parameter(Mandatory)]
        [string[]]$Arguments,

        [Parameter(Mandatory)]
        [hashtable]$Environment
    )

    $previousValues = @{}
    foreach ($key in $Environment.Keys) {
        $previousValues[$key] = [Environment]::GetEnvironmentVariable($key, "Process")
        [Environment]::SetEnvironmentVariable($key, $Environment[$key], "Process")
    }

    try {
        $output = & $Exe @Arguments 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "Installed SafeOps command failed with exit code ${LASTEXITCODE}: $Exe $($Arguments -join ' ')`n$($output -join [Environment]::NewLine)"
        }

        return ($output -join [Environment]::NewLine)
    }
    finally {
        foreach ($key in $Environment.Keys) {
            [Environment]::SetEnvironmentVariable($key, $previousValues[$key], "Process")
        }
    }
}

function Convert-HkcuPathToSubKey {
    param(
        [Parameter(Mandatory)]
        [string]$Path
    )

    if ($Path -notlike "HKCU:\*") {
        throw "Expected HKCU registry path: $Path"
    }

    return $Path.Substring("HKCU:\".Length)
}

function Invoke-ExpectedFailure {
    param(
        [Parameter(Mandatory)]
        [scriptblock]$Command,

        [Parameter(Mandatory)]
        [string]$ExpectedMessage
    )

    try {
        & $Command
    }
    catch {
        if ($_.Exception.Message -notlike "*$ExpectedMessage*") {
            throw "Expected failure containing '$ExpectedMessage', got '$($_.Exception.Message)'."
        }

        return
    }

    throw "Expected command to fail with message containing '$ExpectedMessage'."
}

if (-not (Test-Path $installScript)) {
    throw "Packaged install script was not found: $installScript"
}

if (-not (Test-Path $uninstallScript)) {
    throw "Packaged uninstall script was not found: $uninstallScript"
}

if (-not (Test-Path $releaseInstallScript)) {
    throw "Packaged installer script was not found: $releaseInstallScript"
}

if (-not (Test-Path $releaseUninstallScript)) {
    throw "Packaged uninstaller script was not found: $releaseUninstallScript"
}

if (-not (Test-Path $packageManifest)) {
    throw "Package manifest was not found: $packageManifest"
}

$manifest = Get-Content -Raw -Path $packageManifest | ConvertFrom-Json
if ($manifest.entryPoint -ne "SafeOps.exe" -or $manifest.desktopEntryPoint -ne "SafeOps.Desktop.exe" -or $manifest.shellExtension -ne "SafeOps.ShellExt.dll" -or $manifest.notificationProtocol -ne "safeops") {
    throw "Package manifest does not describe the expected SafeOps entry points."
}

if (-not (Test-Path (Join-Path $packageRootPath "SafeOps.Sparse.msix"))) {
    throw "Package did not include SafeOps sparse package."
}

foreach ($requiredFile in $manifest.requiredFiles) {
    $requiredPath = Join-Path $packageRootPath ($requiredFile -replace '/', [System.IO.Path]::DirectorySeparatorChar)
    if (-not (Test-Path $requiredPath)) {
        throw "Package manifest required file was not found: $requiredFile"
    }
}

try {
    New-Item -ItemType Directory -Path $dataRoot -Force | Out-Null
    Set-Content -Path $dataSentinel -Value "transaction data sentinel"
    New-Item -ItemType Directory -Path $startMenuProgramsRoot -Force | Out-Null
    Set-Content -Path $toastShortcut -Value "toast shortcut sentinel"

    & $installScript `
        -PackageRoot $packageRootPath `
        -InstallRoot $installRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot

    $installedExe = Join-Path $installRoot "SafeOps.exe"
    $installedDesktopExe = Join-Path $installRoot "SafeOps.Desktop.exe"
    $installedShellDll = Join-Path $installRoot "SafeOps.ShellExt.dll"
    $installedNotificationsDll = Join-Path $installRoot "SafeOps.Notifications.dll"
    if (-not (Test-Path $installedExe) -or -not (Test-Path $installedDesktopExe) -or -not (Test-Path $installedShellDll) -or -not (Test-Path $installedNotificationsDll)) {
        throw "Developer install did not copy required SafeOps binaries to $installRoot"
    }

    $installedPlatformDoc = Join-Path $installRoot "docs\platform.md"
    if (-not (Test-Path $installedPlatformDoc)) {
        throw "Developer install did not copy platform documentation to $installedPlatformDoc"
    }

    Invoke-InstalledSafeOps -Exe $installedExe -Arguments @("--self-test-launch")
    Invoke-InstalledSafeOps -Exe $installedExe -Arguments @("--self-test-single-instance")
    Invoke-InstalledSafeOps -Exe $installedExe -Arguments @("--self-test-owned-explorer-operation")
    Invoke-InstalledSafeOpsWithEnvironment -Exe $installedExe -Arguments @("--ui", "--self-test-desktop") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOpsWithEnvironment -Exe $installedExe -Arguments @("--ui", "--self-test-tray-ui") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOpsWithEnvironment -Exe $installedExe -Arguments @("--ui", "--self-test-notification-ui") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOpsWithEnvironment -Exe $installedExe -Arguments @("--ui", "--self-test-notification-undo-ui") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOpsWithEnvironment -Exe $installedExe -Arguments @("--ui", "--self-test-explorer-ctrl-z-ui") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOps -Exe $installedExe -Arguments @("--self-test-notification-actions")
    $desktopActivationManifest = Join-Path $testRoot "desktop-explorer-selection.txt"
    Set-Content -Path $desktopActivationManifest -Value @("C:\Temp\desktop-ui.txt")
    Invoke-InstalledSafeOpsWithEnvironment -Exe $installedExe -Arguments @("--ui", "--self-test-explorer-ui", "--manifest", $desktopActivationManifest) -Environment $instanceEnvironment | Out-Null
    if (Test-Path $desktopActivationManifest) {
        throw "Installed desktop UI did not consume Explorer activation manifest: $desktopActivationManifest"
    }

    $clsidRoot = Join-Path $registryRoot "CLSID\$clsid"
    $inproc = Join-Path $clsidRoot "InprocServer32"
    Assert-RegistryValue -Path $clsidRoot -Name "(default)" -Expected "SafeOps Explorer Command"
    Assert-RegistryValue -Path $inproc -Name "(default)" -Expected $installedShellDll
    Assert-RegistryValue -Path $inproc -Name "ThreadingModel" -Expected "Apartment"

    foreach ($target in @(
        (Join-Path $registryRoot "*\shell\SafeOps"),
        (Join-Path $registryRoot "Directory\shell\SafeOps")
    )) {
        Assert-RegistryValue -Path $target -Name "MUIVerb" -Expected "SafeOps..."
        Assert-RegistryValue -Path $target -Name "ExplorerCommandHandler" -Expected $clsid
        Assert-RegistryValue -Path $target -Name "SafeOpsExe" -Expected $installedExe
    }
    foreach ($copyHook in @(
        (Join-Path $registryRoot "Directory\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $registryRoot "*\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $registryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps")
    )) {
        Assert-RegistryValue -Path $copyHook -Name "(default)" -Expected $clsid
    }

    $protocolRoot = Join-Path $registryRoot "safeops"
    Assert-RegistryValue -Path $protocolRoot -Name "(default)" -Expected "URL:SafeOps"
    Assert-RegistryValue -Path $protocolRoot -Name "URL Protocol" -Expected ""
    Assert-RegistryValue -Path (Join-Path $protocolRoot "DefaultIcon") -Name "(default)" -Expected "`"$installedExe`",0"
    Assert-RegistryValue -Path (Join-Path $protocolRoot "shell\open\command") -Name "(default)" -Expected "`"$installedExe`" --ui --handle-notification `"%1`""

    Assert-RegistryValue -Path $startupRegistryRoot -Name "SafeOps" -Expected "`"$installedExe`" --ui --tray-ui"

    & $uninstallScript `
        -InstallRoot $installRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot
    if (Test-Path $installRoot) {
        throw "Developer uninstall left install root behind: $installRoot"
    }

    if (Test-Path $toastShortcut) {
        throw "Developer uninstall left toast shortcut behind: $toastShortcut"
    }

    if (-not (Test-Path $dataSentinel)) {
        throw "Developer install/uninstall removed data root sentinel: $dataSentinel"
    }

    $sentinelText = Get-Content -Raw -Path $dataSentinel
    if ($sentinelText.Trim() -ne "transaction data sentinel") {
        throw "Developer install/uninstall changed data root sentinel."
    }

    foreach ($removedPath in @(
        (Join-Path $registryRoot "*\shell\SafeOps"),
        (Join-Path $registryRoot "Directory\shell\SafeOps"),
        (Join-Path $registryRoot "Directory\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $registryRoot "*\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $registryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $registryRoot "CLSID\$clsid"),
        (Join-Path $registryRoot "safeops")
    )) {
        if (Test-Path $removedPath) {
            throw "Developer uninstall left registry key behind: $removedPath"
        }
    }

    if ((Test-Path $startupRegistryRoot) -and (Get-ItemProperty -Path $startupRegistryRoot -Name "SafeOps" -ErrorAction SilentlyContinue)) {
        throw "Developer uninstall left startup registration behind: $startupRegistryRoot"
    }

    $tamperedParent = Join-Path $testRoot "TamperedRelease"
    New-Item -ItemType Directory -Path $tamperedParent -Force | Out-Null
    Copy-Item -Path $packageRootPath -Destination $tamperedParent -Recurse -Force
    $tamperedRoot = Join-Path $tamperedParent (Split-Path -Leaf $packageRootPath)
    Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $packageRootPath) "SHA256SUMS.txt") -Destination (Join-Path $tamperedParent "SHA256SUMS.txt") -Force
    Add-Content -Path (Join-Path $tamperedRoot "RELEASE_NOTES.txt") -Value "tampered package content"
    Invoke-ExpectedFailure -ExpectedMessage "Checksum mismatch" -Command {
        & $releaseInstallScript `
            -PackageRoot $tamperedRoot `
            -InstallRoot (Join-Path $testRoot "TamperedInstall") `
            -RegistryRoot $releaseRegistryRoot `
            -StartupRegistryRoot $releaseStartupRegistryRoot `
            -StartMenuProgramsRoot $startMenuProgramsRoot `
            -NoLaunch `
            -AllowUnsigned
    }

    & $releaseInstallScript `
        -PackageRoot $packageRootPath `
        -InstallRoot $releaseInstallRoot `
        -RegistryRoot $releaseRegistryRoot `
        -StartupRegistryRoot $releaseStartupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot `
        -NoLaunch `
        -AllowUnsigned

    $releaseInstalledExe = Join-Path $releaseInstallRoot "SafeOps.exe"
    if (-not (Test-Path $releaseInstalledExe)) {
        throw "Installer did not copy SafeOps.exe to $releaseInstallRoot"
    }

    New-Item -ItemType Directory -Path (Split-Path -Parent $releasePayloadSentinel) -Force | Out-Null
    Set-Content -Path $releaseDataSentinel -Value "release transaction data sentinel"
    Set-Content -Path $releasePayloadSentinel -Value "release payload sentinel"

    Invoke-InstalledSafeOps -Exe $releaseInstalledExe -Arguments @("--can-upgrade")
    Invoke-InstalledSafeOps -Exe $releaseInstalledExe -Arguments @("--self-test-single-instance")
    Invoke-InstalledSafeOps -Exe $releaseInstalledExe -Arguments @("--self-test-owned-explorer-operation")
    Invoke-InstalledSafeOpsWithEnvironment -Exe $releaseInstalledExe -Arguments @("--ui", "--self-test-notification-ui") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOpsWithEnvironment -Exe $releaseInstalledExe -Arguments @("--ui", "--self-test-notification-undo-ui") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOpsWithEnvironment -Exe $releaseInstalledExe -Arguments @("--ui", "--self-test-explorer-ctrl-z-ui") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOpsWithEnvironment -Exe $releaseInstalledExe -Arguments @("--ui", "--self-test-desktop-layout") -Environment $instanceEnvironment | Out-Null

    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "*\shell\SafeOps") -Name "SafeOpsExe" -Expected $releaseInstalledExe
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "Directory\shellex\CopyHookHandlers\SafeOps") -Name "(default)" -Expected $clsid
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "*\shellex\CopyHookHandlers\SafeOps") -Name "(default)" -Expected $clsid
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps") -Name "(default)" -Expected $clsid
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "safeops\shell\open\command") -Name "(default)" -Expected "`"$releaseInstalledExe`" --ui --handle-notification `"%1`""
    Assert-RegistryValue -Path $releaseStartupRegistryRoot -Name "SafeOps" -Expected "`"$releaseInstalledExe`" --ui --tray-ui"
    if (-not (Test-Path $toastShortcut)) {
        throw "Installer did not create SafeOps Start Menu shortcut: $toastShortcut"
    }

    Remove-Item -Path (Join-Path $releaseRegistryRoot "*\shell\SafeOps") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "Directory\shell\SafeOps") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "Directory\shellex\CopyHookHandlers\SafeOps") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "*\shellex\CopyHookHandlers\SafeOps") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "CLSID\$clsid") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "safeops") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty -Path $releaseStartupRegistryRoot -Name "SafeOps" -ErrorAction SilentlyContinue

    $repairOutput = Invoke-InstalledSafeOpsWithEnvironment `
        -Exe $releaseInstalledExe `
        -Arguments @("--repair") `
        -Environment @{
            "SAFEOPS_REPAIR_CLASSES_ROOT" = Convert-HkcuPathToSubKey -Path $releaseRegistryRoot
            "SAFEOPS_REPAIR_STARTUP_ROOT" = Convert-HkcuPathToSubKey -Path $releaseStartupRegistryRoot
        }
    if ($repairOutput -notlike "*Repaired: Integration: Shell, protocol, and startup registration were repaired.*") {
        throw "Installed repair output did not confirm integration repair. Output: $repairOutput"
    }

    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "*\shell\SafeOps") -Name "SafeOpsExe" -Expected $releaseInstalledExe
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "Directory\shell\SafeOps") -Name "ExplorerCommandHandler" -Expected $clsid
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "Directory\shellex\CopyHookHandlers\SafeOps") -Name "(default)" -Expected $clsid
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "*\shellex\CopyHookHandlers\SafeOps") -Name "(default)" -Expected $clsid
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps") -Name "(default)" -Expected $clsid
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "CLSID\$clsid\InprocServer32") -Name "(default)" -Expected (Join-Path $releaseInstallRoot "SafeOps.ShellExt.dll")
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "safeops\shell\open\command") -Name "(default)" -Expected "`"$releaseInstalledExe`" --ui --handle-notification `"%1`""
    Assert-RegistryValue -Path $releaseStartupRegistryRoot -Name "SafeOps" -Expected "`"$releaseInstalledExe`" --ui --tray-ui"

    & $releaseInstallScript `
        -PackageRoot $packageRootPath `
        -InstallRoot $releaseInstallRoot `
        -RegistryRoot $releaseRegistryRoot `
        -StartupRegistryRoot $releaseStartupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot `
        -NoLaunch `
        -AllowUnsigned

    if (-not (Test-Path $releaseInstalledExe)) {
        throw "Installer upgrade did not preserve installed SafeOps.exe at $releaseInstallRoot"
    }

    if ((Get-Content -Raw -Path $releaseDataSentinel).Trim() -ne "release transaction data sentinel") {
        throw "Installer upgrade changed release data sentinel: $releaseDataSentinel"
    }

    if ((Get-Content -Raw -Path $releasePayloadSentinel).Trim() -ne "release payload sentinel") {
        throw "Installer upgrade changed release payload sentinel: $releasePayloadSentinel"
    }

    & $releaseUninstallScript `
        -InstallRoot $releaseInstallRoot `
        -RegistryRoot $releaseRegistryRoot `
        -StartupRegistryRoot $releaseStartupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot `
        -DataRoot $releaseDataRoot

    if (Test-Path $releaseInstallRoot) {
        throw "Uninstaller left install root behind: $releaseInstallRoot"
    }

    if (-not (Test-Path $releaseDataSentinel) -or -not (Test-Path $releasePayloadSentinel)) {
        throw "Uninstaller removed release data without -RemoveData."
    }

    & $releaseUninstallScript `
        -InstallRoot $releaseInstallRoot `
        -RegistryRoot $releaseRegistryRoot `
        -StartupRegistryRoot $releaseStartupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot `
        -DataRoot $releaseDataRoot `
        -RemoveData

    if (Test-Path $releaseDataRoot) {
        throw "Uninstaller left release data root behind after -RemoveData: $releaseDataRoot"
    }

    if (Test-Path $toastShortcut) {
        throw "Uninstaller left Start Menu shortcut behind: $toastShortcut"
    }

    foreach ($removedPath in @(
        (Join-Path $releaseRegistryRoot "*\shell\SafeOps"),
        (Join-Path $releaseRegistryRoot "Directory\shell\SafeOps"),
        (Join-Path $releaseRegistryRoot "Directory\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $releaseRegistryRoot "*\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $releaseRegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps"),
        (Join-Path $releaseRegistryRoot "CLSID\$clsid"),
        (Join-Path $releaseRegistryRoot "safeops")
    )) {
        if (Test-Path $removedPath) {
            throw "Uninstaller left registry key behind: $removedPath"
        }
    }

    if ((Test-Path $releaseStartupRegistryRoot) -and (Get-ItemProperty -Path $releaseStartupRegistryRoot -Name "SafeOps" -ErrorAction SilentlyContinue)) {
        throw "Uninstaller left startup registration behind: $releaseStartupRegistryRoot"
    }

    $noStartupInstallRoot = Join-Path $testRoot "AppNoStartup"
    & $installScript `
        -PackageRoot $packageRootPath `
        -InstallRoot $noStartupInstallRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot `
        -NoStartup

    if ((Test-Path $startupRegistryRoot) -and (Get-ItemProperty -Path $startupRegistryRoot -Name "SafeOps" -ErrorAction SilentlyContinue)) {
        throw "Developer NoStartup install wrote startup registration: $startupRegistryRoot"
    }

    $noStartupExe = Join-Path $noStartupInstallRoot "SafeOps.exe"
    $activationManifest = Join-Path $testRoot "explorer-selection.txt"
    Set-Content -Path $activationManifest -Value @("C:\Temp\startup-disabled.txt")
    Invoke-InstalledSafeOps -Exe $noStartupExe -Arguments @("--from-explorer", "--manifest", $activationManifest)
    if (Test-Path $activationManifest) {
        throw "Developer NoStartup install did not consume Explorer activation manifest: $activationManifest"
    }

    & $uninstallScript `
        -InstallRoot $noStartupInstallRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot

    Write-Host "SafeOps packaged install test passed."
}
finally {
    if (Test-Path $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }

    if (Test-Path $registryRoot) {
        Remove-Item -Path $registryRoot -Recurse -Force
    }

    $startupRoot = Split-Path -Parent $startupRegistryRoot
    if (Test-Path $startupRoot) {
        Remove-Item -Path $startupRoot -Recurse -Force
    }

    if (Test-Path $releaseRegistryRoot) {
        Remove-Item -Path $releaseRegistryRoot -Recurse -Force
    }

    $releaseStartupRoot = Split-Path -Parent $releaseStartupRegistryRoot
    if (Test-Path $releaseStartupRoot) {
        Remove-Item -Path $releaseStartupRoot -Recurse -Force
    }
}
