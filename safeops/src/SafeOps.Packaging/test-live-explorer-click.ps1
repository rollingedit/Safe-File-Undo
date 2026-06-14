[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageRoot,

    [string]$InstallRoot = (Join-Path $env:TEMP "SafeOpsLiveExplorerClick-App"),
    [switch]$RegisterSparsePackage,
    [switch]$AllowUnsigned
)

$ErrorActionPreference = "Stop"

$packageRootPath = (Resolve-Path $PackageRoot).Path
$toolsRoot = Join-Path $packageRootPath "tools"
$installScript = Join-Path $toolsRoot "install.ps1"
$uninstallScript = Join-Path $toolsRoot "uninstall.ps1"
$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$backupRoot = Join-Path $env:TEMP "SafeOpsLiveExplorerClickBackup-$([guid]::NewGuid().ToString("N"))"
$testRoot = Join-Path $env:TEMP "SafeOpsLiveExplorerClick-$([guid]::NewGuid().ToString("N"))"
$testFile = Join-Path $testRoot "selected-file.txt"
$manifestRoot = Join-Path $env:LOCALAPPDATA "SafeOps\ExplorerManifests"

$registryKeys = @(
    @{ Provider = "HKCU:\Software\Classes\*\shell\Safe File Undo"; Reg = "HKCU\Software\Classes\*\shell\Safe File Undo"; Name = "star-shell" },
    @{ Provider = "HKCU:\Software\Classes\Directory\shell\Safe File Undo"; Reg = "HKCU\Software\Classes\Directory\shell\Safe File Undo"; Name = "directory-shell" },
    @{ Provider = "HKCU:\Software\Classes\CLSID\$clsid"; Reg = "HKCU\Software\Classes\CLSID\$clsid"; Name = "clsid" },
    @{ Provider = "HKCU:\Software\Classes\safeops"; Reg = "HKCU\Software\Classes\safeops"; Name = "protocol" }
)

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
    throw "Packaged installer script was not found: $installScript"
}

if (-not (Test-Path $uninstallScript)) {
    throw "Packaged uninstaller script was not found: $uninstallScript"
}

Backup-RegistryKeys
try {
    if (Test-Path $InstallRoot) {
        Remove-Item -LiteralPath $InstallRoot -Recurse -Force
    }

    New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
    Set-Content -Path $testFile -Value "SafeOps Explorer click smoke"

    if ($AllowUnsigned -and $RegisterSparsePackage) {
        & $installScript -PackageRoot $packageRootPath -InstallRoot $InstallRoot -NoStartup -NoLaunch -AllowUnsigned -RegisterSparsePackage
    }
    elseif ($AllowUnsigned) {
        & $installScript -PackageRoot $packageRootPath -InstallRoot $InstallRoot -NoStartup -NoLaunch -AllowUnsigned
    }
    elseif ($RegisterSparsePackage) {
        & $installScript -PackageRoot $packageRootPath -InstallRoot $InstallRoot -NoStartup -NoLaunch -RegisterSparsePackage
    }
    else {
        & $installScript -PackageRoot $packageRootPath -InstallRoot $InstallRoot -NoStartup -NoLaunch
    }

    Get-Process explorer -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Process explorer.exe
    Start-Sleep -Seconds 3

    $beforeManifests = @()
    if (Test-Path $manifestRoot) {
        $beforeManifests = @(Get-ChildItem -Path $manifestRoot -Filter *.txt -File | Select-Object -ExpandProperty FullName)
    }

    $beforeListPath = Join-Path $testRoot "before-manifests.txt"
    Set-Content -Path $beforeListPath -Value $beforeManifests
    $verbScript = Join-Path $testRoot "invoke-safeops-verb.ps1"
    Set-Content -Path $verbScript -Value @'
param(
    [Parameter(Mandatory)]
    [string]$TestRoot,

    [Parameter(Mandatory)]
    [string]$FileName,

    [Parameter(Mandatory)]
    [string]$ManifestRoot,

    [Parameter(Mandatory)]
    [string]$BeforeManifestList
)

$ErrorActionPreference = "Stop"

$beforeManifests = @()
if (Test-Path $BeforeManifestList) {
    $beforeManifests = @(Get-Content -Path $BeforeManifestList)
}

$shell = New-Object -ComObject Shell.Application
$folder = $shell.Namespace($TestRoot)
if (-not $folder) {
    throw "Shell.Application could not open test folder: $TestRoot"
}

$item = $folder.ParseName($FileName)
if (-not $item) {
    throw "Shell.Application could not find test file: $FileName"
}

$verbs = @($item.Verbs())
$safeOpsVerb = $verbs |
    Where-Object { (($_.Name -replace '&', '').Trim()) -like 'Safe File Undo*' } |
    Select-Object -First 1

if (-not $safeOpsVerb) {
    $verbNames = ($verbs | ForEach-Object { "[$($_.Name)]" }) -join ", "
    throw "Safe File Undo shell verb was not exposed. Verbs: $verbNames"
}

$safeOpsVerb.DoIt()

$deadline = (Get-Date).AddSeconds(30)
while ((Get-Date) -lt $deadline) {
    $safeOpsProcess = Get-Process "Safe File Undo","Safe File Undo.App","Safe File Undo.Desktop",SafeOps,SafeOps.App,SafeOps.Desktop -ErrorAction SilentlyContinue
    $afterManifests = @()
    if (Test-Path $ManifestRoot) {
        $afterManifests = @(Get-ChildItem -Path $ManifestRoot -Filter *.txt -File | Select-Object -ExpandProperty FullName)
    }

    $newManifest = $afterManifests | Where-Object { $beforeManifests -notcontains $_ } | Select-Object -First 1
    if ($safeOpsProcess -and -not $newManifest) {
        return
    }

    Start-Sleep -Milliseconds 500
}

throw "Safe File Undo shell verb did not launch the app and consume the selection manifest."
'@

    try {
        $testFileName = Split-Path -Leaf $testFile
        & powershell -NoProfile -ExecutionPolicy Bypass -File $verbScript `
            -TestRoot $testRoot `
            -FileName $testFileName `
            -ManifestRoot $manifestRoot `
            -BeforeManifestList $beforeListPath
        if ($LASTEXITCODE -ne 0) {
            throw "Safe File Undo Explorer shell verb validation failed with exit code $LASTEXITCODE."
        }
    }
    finally {
        Get-Process "Safe File Undo","Safe File Undo.App","Safe File Undo.Desktop",SafeOps,SafeOps.App,SafeOps.Desktop -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Process explorer.exe
    }

    & $uninstallScript -InstallRoot $InstallRoot
    Write-Host "Safe File Undo live Explorer click test passed."
}
finally {
    Get-Process "Safe File Undo","Safe File Undo.App","Safe File Undo.Desktop",SafeOps,SafeOps.App,SafeOps.Desktop -ErrorAction SilentlyContinue | Stop-Process -Force

    if (Test-Path $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }

    if (Test-Path $InstallRoot) {
        Remove-Item -LiteralPath $InstallRoot -Recurse -Force
    }

    Restore-RegistryKeys

    if (Test-Path $backupRoot) {
        Remove-Item -LiteralPath $backupRoot -Recurse -Force
    }
}
