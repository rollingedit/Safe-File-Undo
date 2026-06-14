[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$VmName = "Safe File Undo",
    [int]$MemoryMB = 4096,
    [int]$CPUs = 2,
    [string]$VBoxManagePath = ""
)

$ErrorActionPreference = "Stop"

function Invoke-VBoxManage {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    $output = @(& $VBoxManagePath @Arguments 2>&1)
    if ($LASTEXITCODE -ne 0) {
        throw "VBoxManage failed with exit code ${LASTEXITCODE}: $($Arguments -join ' ')`n$($output -join [Environment]::NewLine)"
    }

    return $output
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

if ($MemoryMB -lt 4096) {
    throw "Windows 11 validation memory must be at least 4096 MB."
}

if ($CPUs -lt 2) {
    throw "Windows 11 validation CPU count must be at least 2."
}

$runningVms = @(Invoke-VBoxManage -Arguments @("list", "runningvms"))
$vmInfoLines = @(Invoke-VBoxManage -Arguments @("showvminfo", $VmName, "--machinereadable"))

if ($runningVms | Where-Object { $_ -match '^"EasyASR-Win10-v040' }) {
    Write-Host "Other agent VM detected and left untouched: $($runningVms -join ', ')"
}

if ($runningVms | Where-Object { $_ -like "`"$VmName`"*" }) {
    throw "Target validation VM is already running: $VmName. Power it off before changing VM readiness settings."
}

$vmState = ($vmInfoLines | Where-Object { $_ -like 'VMState=*' } | Select-Object -First 1) -replace '^VMState="(.+)"$', '$1'
$ostype = ($vmInfoLines | Where-Object { $_ -like 'ostype=*' } | Select-Object -First 1) -replace '^ostype="(.+)"$', '$1'

if ($vmState -ne "poweroff") {
    throw "Target validation VM must be powered off before changing VM readiness settings: $VmName is $vmState."
}

if ($ostype -notlike "Windows 11*") {
    throw "Target validation VM must be configured as Windows 11: $VmName is $ostype."
}

if ($PSCmdlet.ShouldProcess($VmName, "Configure Windows 11 VM readiness settings")) {
    Invoke-VBoxManage -Arguments @(
        "modifyvm",
        $VmName,
        "--firmware", "efi",
        "--memory", $MemoryMB.ToString([Globalization.CultureInfo]::InvariantCulture),
        "--cpus", $CPUs.ToString([Globalization.CultureInfo]::InvariantCulture),
        "--boot1", "dvd",
        "--boot2", "disk",
        "--boot3", "none",
        "--boot4", "none",
        "--tpm-type", "2.0"
    ) | Out-Null
}

Write-Host "Safe File Undo VirtualBox Windows 11 readiness settings configured."
Write-Host "VM: $VmName"
Write-Host "Memory: $MemoryMB MB"
Write-Host "CPUs: $CPUs"
Write-Host "Firmware: EFI"
Write-Host "Boot: DVD, disk"
Write-Host "TPM: 2.0"
