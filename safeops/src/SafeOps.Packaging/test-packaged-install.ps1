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
$toastShortcut = Join-Path $startMenuProgramsRoot "Safe File Undo.lnk"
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

function Assert-RegistryPathMissing {
    param(
        [Parameter(Mandatory)]
        [string]$Path
    )

    if (Test-Path $Path) {
        throw "Registry key should not exist: $Path"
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
        throw "Installed Safe File Undo command failed with exit code ${LASTEXITCODE}: $Exe $($Arguments -join ' ')"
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
            throw "Installed Safe File Undo command failed with exit code ${LASTEXITCODE}: $Exe $($Arguments -join ' ')`n$($output -join [Environment]::NewLine)"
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

function Get-SafeOpsProcessesUnderRoot {
    param(
        [Parameter(Mandatory)]
        [string]$Root
    )

    $rootPath = [System.IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    @(Get-CimInstance Win32_Process -Filter "name = 'Safe File Undo.exe' or name = 'Safe File Undo.Desktop.exe'" | Where-Object {
        -not [string]::IsNullOrWhiteSpace($_.ExecutablePath) -and
            [System.IO.Path]::GetFullPath($_.ExecutablePath).StartsWith($rootPath, [StringComparison]::OrdinalIgnoreCase)
    })
}

function Stop-SafeOpsProcessesUnderRoot {
    param(
        [Parameter(Mandatory)]
        [string]$Root
    )

    foreach ($process in Get-SafeOpsProcessesUnderRoot -Root $Root) {
        Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue
    }
}

function Assert-ReleaseInstallerLaunchesDesktopTrayOnly {
    param(
        [Parameter(Mandatory)]
        [string]$Root
    )

    Start-Sleep -Seconds 2
    $processes = @(Get-SafeOpsProcessesUnderRoot -Root $Root)
    $consoleTrayProcesses = @($processes | Where-Object {
        $_.Name -ieq "Safe File Undo.exe" -and $_.CommandLine -like "*--tray-ui*"
    })
    if ($consoleTrayProcesses.Count -gt 0) {
        throw "Release installer launched console Safe File Undo.exe for tray startup: $($consoleTrayProcesses[0].CommandLine)"
    }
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
if ($manifest.entryPoint -ne "Safe File Undo.exe" -or
    $manifest.desktopEntryPoint -ne "Safe File Undo.Desktop.exe" -or
    $manifest.shellExtension -ne "Safe File Undo.ShellExt.dll" -or
    $manifest.notificationProtocol -ne "safefileundo" -or
    $manifest.startupCommand -ne "Safe File Undo.Desktop.exe --tray-ui") {
    throw "Package manifest does not describe the expected Safe File Undo entry points."
}

if (-not (Test-Path (Join-Path $packageRootPath "Safe File Undo.Sparse.msix"))) {
    throw "Package did not include Safe File Undo sparse package."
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

    $installedExe = Join-Path $installRoot "Safe File Undo.exe"
    $installedDesktopExe = Join-Path $installRoot "Safe File Undo.Desktop.exe"
    $installedShellDll = Join-Path $installRoot "Safe File Undo.ShellExt.dll"
    $installedNotificationsDll = Join-Path $installRoot "Safe File Undo.Notifications.dll"
    if (-not (Test-Path $installedExe) -or -not (Test-Path $installedDesktopExe) -or -not (Test-Path $installedShellDll) -or -not (Test-Path $installedNotificationsDll)) {
        throw "Developer install did not copy required Safe File Undo binaries to $installRoot"
    }

    $installedPlatformDoc = Join-Path $installRoot "docs\platform.md"
    if (-not (Test-Path $installedPlatformDoc)) {
        throw "Developer install did not copy platform documentation to $installedPlatformDoc"
    }

    Invoke-InstalledSafeOps -Exe $installedExe -Arguments @("--self-test-launch")
    Invoke-InstalledSafeOps -Exe $installedExe -Arguments @("--self-test-single-instance")
    Invoke-InstalledSafeOps -Exe $installedExe -Arguments @("--self-test-owned-explorer-operation")
    Invoke-InstalledSafeOpsWithEnvironment -Exe $installedDesktopExe -Arguments @("--self-test-tray-single-instance") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOpsWithEnvironment -Exe $installedExe -Arguments @("--ui", "--self-test-tray-ui") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOpsWithEnvironment -Exe $installedExe -Arguments @("--ui", "--self-test-explorer-ctrl-z-ui") -Environment $instanceEnvironment | Out-Null
    Invoke-InstalledSafeOps -Exe $installedExe -Arguments @("--self-test-notification-actions")

    foreach ($removedShellPath in @(
        (Join-Path $registryRoot "CLSID\$clsid"),
        (Join-Path $registryRoot "*\shell\Safe File Undo"),
        (Join-Path $registryRoot "Directory\shell\Safe File Undo"),
        (Join-Path $registryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo")
    )) {
        Assert-RegistryPathMissing -Path $removedShellPath
    }

    $protocolRoot = Join-Path $registryRoot "safefileundo"
    Assert-RegistryValue -Path $protocolRoot -Name "(default)" -Expected "URL:Safe File Undo"
    Assert-RegistryValue -Path $protocolRoot -Name "URL Protocol" -Expected ""
    Assert-RegistryValue -Path (Join-Path $protocolRoot "DefaultIcon") -Name "(default)" -Expected "`"$installedExe`",0"
    Assert-RegistryValue -Path (Join-Path $protocolRoot "shell\open\command") -Name "(default)" -Expected "`"$installedExe`" --ui --handle-notification `"%1`""

    Assert-RegistryValue -Path $startupRegistryRoot -Name "Safe File Undo" -Expected "`"$installedDesktopExe`" --tray-ui"
    Invoke-ExpectedFailure -ExpectedMessage "startup must use Safe File Undo.Desktop.exe" -Command {
        & (Join-Path $installRoot "tools\register-startup.ps1") `
            -SafeFileUndoExe $installedExe `
            -RegistryRoot $startupRegistryRoot
    }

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
        (Join-Path $registryRoot "*\shell\Safe File Undo"),
        (Join-Path $registryRoot "Directory\shell\Safe File Undo"),
        (Join-Path $registryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "CLSID\$clsid"),
        (Join-Path $registryRoot "safefileundo"),
        (Join-Path $registryRoot "safeops")
    )) {
        if (Test-Path $removedPath) {
            throw "Developer uninstall left registry key behind: $removedPath"
        }
    }

    if ((Test-Path $startupRegistryRoot) -and (Get-ItemProperty -Path $startupRegistryRoot -Name "Safe File Undo" -ErrorAction SilentlyContinue)) {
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

    $releaseLaunchInstallRoot = Join-Path $testRoot "ReleaseLaunchApp"
    $releaseLaunchRegistryRoot = "HKCU:\Software\Classes\SafeOpsReleaseLaunchInstallTest-$([guid]::NewGuid().ToString("N"))"
    $releaseLaunchStartupRegistryRoot = "HKCU:\Software\SafeOpsReleaseLaunchStartupTest-$([guid]::NewGuid().ToString("N"))\Run"
    $releaseLaunchInstanceSuffix = ".ReleaseLaunchInstallTest-$([guid]::NewGuid().ToString("N"))"
    $releaseLaunchStaleTray = $null
    try {
        $releaseLaunchSourceDesktopExe = Join-Path $packageRootPath "Safe File Undo.Desktop.exe"
        $staleStart = [System.Diagnostics.ProcessStartInfo]::new()
        $staleStart.FileName = $releaseLaunchSourceDesktopExe
        $staleStart.Arguments = "--tray-ui"
        $staleStart.WorkingDirectory = $packageRootPath
        $staleStart.UseShellExecute = $false
        $staleStart.Environment["SAFEOPS_INSTANCE_SUFFIX"] = $releaseLaunchInstanceSuffix
        $releaseLaunchStaleTray = [System.Diagnostics.Process]::Start($staleStart)
        Start-Sleep -Milliseconds 750
        if ($releaseLaunchStaleTray.HasExited) {
            throw "Release launch conflict precondition failed: stale package tray exited before install."
        }

        & $releaseInstallScript `
            -PackageRoot $packageRootPath `
            -InstallRoot $releaseLaunchInstallRoot `
            -RegistryRoot $releaseLaunchRegistryRoot `
            -StartupRegistryRoot $releaseLaunchStartupRegistryRoot `
            -StartMenuProgramsRoot $startMenuProgramsRoot `
            -InstanceSuffix $releaseLaunchInstanceSuffix `
            -AllowUnsigned

        $releaseLaunchDesktopExe = Join-Path $releaseLaunchInstallRoot "Safe File Undo.Desktop.exe"
        Assert-RegistryValue -Path $releaseLaunchStartupRegistryRoot -Name "Safe File Undo" -Expected "`"$releaseLaunchDesktopExe`" --tray-ui"
        Assert-ReleaseInstallerLaunchesDesktopTrayOnly -Root $releaseLaunchInstallRoot
        $releaseLaunchStaleTray.Refresh()
        if (-not $releaseLaunchStaleTray.HasExited) {
            throw "Release installer did not stop the stale package tray that owned the target single-instance mutex."
        }
    }
    finally {
        if ($releaseLaunchStaleTray -ne $null -and -not $releaseLaunchStaleTray.HasExited) {
            Stop-Process -Id $releaseLaunchStaleTray.Id -Force -ErrorAction SilentlyContinue
        }

        Stop-SafeOpsProcessesUnderRoot -Root $releaseLaunchInstallRoot
        try {
            & $releaseUninstallScript `
                -InstallRoot $releaseLaunchInstallRoot `
                -RegistryRoot $releaseLaunchRegistryRoot `
                -StartupRegistryRoot $releaseLaunchStartupRegistryRoot `
                -StartMenuProgramsRoot $startMenuProgramsRoot `
                -DataRoot (Join-Path $testRoot "ReleaseLaunchData")
        }
        catch {
        }

        if (Test-Path $releaseLaunchRegistryRoot) {
            Remove-Item -Path $releaseLaunchRegistryRoot -Recurse -Force
        }

        $releaseLaunchStartupRoot = Split-Path -Parent $releaseLaunchStartupRegistryRoot
        if (Test-Path $releaseLaunchStartupRoot) {
            Remove-Item -Path $releaseLaunchStartupRoot -Recurse -Force
        }
    }

    & $releaseInstallScript `
        -PackageRoot $packageRootPath `
        -InstallRoot $releaseInstallRoot `
        -RegistryRoot $releaseRegistryRoot `
        -StartupRegistryRoot $releaseStartupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot `
        -NoLaunch `
        -AllowUnsigned

    $releaseInstalledExe = Join-Path $releaseInstallRoot "Safe File Undo.exe"
    $releaseInstalledDesktopExe = Join-Path $releaseInstallRoot "Safe File Undo.Desktop.exe"
    if (-not (Test-Path $releaseInstalledExe)) {
        throw "Installer did not copy Safe File Undo.exe to $releaseInstallRoot"
    }

    New-Item -ItemType Directory -Path (Split-Path -Parent $releasePayloadSentinel) -Force | Out-Null
    Set-Content -Path $releaseDataSentinel -Value "release transaction data sentinel"
    Set-Content -Path $releasePayloadSentinel -Value "release payload sentinel"

    Invoke-InstalledSafeOps -Exe $releaseInstalledExe -Arguments @("--can-upgrade")
    Invoke-InstalledSafeOps -Exe $releaseInstalledExe -Arguments @("--self-test-single-instance")
    Invoke-InstalledSafeOps -Exe $releaseInstalledExe -Arguments @("--self-test-owned-explorer-operation")
    Invoke-InstalledSafeOpsWithEnvironment -Exe $releaseInstalledExe -Arguments @("--ui", "--self-test-explorer-ctrl-z-ui") -Environment $instanceEnvironment | Out-Null

    foreach ($removedShellPath in @(
        (Join-Path $releaseRegistryRoot "CLSID\$clsid"),
        (Join-Path $releaseRegistryRoot "*\shell\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "Directory\shell\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo")
    )) {
        Assert-RegistryPathMissing -Path $removedShellPath
    }
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "safefileundo\shell\open\command") -Name "(default)" -Expected "`"$releaseInstalledExe`" --ui --handle-notification `"%1`""
    Assert-RegistryValue -Path $releaseStartupRegistryRoot -Name "Safe File Undo" -Expected "`"$releaseInstalledDesktopExe`" --tray-ui"
    if (-not (Test-Path $toastShortcut)) {
        throw "Installer did not create Safe File Undo Start Menu shortcut: $toastShortcut"
    }
    $shortcutShell = New-Object -ComObject WScript.Shell
    $shortcut = $shortcutShell.CreateShortcut($toastShortcut)
    if ($shortcut.TargetPath -ine $releaseInstalledDesktopExe -or
        ($shortcut.Arguments -replace '\s+', ' ').Trim() -ne "--tray-ui") {
        throw "Safe File Undo Start Menu shortcut must launch the silent tray. Target='$($shortcut.TargetPath)' Arguments='$($shortcut.Arguments)'"
    }

    Remove-Item -Path (Join-Path $releaseRegistryRoot "*\shell\Safe File Undo") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "Directory\shell\Safe File Undo") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "*\shellex\CopyHookHandlers\Safe File Undo") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "CLSID\$clsid") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $releaseRegistryRoot "safefileundo") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty -Path $releaseStartupRegistryRoot -Name "Safe File Undo" -ErrorAction SilentlyContinue

    $repairOutput = Invoke-InstalledSafeOpsWithEnvironment `
        -Exe $releaseInstalledExe `
        -Arguments @("--repair") `
        -Environment @{
            "SAFEOPS_REPAIR_CLASSES_ROOT" = Convert-HkcuPathToSubKey -Path $releaseRegistryRoot
            "SAFEOPS_REPAIR_STARTUP_ROOT" = Convert-HkcuPathToSubKey -Path $releaseStartupRegistryRoot
        }
    if ($repairOutput -notlike "*Repaired: Integration: Protocol and startup registration were repaired.*") {
        throw "Installed repair output did not confirm integration repair. Output: $repairOutput"
    }

    foreach ($removedShellPath in @(
        (Join-Path $releaseRegistryRoot "CLSID\$clsid"),
        (Join-Path $releaseRegistryRoot "*\shell\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "Directory\shell\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo")
    )) {
        Assert-RegistryPathMissing -Path $removedShellPath
    }
    Assert-RegistryValue -Path (Join-Path $releaseRegistryRoot "safefileundo\shell\open\command") -Name "(default)" -Expected "`"$releaseInstalledExe`" --ui --handle-notification `"%1`""
    Assert-RegistryValue -Path $releaseStartupRegistryRoot -Name "Safe File Undo" -Expected "`"$releaseInstalledDesktopExe`" --tray-ui"

    $staleInstalledFile = Join-Path $releaseInstallRoot "stale-old-build.txt"
    Set-Content -Path $staleInstalledFile -Value "old build file that reinstall must remove"
    $runningTray = Start-Process -FilePath $releaseInstalledDesktopExe -ArgumentList @("--tray-ui") -WorkingDirectory $releaseInstallRoot -PassThru
    Start-Sleep -Milliseconds 750

    & $releaseInstallScript `
        -PackageRoot $packageRootPath `
        -InstallRoot $releaseInstallRoot `
        -RegistryRoot $releaseRegistryRoot `
        -StartupRegistryRoot $releaseStartupRegistryRoot `
        -StartMenuProgramsRoot $startMenuProgramsRoot `
        -NoLaunch `
        -AllowUnsigned

    if (-not (Test-Path $releaseInstalledExe)) {
        throw "Installer upgrade did not preserve installed Safe File Undo.exe at $releaseInstallRoot"
    }

    if (Test-Path $staleInstalledFile) {
        throw "Installer reinstall layered over old files instead of removing stale installed app content: $staleInstalledFile"
    }

    try {
        $runningTray.Refresh()
        if (-not $runningTray.HasExited) {
            throw "Installer reinstall did not stop the old installed tray process before refresh."
        }
    }
    catch [System.InvalidOperationException] {
    }

    foreach ($removedShellPath in @(
        (Join-Path $releaseRegistryRoot "CLSID\$clsid"),
        (Join-Path $releaseRegistryRoot "*\shell\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "Directory\shell\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo")
    )) {
        Assert-RegistryPathMissing -Path $removedShellPath
    }
    Assert-RegistryValue -Path $releaseStartupRegistryRoot -Name "Safe File Undo" -Expected "`"$releaseInstalledDesktopExe`" --tray-ui"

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
        (Join-Path $releaseRegistryRoot "*\shell\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "Directory\shell\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $releaseRegistryRoot "CLSID\$clsid"),
        (Join-Path $releaseRegistryRoot "safefileundo"),
        (Join-Path $releaseRegistryRoot "safeops")
    )) {
        if (Test-Path $removedPath) {
            throw "Uninstaller left registry key behind: $removedPath"
        }
    }

    if ((Test-Path $releaseStartupRegistryRoot) -and (Get-ItemProperty -Path $releaseStartupRegistryRoot -Name "Safe File Undo" -ErrorAction SilentlyContinue)) {
        throw "Uninstaller left startup registration behind: $releaseStartupRegistryRoot"
    }

    $noStartupInstallRoot = Join-Path $testRoot "AppNoStartup"
    & $installScript `
        -PackageRoot $packageRootPath `
        -InstallRoot $noStartupInstallRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot `
        -NoStartup

    if ((Test-Path $startupRegistryRoot) -and (Get-ItemProperty -Path $startupRegistryRoot -Name "Safe File Undo" -ErrorAction SilentlyContinue)) {
        throw "Developer NoStartup install wrote startup registration: $startupRegistryRoot"
    }

    $noStartupExe = Join-Path $noStartupInstallRoot "Safe File Undo.exe"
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

    Write-Host "Safe File Undo packaged install test passed."
}
finally {
    Stop-SafeOpsProcessesUnderRoot -Root $installRoot
    Stop-SafeOpsProcessesUnderRoot -Root $releaseInstallRoot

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
