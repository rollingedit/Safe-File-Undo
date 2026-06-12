[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageRoot
)

$ErrorActionPreference = "Stop"

$packageRootPath = Resolve-Path $PackageRoot
$toolsRoot = Join-Path $packageRootPath "tools"
$installScript = Join-Path $toolsRoot "install-dev.ps1"
$uninstallScript = Join-Path $toolsRoot "uninstall-dev.ps1"
$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$installRoot = Join-Path $env:TEMP "SafeOpsInstallTest-$([guid]::NewGuid().ToString("N"))"
$registryRoot = "HKCU:\Software\Classes\SafeOpsInstallTest-$([guid]::NewGuid().ToString("N"))"
$startupRegistryRoot = "HKCU:\Software\SafeOpsStartupTest-$([guid]::NewGuid().ToString("N"))\Run"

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

if (-not (Test-Path $installScript)) {
    throw "Packaged install script was not found: $installScript"
}

if (-not (Test-Path $uninstallScript)) {
    throw "Packaged uninstall script was not found: $uninstallScript"
}

try {
    & $installScript `
        -PackageRoot $packageRootPath `
        -InstallRoot $installRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot

    $installedExe = Join-Path $installRoot "SafeOps.exe"
    $installedShellDll = Join-Path $installRoot "SafeOps.ShellExt.dll"
    $installedNotificationsDll = Join-Path $installRoot "SafeOps.Notifications.dll"
    if (-not (Test-Path $installedExe) -or -not (Test-Path $installedShellDll) -or -not (Test-Path $installedNotificationsDll)) {
        throw "Developer install did not copy required SafeOps binaries to $installRoot"
    }

    $installedPlatformDoc = Join-Path $installRoot "docs\platform.md"
    if (-not (Test-Path $installedPlatformDoc)) {
        throw "Developer install did not copy platform documentation to $installedPlatformDoc"
    }

    Invoke-InstalledSafeOps -Exe $installedExe -Arguments @("--self-test-launch")
    Invoke-InstalledSafeOps -Exe $installedExe -Arguments @("--self-test-notification-actions")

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

    $protocolRoot = Join-Path $registryRoot "safeops"
    Assert-RegistryValue -Path $protocolRoot -Name "(default)" -Expected "URL:SafeOps"
    Assert-RegistryValue -Path $protocolRoot -Name "URL Protocol" -Expected ""
    Assert-RegistryValue -Path (Join-Path $protocolRoot "DefaultIcon") -Name "(default)" -Expected "`"$installedExe`",0"
    Assert-RegistryValue -Path (Join-Path $protocolRoot "shell\open\command") -Name "(default)" -Expected "`"$installedExe`" --handle-notification `"%1`""

    Assert-RegistryValue -Path $startupRegistryRoot -Name "SafeOps" -Expected "`"$installedExe`" --tray"

    & $uninstallScript `
        -InstallRoot $installRoot `
        -RegistryRoot $registryRoot `
        -StartupRegistryRoot $startupRegistryRoot
    if (Test-Path $installRoot) {
        throw "Developer uninstall left install root behind: $installRoot"
    }

    foreach ($removedPath in @(
        (Join-Path $registryRoot "*\shell\SafeOps"),
        (Join-Path $registryRoot "Directory\shell\SafeOps"),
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

    Write-Host "SafeOps packaged install test passed."
}
finally {
    if (Test-Path $installRoot) {
        Remove-Item -LiteralPath $installRoot -Recurse -Force
    }

    if (Test-Path $registryRoot) {
        Remove-Item -Path $registryRoot -Recurse -Force
    }

    $startupRoot = Split-Path -Parent $startupRegistryRoot
    if (Test-Path $startupRoot) {
        Remove-Item -Path $startupRoot -Recurse -Force
    }
}
