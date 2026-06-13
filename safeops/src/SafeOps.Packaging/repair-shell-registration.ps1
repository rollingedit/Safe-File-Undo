[CmdletBinding()]
param(
    [string]$Configuration = "Debug",
    [string]$Platform = "x64",
    [string]$SafeOpsExe = "SafeOps.exe",
    [string]$RegistryRoot = "HKCU:\Software\Classes",
    [string]$ShellDll = ""
)

$ErrorActionPreference = "Stop"

$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
if ([string]::IsNullOrWhiteSpace($ShellDll)) {
    $packagedShellDll = Join-Path (Split-Path -Parent $PSScriptRoot) "SafeOps.ShellExt.dll"
    $ShellDll = if (Test-Path $packagedShellDll) {
        $packagedShellDll
    }
    else {
        Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\x64\$Configuration\SafeOps.ShellExt.dll"
    }
}

function Test-RegistryValue {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Name,

        [Parameter(Mandatory)]
        [string]$Expected
    )

    if (-not (Test-Path $Path)) {
        return $false
    }

    try {
        $actual = (Get-ItemProperty -Path $Path -Name $Name -ErrorAction Stop).$Name
        return $actual -eq $Expected
    }
    catch {
        return $false
    }
}

$clsidRoot = Join-Path $RegistryRoot "CLSID\$clsid"
$inproc = Join-Path $clsidRoot "InprocServer32"
$targets = @(
    (Join-Path $RegistryRoot "*\shell\SafeOps"),
    (Join-Path $RegistryRoot "Directory\shell\SafeOps")
)
$copyHookTargets = @(
    (Join-Path $RegistryRoot "Directory\shellex\CopyHookHandlers\SafeOps"),
    (Join-Path $RegistryRoot "*\shellex\CopyHookHandlers\SafeOps"),
    (Join-Path $RegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps")
)

$healthy =
    (Test-RegistryValue -Path $clsidRoot -Name "(default)" -Expected "SafeOps Explorer Command") -and
    (Test-RegistryValue -Path $inproc -Name "(default)" -Expected $ShellDll) -and
    (Test-RegistryValue -Path $inproc -Name "ThreadingModel" -Expected "Apartment")

foreach ($target in $targets) {
    $healthy =
        $healthy -and
        (Test-RegistryValue -Path $target -Name "MUIVerb" -Expected "SafeOps...") -and
        (Test-RegistryValue -Path $target -Name "ExplorerCommandHandler" -Expected $clsid) -and
        (Test-RegistryValue -Path $target -Name "SafeOpsExe" -Expected $SafeOpsExe)
}

foreach ($copyHook in $copyHookTargets) {
    $healthy = $healthy -and (Test-RegistryValue -Path $copyHook -Name "(default)" -Expected $clsid)
}

if ($healthy) {
    Write-Host "SafeOps shell registration is already healthy."
    return
}

& (Join-Path $PSScriptRoot "dev-register-shell.ps1") `
    -Configuration $Configuration `
    -Platform $Platform `
    -SafeOpsExe $SafeOpsExe `
    -RegistryRoot $RegistryRoot `
    -ShellDll $ShellDll

Write-Host "SafeOps shell registration repaired."
