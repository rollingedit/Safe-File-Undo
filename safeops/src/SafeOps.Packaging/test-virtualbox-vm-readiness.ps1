[CmdletBinding()]
param(
    [string]$VmName = "Safe File Undo",
    [string]$ReleaseBundle = "artifacts\Safe File Undo-win-x64-local-release.zip",
    [string]$IsoPath = "",
    [string]$VBoxManagePath = ""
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

function Invoke-VBoxManage {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    & $VBoxManagePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "VBoxManage failed with exit code ${LASTEXITCODE}: $($Arguments -join ' ')"
    }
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

$runningVms = @(Invoke-VBoxManage -Arguments @("list", "runningvms"))
$vmInfoLines = @(Invoke-VBoxManage -Arguments @("showvminfo", $VmName, "--machinereadable"))

$vmState = ($vmInfoLines | Where-Object { $_ -like 'VMState=*' } | Select-Object -First 1) -replace '^VMState="(.+)"$', '$1'
$ostype = ($vmInfoLines | Where-Object { $_ -like 'ostype=*' } | Select-Object -First 1) -replace '^ostype="(.+)"$', '$1'
$dvdAttachment = ($vmInfoLines | Where-Object { $_ -like '"SATA-1-0"=*' } | Select-Object -First 1) -replace '^"SATA-1-0"="(.+)"$', '$1'
$cfgFile = ($vmInfoLines | Where-Object { $_ -like 'CfgFile=*' } | Select-Object -First 1) -replace '^CfgFile="(.+)"$', '$1'
$firmware = ($vmInfoLines | Where-Object { $_ -like 'firmware=*' } | Select-Object -First 1) -replace '^firmware="(.+)"$', '$1'
$memory = [int](($vmInfoLines | Where-Object { $_ -like 'memory=*' } | Select-Object -First 1) -replace '^memory=(\d+)$', '$1')
$cpus = [int](($vmInfoLines | Where-Object { $_ -like 'cpus=*' } | Select-Object -First 1) -replace '^cpus=(\d+)$', '$1')
$boot1 = ($vmInfoLines | Where-Object { $_ -like 'boot1=*' } | Select-Object -First 1) -replace '^boot1="(.+)"$', '$1'
$boot2 = ($vmInfoLines | Where-Object { $_ -like 'boot2=*' } | Select-Object -First 1) -replace '^boot2="(.+)"$', '$1'

if ($runningVms | Where-Object { $_ -match '^"EasyASR-Win10-v040' }) {
    Write-Host "Other agent VM detected and left untouched: $($runningVms -join ', ')"
}

if ($runningVms | Where-Object { $_ -like "`"$VmName`"*" }) {
    throw "Target validation VM is already running: $VmName. Close it before a controlled validation run."
}

if ($vmState -ne "poweroff") {
    throw "Target validation VM must be powered off before setup: $VmName is $vmState."
}

if ($ostype -notlike "Windows 11*") {
    throw "Target validation VM must be configured as Windows 11: $VmName is $ostype."
}

if ($firmware -ne "EFI") {
    throw "Target validation VM must use EFI firmware for Windows 11 validation: $VmName is $firmware."
}

if ($memory -lt 4096) {
    throw "Target validation VM must have at least 4096 MB of memory for Windows 11 validation: $VmName has $memory MB."
}

if ($cpus -lt 2) {
    throw "Target validation VM must have at least 2 CPUs for Windows 11 validation: $VmName has $cpus."
}

if ($boot1 -ne "dvd" -or $boot2 -ne "disk") {
    throw "Target validation VM must boot DVD before disk for first Windows install: boot1=$boot1 boot2=$boot2."
}

if ([string]::IsNullOrWhiteSpace($cfgFile) -or -not (Test-Path -LiteralPath $cfgFile)) {
    throw "Target validation VM config file was not found: $cfgFile"
}

[xml]$vmConfig = Get-Content -Raw -LiteralPath $cfgFile
$tpm = $vmConfig.VirtualBox.Machine.Hardware.TrustedPlatformModule
if ($null -eq $tpm -or $tpm.type -ne "v2_0") {
    throw "Target validation VM must have TPM 2.0 configured for Windows 11 validation."
}

if (-not [string]::IsNullOrWhiteSpace($IsoPath)) {
    $resolvedIso = Resolve-InputPath $IsoPath
    if (-not (Test-Path -LiteralPath $resolvedIso)) {
        throw "Windows install ISO was not found: $resolvedIso"
    }

    Write-Host "Windows install ISO available: $resolvedIso"
}
elseif ([string]::IsNullOrWhiteSpace($dvdAttachment) -or $dvdAttachment -eq "none") {
    Write-Host "Windows install ISO is not attached to $VmName. Fresh VM validation cannot start until install media is provided."
}
else {
    Write-Host "VM DVD attachment: $dvdAttachment"
}

Write-Host "Safe File Undo VirtualBox readiness preflight passed."
Write-Host "VM: $VmName"
Write-Host "State: $vmState"
Write-Host "OS type: $ostype"
Write-Host "Firmware: $firmware"
Write-Host "Memory: $memory MB"
Write-Host "CPUs: $cpus"
Write-Host "TPM: $($tpm.type)"
Write-Host "Config: $cfgFile"
Write-Host "Release bundle: $releaseBundlePath"
