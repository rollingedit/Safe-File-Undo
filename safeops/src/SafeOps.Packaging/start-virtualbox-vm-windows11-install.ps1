[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$VmName = "Safe File Undo",
    [Parameter(Mandatory)]
    [string]$IsoPath,
    [string]$GuestUser = "safeops",
    [Parameter(Mandatory)]
    [string]$GuestPasswordFile,
    [int]$ImageIndex = 1,
    [string]$Locale = "en_US",
    [string]$Language = "en-US",
    [string]$TimeZone = "",
    [string]$AdditionsIso = "",
    [string]$VBoxManagePath = "",
    [switch]$Start,
    [switch]$DryRun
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
        throw "VBoxManage failed with exit code ${LASTEXITCODE}: $(Format-VBoxManageArgumentsForLog -Arguments $Arguments)`n$($output -join [Environment]::NewLine)"
    }

    return $output
}

function Format-VBoxManageArgumentsForLog {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    $masked = @()
    foreach ($argument in $Arguments) {
        if ($argument -like "--user-password-file=*") {
            $masked += "--user-password-file=<redacted>"
        }
        elseif ($argument -like "--admin-password-file=*") {
            $masked += "--admin-password-file=<redacted>"
        }
        elseif ($argument -like "--user-password=*") {
            $masked += "--user-password=<redacted>"
        }
        elseif ($argument -like "--admin-password=*") {
            $masked += "--admin-password=<redacted>"
        }
        else {
            $masked += $argument
        }
    }

    return ($masked -join " ")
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

if ([string]::IsNullOrWhiteSpace($GuestUser)) {
    throw "GuestUser is required for unattended Windows install."
}

$resolvedIso = Resolve-InputPath $IsoPath
if ([System.IO.Path]::GetExtension($resolvedIso) -ne ".iso") {
    throw "Install media must be an ISO file: $resolvedIso"
}

$resolvedPasswordFile = Resolve-InputPath $GuestPasswordFile
if ((Get-Item -LiteralPath $resolvedPasswordFile).Length -eq 0) {
    throw "Guest password file is empty: $resolvedPasswordFile"
}

$resolvedAdditionsIso = ""
if (-not [string]::IsNullOrWhiteSpace($AdditionsIso)) {
    $resolvedAdditionsIso = Resolve-InputPath $AdditionsIso
    if ([System.IO.Path]::GetExtension($resolvedAdditionsIso) -ne ".iso") {
        throw "Guest Additions media must be an ISO file: $resolvedAdditionsIso"
    }
}

$runningVms = @(Invoke-VBoxManage -Arguments @("list", "runningvms"))
$vmInfoLines = @(Invoke-VBoxManage -Arguments @("showvminfo", $VmName, "--machinereadable"))

if ($runningVms | Where-Object { $_ -match '^"EasyASR-Win10-v040' }) {
    Write-Host "Other agent VM detected and left untouched: $($runningVms -join ', ')"
}

if ($runningVms | Where-Object { $_ -like "`"$VmName`"*" }) {
    throw "Target validation VM is already running: $VmName. Power it off before preparing unattended install."
}

$vmState = ($vmInfoLines | Where-Object { $_ -like 'VMState=*' } | Select-Object -First 1) -replace '^VMState="(.+)"$', '$1'
$ostype = ($vmInfoLines | Where-Object { $_ -like 'ostype=*' } | Select-Object -First 1) -replace '^ostype="(.+)"$', '$1'

if ($vmState -ne "poweroff") {
    throw "Target validation VM must be powered off before preparing unattended install: $VmName is $vmState."
}

if ($ostype -notlike "Windows 11*") {
    throw "Target validation VM must be configured as Windows 11: $VmName is $ostype."
}

$readinessScript = Join-Path $PSScriptRoot "set-virtualbox-vm-windows11-readiness.ps1"
if ($PSCmdlet.ShouldProcess($VmName, "Configure Windows 11 VM readiness before unattended install")) {
    & $readinessScript -VmName $VmName -VBoxManagePath $VBoxManagePath
}

$arguments = @(
    "unattended",
    "install",
    $VmName,
    "--iso=$resolvedIso",
    "--user=$GuestUser",
    "--user-password-file=$resolvedPasswordFile",
    "--admin-password-file=$resolvedPasswordFile",
    "--full-user-name=$GuestUser",
    "--install-additions",
    "--locale=$Locale",
    "--language=$Language",
    "--image-index=$ImageIndex",
    "--start-vm=$(if ($Start) { "headless" } else { "none" })"
)

if ($DryRun) {
    $arguments += "--dry-run"
}

if (-not [string]::IsNullOrWhiteSpace($TimeZone)) {
    $arguments += "--time-zone=$TimeZone"
}

if (-not [string]::IsNullOrWhiteSpace($resolvedAdditionsIso)) {
    $arguments += "--additions-iso=$resolvedAdditionsIso"
}

if ($PSCmdlet.ShouldProcess($VmName, "Prepare unattended Windows 11 install from $resolvedIso")) {
    Invoke-VBoxManage -Arguments $arguments | Out-Host
}

Write-Host "Safe File Undo VirtualBox unattended Windows 11 install prepared."
Write-Host "VM: $VmName"
Write-Host "ISO: $resolvedIso"
Write-Host "Guest user: $GuestUser"
Write-Host "Guest password file: <redacted>"
Write-Host "Install Guest Additions: true"
Write-Host "Start VM: $($Start.IsPresent)"
Write-Host "Dry run: $($DryRun.IsPresent)"
