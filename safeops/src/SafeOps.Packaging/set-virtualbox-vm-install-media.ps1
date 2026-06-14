[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$VmName = "Safe File Undo",
    [Parameter(Mandatory)]
    [string]$IsoPath,
    [string]$StorageController = "SATA",
    [int]$Port = 1,
    [int]$Device = 0,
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

$resolvedIso = Resolve-InputPath $IsoPath
if (-not (Test-Path -LiteralPath $resolvedIso)) {
    throw "Windows install ISO was not found: $resolvedIso"
}

if ([System.IO.Path]::GetExtension($resolvedIso) -ne ".iso") {
    throw "Install media must be an ISO file: $resolvedIso"
}

$runningVms = @(Invoke-VBoxManage -Arguments @("list", "runningvms"))
$vmInfoLines = @(Invoke-VBoxManage -Arguments @("showvminfo", $VmName, "--machinereadable"))

if ($runningVms | Where-Object { $_ -match '^"EasyASR-Win10-v040' }) {
    Write-Host "Other agent VM detected and left untouched: $($runningVms -join ', ')"
}

if ($runningVms | Where-Object { $_ -like "`"$VmName`"*" }) {
    throw "Target validation VM is already running: $VmName. Power it off before attaching install media."
}

$vmState = ($vmInfoLines | Where-Object { $_ -like 'VMState=*' } | Select-Object -First 1) -replace '^VMState="(.+)"$', '$1'
$ostype = ($vmInfoLines | Where-Object { $_ -like 'ostype=*' } | Select-Object -First 1) -replace '^ostype="(.+)"$', '$1'
$controllerExists = $vmInfoLines | Where-Object { $_ -like "storagecontrollername*=*$StorageController*" } | Select-Object -First 1

if ($vmState -ne "poweroff") {
    throw "Target validation VM must be powered off before attaching install media: $VmName is $vmState."
}

if ($ostype -notlike "Windows 11*") {
    throw "Target validation VM must be configured as Windows 11: $VmName is $ostype."
}

if ([string]::IsNullOrWhiteSpace($controllerExists)) {
    throw "Storage controller '$StorageController' was not found on $VmName."
}

$target = "$StorageController port $Port device $Device"
if ($PSCmdlet.ShouldProcess($VmName, "Attach ISO $resolvedIso to $target")) {
    Invoke-VBoxManage -Arguments @(
        "storageattach",
        $VmName,
        "--storagectl", $StorageController,
        "--port", $Port.ToString([Globalization.CultureInfo]::InvariantCulture),
        "--device", $Device.ToString([Globalization.CultureInfo]::InvariantCulture),
        "--type", "dvddrive",
        "--medium", $resolvedIso
    ) | Out-Null
}

$updatedInfo = @(Invoke-VBoxManage -Arguments @("showvminfo", $VmName, "--machinereadable"))
$attachmentKey = '"' + $StorageController + '-' + $Port + '-' + $Device + '"'
$dvdAttachment = ($updatedInfo | Where-Object { $_ -like "$attachmentKey=*" } | Select-Object -First 1) -replace ('^' + [regex]::Escape($attachmentKey) + '="(.+)"$'), '$1'

Write-Host "Safe File Undo VirtualBox install media configured."
Write-Host "VM: $VmName"
Write-Host "Attachment: $target"
Write-Host "ISO: $dvdAttachment"
