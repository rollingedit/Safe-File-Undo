[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageRoot,

    [string]$InstallRoot = (Join-Path $env:TEMP "SafeOpsLiveExplorerTest-App")
)

$ErrorActionPreference = "Stop"

$packageRootPath = Resolve-Path $PackageRoot
$toolsRoot = Join-Path $packageRootPath "tools"
$installScript = Join-Path $toolsRoot "install-dev.ps1"
$uninstallScript = Join-Path $toolsRoot "uninstall-dev.ps1"
$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$backupRoot = Join-Path $env:TEMP "SafeOpsLiveExplorerBackup-$([guid]::NewGuid().ToString("N"))"
$manifest = Join-Path $env:TEMP "SafeOpsLiveExplorerManifest-$([guid]::NewGuid().ToString("N")).txt"

$registryKeys = @(
    @{ Provider = "HKCU:\Software\Classes\*\shell\Safe File Undo"; Reg = "HKCU\Software\Classes\*\shell\Safe File Undo"; Name = "star-shell" },
    @{ Provider = "HKCU:\Software\Classes\Directory\shell\Safe File Undo"; Reg = "HKCU\Software\Classes\Directory\shell\Safe File Undo"; Name = "directory-shell" },
    @{ Provider = "HKCU:\Software\Classes\Directory\shellex\CopyHookHandlers\Safe File Undo"; Reg = "HKCU\Software\Classes\Directory\shellex\CopyHookHandlers\Safe File Undo"; Name = "directory-copyhook" },
    @{ Provider = "HKCU:\Software\Classes\*\shellex\CopyHookHandlers\Safe File Undo"; Reg = "HKCU\Software\Classes\*\shellex\CopyHookHandlers\Safe File Undo"; Name = "star-copyhook" },
    @{ Provider = "HKCU:\Software\Classes\AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo"; Reg = "HKCU\Software\Classes\AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo"; Name = "allfilesystemobjects-copyhook" },
    @{ Provider = "HKCU:\Software\Classes\CLSID\$clsid"; Reg = "HKCU\Software\Classes\CLSID\$clsid"; Name = "clsid" },
    @{ Provider = "HKCU:\Software\Classes\safeops"; Reg = "HKCU\Software\Classes\safeops"; Name = "protocol" }
)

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

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "Expected registry key was not found: $Path"
    }

    $actual = (Get-ItemProperty -LiteralPath $Path -Name $Name).$Name
    if ($actual -ne $Expected) {
        throw "Registry value mismatch for $Path [$Name]. Expected '$Expected', got '$actual'."
    }
}

function Backup-RegistryKeys {
    New-Item -ItemType Directory -Path $backupRoot -Force | Out-Null
    foreach ($key in $registryKeys) {
        $backup = Join-Path $backupRoot "$($key.Name).reg"
        if (Test-Path -LiteralPath $key.Provider) {
            & reg.exe export $key.Reg $backup /y | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to export registry key: $($key.Reg)"
            }
        }
    }
}

function Restore-RegistryKeys {
    foreach ($key in $registryKeys) {
        if (Test-Path -LiteralPath $key.Provider) {
            Remove-Item -LiteralPath $key.Provider -Recurse -Force
        }

        $backup = Join-Path $backupRoot "$($key.Name).reg"
        if (Test-Path $backup) {
            & reg.exe import $backup | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to import registry backup: $backup"
            }
        }
    }
}

if (-not (Test-Path $installScript)) {
    throw "Packaged install script was not found: $installScript"
}

if (-not (Test-Path $uninstallScript)) {
    throw "Packaged uninstall script was not found: $uninstallScript"
}

Backup-RegistryKeys
try {
    if (Test-Path $InstallRoot) {
        Remove-Item -LiteralPath $InstallRoot -Recurse -Force
    }

    & $installScript -PackageRoot $packageRootPath -InstallRoot $InstallRoot -NoStartup

    $installedExe = Join-Path $InstallRoot "Safe File Undo.exe"
    $installedShellDll = Join-Path $InstallRoot "Safe File Undo.ShellExt.dll"
    if (-not (Test-Path $installedExe) -or -not (Test-Path $installedShellDll)) {
        throw "Live explorer install did not copy Safe File Undo binaries."
    }

    $clsidRoot = "HKCU:\Software\Classes\CLSID\$clsid"
    Assert-RegistryValue -Path $clsidRoot -Name "(default)" -Expected "Safe File Undo Explorer Command"
    Assert-RegistryValue -Path (Join-Path $clsidRoot "InprocServer32") -Name "(default)" -Expected $installedShellDll
    foreach ($target in @(
        "HKCU:\Software\Classes\*\shell\Safe File Undo",
        "HKCU:\Software\Classes\Directory\shell\Safe File Undo"
    )) {
        Assert-RegistryValue -Path $target -Name "MUIVerb" -Expected "Safe File Undo..."
        Assert-RegistryValue -Path $target -Name "ExplorerCommandHandler" -Expected $clsid
        Assert-RegistryValue -Path $target -Name "SafeFileUndoExe" -Expected $installedExe
    }
    Assert-RegistryValue -Path "HKCU:\Software\Classes\Directory\shellex\CopyHookHandlers\Safe File Undo" -Name "(default)" -Expected $clsid
    Assert-RegistryValue -Path "HKCU:\Software\Classes\*\shellex\CopyHookHandlers\Safe File Undo" -Name "(default)" -Expected $clsid
    Assert-RegistryValue -Path "HKCU:\Software\Classes\AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo" -Name "(default)" -Expected $clsid

    Set-Content -Path $manifest -Value @("C:\Temp\safeops-live-explorer.txt")
    & $installedExe --ui --self-test-explorer-ui --manifest $manifest
    if ($LASTEXITCODE -ne 0) {
        throw "Installed desktop Explorer activation self-test failed with exit code $LASTEXITCODE."
    }

    if (Test-Path $manifest) {
        throw "Installed desktop Explorer activation did not consume manifest: $manifest"
    }

    & $uninstallScript -InstallRoot $InstallRoot

    Write-Host "Safe File Undo live Explorer registration test passed."
}
finally {
    if (Test-Path $manifest) {
        Remove-Item -LiteralPath $manifest -Force
    }

    if (Test-Path $InstallRoot) {
        Remove-Item -LiteralPath $InstallRoot -Recurse -Force
    }

    Restore-RegistryKeys

    if (Test-Path $backupRoot) {
        Remove-Item -LiteralPath $backupRoot -Recurse -Force
    }
}
