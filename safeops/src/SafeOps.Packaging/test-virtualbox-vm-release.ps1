[CmdletBinding()]
param(
    [string]$VmName = "Safe File Undo",
    [string]$ReleaseBundle = "artifacts\Safe File Undo-win-x64-local-release.zip",
    [string]$GuestUser = "",
    [string]$GuestPassword = "",
    [string]$GuestPasswordFile = "",
    [string]$VBoxManagePath = "",
    [switch]$Start,
    [switch]$ShutdownAfter,
    [int]$GuestReadyTimeoutSeconds = 300
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$artifactsRoot = Join-Path $repoRoot "artifacts"
$virtualBoxArtifactsRoot = Join-Path $artifactsRoot "VirtualBox"
$hostRunnerPath = Join-Path $virtualBoxArtifactsRoot "run-safeops-vbox-release.ps1"
$hostResultPath = Join-Path $virtualBoxArtifactsRoot "safeops-vbox-result.txt"
$guestRoot = "C:\Users\Public\SafeOpsValidation"
$guestRunnerPath = "$guestRoot\run-safeops-vbox-release.ps1"
$guestBundlePath = "$guestRoot\Safe File Undo-win-x64-local-release.zip"
$guestChecksumPath = "$guestBundlePath.sha256"
$guestResultPath = "$guestRoot\safeops-vbox-result.txt"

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

function Invoke-VBoxManage {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments,

        [switch]$AllowFailure
    )

    $output = @(& $VBoxManagePath @Arguments 2>&1)
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0 -and -not $AllowFailure) {
        throw "VBoxManage failed with exit code ${exitCode}: $(Format-VBoxManageArgumentsForLog -Arguments $Arguments)`n$($output -join [Environment]::NewLine)"
    }

    return [pscustomobject]@{
        ExitCode = $exitCode
        Output = $output
    }
}

function Format-VBoxManageArgumentsForLog {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    $masked = @()
    for ($index = 0; $index -lt $Arguments.Count; $index++) {
        $argument = $Arguments[$index]
        if ($argument -eq "--password" -and $index + 1 -lt $Arguments.Count) {
            $masked += "--password"
            $masked += "<redacted>"
            $index++
        }
        elseif ($argument -like "--password=*") {
            $masked += "--password=<redacted>"
        }
        else {
            $masked += $argument
        }
    }

    return ($masked -join " ")
}

function Get-GuestCredentialArguments {
    if ([string]::IsNullOrWhiteSpace($GuestUser)) {
        throw "GuestUser is required for VirtualBox guest validation."
    }

    $arguments = @("--username", $GuestUser)
    if (-not [string]::IsNullOrWhiteSpace($GuestPasswordFile)) {
        $arguments += @("--passwordfile", (Resolve-InputPath $GuestPasswordFile))
    }
    elseif (-not [string]::IsNullOrWhiteSpace($GuestPassword)) {
        $arguments += @("--password", $GuestPassword)
    }
    else {
        throw "GuestPasswordFile or GuestPassword is required for VirtualBox guest validation. Prefer GuestPasswordFile so secrets are not visible in command history."
    }

    return $arguments
}

function Wait-GuestReady {
    param(
        [Parameter(Mandatory)]
        [string[]]$CredentialArguments
    )

    $deadline = (Get-Date).AddSeconds($GuestReadyTimeoutSeconds)
    do {
        $result = Invoke-VBoxManage -Arguments (@(
            "guestcontrol", $VmName, "run",
            "--exe=C:\Windows\System32\cmd.exe",
            "--wait-stdout",
            "--wait-stderr",
            "--timeout=30000"
        ) + $CredentialArguments + @("--", "/c", "ver")) -AllowFailure

        if ($result.ExitCode -eq 0) {
            return
        }

        Start-Sleep -Seconds 5
    } while ((Get-Date) -lt $deadline)

    throw "Timed out waiting for guest control readiness in $VmName. Confirm Windows is installed, booted, Guest Additions are installed, and the supplied guest credentials work."
}

