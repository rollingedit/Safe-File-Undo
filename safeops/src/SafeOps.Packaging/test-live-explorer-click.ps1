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
    @{ Provider = "HKCU:\Software\Classes\*\shell\SafeOps"; Reg = "HKCU\Software\Classes\*\shell\SafeOps"; Name = "star-shell" },
    @{ Provider = "HKCU:\Software\Classes\Directory\shell\SafeOps"; Reg = "HKCU\Software\Classes\Directory\shell\SafeOps"; Name = "directory-shell" },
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

function Wait-ForCondition {
    param(
        [Parameter(Mandatory)]
        [scriptblock]$Condition,

        [int]$TimeoutSeconds = 20,

        [int]$DelayMilliseconds = 250
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $result = $null
        try {
            $result = & $Condition
        }
        catch [System.Runtime.InteropServices.COMException] {
            $result = $null
        }

        if ($result) {
            return $result
        }

        Start-Sleep -Milliseconds $DelayMilliseconds
    }

    return $null
}

function Find-SafeOpsMenuItem {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty,
        "SafeOps..."
    )

    return $root.FindFirst([System.Windows.Automation.TreeScope]::Subtree, $condition)
}

if (-not (Test-Path $installScript)) {
    throw "Packaged installer script was not found: $installScript"
}

if (-not (Test-Path $uninstallScript)) {
    throw "Packaged uninstaller script was not found: $uninstallScript"
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName Microsoft.VisualBasic
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Backup-RegistryKeys
try {
    if (Test-Path $InstallRoot) {
        Remove-Item -LiteralPath $InstallRoot -Recurse -Force
    }

    New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
    Set-Content -Path $testFile -Value "SafeOps Explorer click smoke"

    if ($AllowUnsigned -and $RegisterSparsePackage) {
        & $installScript -PackageRoot $packageRootPath -InstallRoot $InstallRoot -NoStartup -AllowUnsigned -RegisterSparsePackage
    }
    elseif ($AllowUnsigned) {
        & $installScript -PackageRoot $packageRootPath -InstallRoot $InstallRoot -NoStartup -AllowUnsigned
    }
    elseif ($RegisterSparsePackage) {
        & $installScript -PackageRoot $packageRootPath -InstallRoot $InstallRoot -NoStartup -RegisterSparsePackage
    }
    else {
        & $installScript -PackageRoot $packageRootPath -InstallRoot $InstallRoot -NoStartup
    }

    Get-Process explorer -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Process explorer.exe
    Start-Sleep -Seconds 3

    $beforeManifests = @()
    if (Test-Path $manifestRoot) {
        $beforeManifests = @(Get-ChildItem -Path $manifestRoot -Filter *.txt -File | Select-Object -ExpandProperty FullName)
    }

    $explorer = Start-Process explorer.exe -ArgumentList "/select,`"$testFile`"" -PassThru
    try {
        Start-Sleep -Seconds 3
        [Microsoft.VisualBasic.Interaction]::AppActivate((Split-Path -Leaf $testRoot)) | Out-Null
        Start-Sleep -Milliseconds 500

        $ready = Wait-ForCondition -TimeoutSeconds 20 -Condition {
            [System.Windows.Forms.SendKeys]::SendWait("+{F10}")
            Start-Sleep -Milliseconds 500
            $menuItem = Find-SafeOpsMenuItem
            if (-not $menuItem) {
                [System.Windows.Forms.SendKeys]::SendWait("{APPS}")
                Start-Sleep -Milliseconds 500
                $menuItem = Find-SafeOpsMenuItem
            }

            $menuItem
        }

        if (-not $ready) {
            throw "SafeOps Explorer context menu item did not appear."
        }

        $pattern = $ready.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $pattern.Invoke()

        $consumed = Wait-ForCondition -TimeoutSeconds 30 -Condition {
            $safeOpsProcess = Get-Process SafeOps,SafeOps.App,SafeOps.Desktop -ErrorAction SilentlyContinue
            $afterManifests = @()
            if (Test-Path $manifestRoot) {
                $afterManifests = @(Get-ChildItem -Path $manifestRoot -Filter *.txt -File | Select-Object -ExpandProperty FullName)
            }

            $newManifest = $afterManifests | Where-Object { $beforeManifests -notcontains $_ } | Select-Object -First 1
            if ($safeOpsProcess -and -not $newManifest) {
                return $true
            }

            return $false
        }

        if (-not $consumed) {
            throw "SafeOps Explorer click did not launch SafeOps and consume the selection manifest."
        }
    }
    finally {
        Get-Process SafeOps,SafeOps.App,SafeOps.Desktop -ErrorAction SilentlyContinue | Stop-Process -Force
        if ($explorer -and -not $explorer.HasExited) {
            $explorer.CloseMainWindow() | Out-Null
        }
        Start-Process explorer.exe
    }

    & $uninstallScript -InstallRoot $InstallRoot
    Write-Host "SafeOps live Explorer click test passed."
}
finally {
    Get-Process SafeOps,SafeOps.App,SafeOps.Desktop -ErrorAction SilentlyContinue | Stop-Process -Force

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
