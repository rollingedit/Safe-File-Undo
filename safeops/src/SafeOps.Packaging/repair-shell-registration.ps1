[CmdletBinding()]
param(
    [string]$Configuration = "Debug",
    [string]$Platform = "x64",
    [string]$SafeFileUndoExe = "Safe File Undo.exe",
    [string]$RegistryRoot = "HKCU:\Software\Classes",
    [string]$ShellDll = ""
)

$ErrorActionPreference = "Stop"

$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
if ([string]::IsNullOrWhiteSpace($ShellDll)) {
    $packagedShellDll = Join-Path (Split-Path -Parent $PSScriptRoot) "Safe File Undo.ShellExt.dll"
    $ShellDll = if (Test-Path $packagedShellDll) {
        $packagedShellDll
    }
    else {
        Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\x64\$Configuration\Safe File Undo.ShellExt.dll"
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
    (Join-Path $RegistryRoot "*\shell\Safe File Undo"),
    (Join-Path $RegistryRoot "Directory\shell\Safe File Undo")
)
$copyHookTargets = @(
    (Join-Path $RegistryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
    (Join-Path $RegistryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
    (Join-Path $RegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo")
)

$healthy =
    (Test-RegistryValue -Path $clsidRoot -Name "(default)" -Expected "Safe File Undo Explorer Command") -and
    (Test-RegistryValue -Path $inproc -Name "(default)" -Expected $ShellDll) -and
    (Test-RegistryValue -Path $inproc -Name "ThreadingModel" -Expected "Apartment")

foreach ($target in $targets) {
    $healthy =
        $healthy -and
        (Test-RegistryValue -Path $target -Name "MUIVerb" -Expected "Safe File Undo...") -and
        (Test-RegistryValue -Path $target -Name "ExplorerCommandHandler" -Expected $clsid) -and
        (Test-RegistryValue -Path $target -Name "SafeFileUndoExe" -Expected $SafeFileUndoExe)
}

foreach ($copyHook in $copyHookTargets) {
    $healthy = $healthy -and (Test-RegistryValue -Path $copyHook -Name "(default)" -Expected $clsid)
}

if ($healthy) {
    Write-Host "Safe File Undo shell registration is already healthy."
    return
}

& (Join-Path $PSScriptRoot "dev-register-shell.ps1") `
    -Configuration $Configuration `
    -Platform $Platform `
    -SafeFileUndoExe $SafeFileUndoExe `
    -RegistryRoot $RegistryRoot `
    -ShellDll $ShellDll

Write-Host "Safe File Undo shell registration repaired."