if ([string]::IsNullOrWhiteSpace($VBoxManagePath)) {
    $command = Get-Command VBoxManage.exe -ErrorAction SilentlyContinue
    if ($command) {
        $VBoxManagePath = $command.Source
    }
    else {
        $defaultVBoxManage = Join-Path ${env:ProgramFiles} "Oracle\VirtualBox\VBoxManage.exe"
        if (Test-Path -LiteralPath $defaultVBoxManage) {
            $VBoxManagePath = $defaultVBoxManage
        }
    }
}

if ([string]::IsNullOrWhiteSpace($VBoxManagePath) -or -not (Test-Path -LiteralPath $VBoxManagePath)) {
    throw "VBoxManage.exe was not found. Install VirtualBox or pass -VBoxManagePath."
}

$releaseBundlePath = Resolve-InputPath $ReleaseBundle
$releaseBundleChecksum = "$releaseBundlePath.sha256"
if (-not (Test-Path -LiteralPath $releaseBundleChecksum)) {
    throw "Release bundle checksum was not found: $releaseBundleChecksum"
}

$credentialArguments = Get-GuestCredentialArguments
$runningVms = @((Invoke-VBoxManage -Arguments @("list", "runningvms")).Output)
$vmInfoLines = @((Invoke-VBoxManage -Arguments @("showvminfo", $VmName, "--machinereadable")).Output)

if ($runningVms | Where-Object { $_ -match '^"EasyASR-Win10-v040' }) {
    Write-Host "Other agent VM detected and left untouched: $($runningVms -join ', ')"
}

$vmState = ($vmInfoLines | Where-Object { $_ -like 'VMState=*' } | Select-Object -First 1) -replace '^VMState="(.+)"$', '$1'
$ostype = ($vmInfoLines | Where-Object { $_ -like 'ostype=*' } | Select-Object -First 1) -replace '^ostype="(.+)"$', '$1'

if ($ostype -notlike "Windows 11*") {
    throw "Target validation VM must be configured as Windows 11: $VmName is $ostype."
}

if ($vmState -eq "poweroff") {
    if (-not $Start) {
        throw "Target validation VM is powered off. Rerun with -Start only when $VmName is the intended isolated validation VM."
    }

    Invoke-VBoxManage -Arguments @("startvm", $VmName, "--type", "headless") | Out-Null
    Write-Host "Started VirtualBox VM: $VmName"
}
elseif ($vmState -ne "running") {
    throw "Target validation VM must be running or powered off before validation: $VmName is $vmState."
}

try {
    Wait-GuestReady -CredentialArguments $credentialArguments

    New-Item -ItemType Directory -Path $virtualBoxArtifactsRoot -Force | Out-Null
    if (Test-Path -LiteralPath $hostResultPath) {
        Remove-Item -LiteralPath $hostResultPath -Force
    }

    $runner = @'
$ErrorActionPreference = "Stop"

$root = "C:\Users\Public\SafeOpsValidation"
$bundle = Join-Path $root "Safe File Undo-win-x64-local-release.zip"
$checksum = "$bundle.sha256"
$extractRoot = Join-Path $root "Extracted"
$installRoot = Join-Path $env:LOCALAPPDATA "SafeOps\App"
$resultPath = Join-Path $root "safeops-vbox-result.txt"

try {
    "Safe File Undo VirtualBox release validation started: $([DateTimeOffset]::Now.ToString('O'))" | Set-Content -Path $resultPath

    if (-not (Test-Path -LiteralPath $bundle)) {
        throw "Release bundle was not copied into guest: $bundle"
    }

    if (-not (Test-Path -LiteralPath $checksum)) {
        throw "Release bundle checksum was not copied into guest: $checksum"
    }

    $expectedHash = ((Get-Content -Path $checksum -TotalCount 1) -split '\s+')[0]
    $actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $bundle).Hash.ToLowerInvariant()
    if (-not [string]::Equals($expectedHash, $actualHash, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Release bundle checksum mismatch inside guest."
    }

    if (Test-Path -LiteralPath $extractRoot) {
        Remove-Item -LiteralPath $extractRoot -Recurse -Force
    }

    New-Item -ItemType Directory -Path $extractRoot -Force | Out-Null
    Expand-Archive -LiteralPath $bundle -DestinationPath $extractRoot -Force

    $packageRoot = Join-Path $extractRoot "Safe File Undo-win-x64"
    $installScript = Join-Path $packageRoot "tools\install.ps1"
    $uninstallScript = Join-Path $packageRoot "tools\uninstall.ps1"
    & $installScript -PackageRoot $packageRoot -AllowUnsigned
    "Installed" | Add-Content -Path $resultPath

    $safeOpsExe = Join-Path $installRoot "Safe File Undo.exe"
    $safeOpsDesktopExe = Join-Path $installRoot "Safe File Undo.Desktop.exe"
    & $safeOpsExe --self-test-launch
    if ($LASTEXITCODE -ne 0) {
        throw "Safe File Undo launch smoke failed inside guest with exit code $LASTEXITCODE."
    }

    $desktopSmoke = Start-Process -FilePath $safeOpsDesktopExe -ArgumentList "--self-test-desktop" -Wait -PassThru
    if ($desktopSmoke.ExitCode -ne 0) {
        throw "Safe File Undo desktop smoke failed inside guest with exit code $($desktopSmoke.ExitCode)."
    }

    & $uninstallScript
    if (Test-Path -LiteralPath $installRoot) {
        throw "Safe File Undo uninstaller left install root behind inside guest: $installRoot"
    }

    "PASS" | Add-Content -Path $resultPath
}
catch {
    "FAIL" | Add-Content -Path $resultPath
    $_ | Out-String | Add-Content -Path $resultPath
    exit 1
}
'@

    Set-Content -Path $hostRunnerPath -Value $runner -Encoding UTF8

    Invoke-VBoxManage -Arguments (@("guestcontrol", $VmName, "mkdir") + $credentialArguments + @("--parents", $guestRoot)) | Out-Null
    Invoke-VBoxManage -Arguments (@("guestcontrol", $VmName, "copyto") + $credentialArguments + @($releaseBundlePath, "--target-directory=$guestRoot")) | Out-Null
    Invoke-VBoxManage -Arguments (@("guestcontrol", $VmName, "copyto") + $credentialArguments + @($releaseBundleChecksum, "--target-directory=$guestRoot")) | Out-Null
    Invoke-VBoxManage -Arguments (@("guestcontrol", $VmName, "copyto") + $credentialArguments + @($hostRunnerPath, "--target-directory=$guestRoot")) | Out-Null

    $guestRun = Invoke-VBoxManage -Arguments (@(
        "guestcontrol", $VmName, "run",
        "--exe=C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe",
        "--wait-stdout",
        "--wait-stderr",
        "--timeout=600000"
    ) + $credentialArguments + @("--", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $guestRunnerPath)) -AllowFailure

    Invoke-VBoxManage -Arguments (@("guestcontrol", $VmName, "copyfrom") + $credentialArguments + @($guestResultPath, $hostResultPath)) | Out-Null

    $result = Get-Content -Path $hostResultPath -Raw
    Write-Host $result
    if ($guestRun.ExitCode -ne 0 -or $result -notmatch "(?m)^PASS$") {
        throw "Safe File Undo VirtualBox release validation failed. Result log: $hostResultPath"
    }

    Write-Host "Safe File Undo VirtualBox release validation passed."
    Write-Host "VM: $VmName"
    Write-Host "Result log: $hostResultPath"
}
finally {
    if ($ShutdownAfter) {
        Invoke-VBoxManage -Arguments @("controlvm", $VmName, "acpipowerbutton") -AllowFailure | Out-Null
    }
}
