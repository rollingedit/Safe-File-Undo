[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageRoot
)

$ErrorActionPreference = "Stop"

$packageRootPath = Resolve-Path $PackageRoot
$toolsRoot = Join-Path $packageRootPath "tools"
$shellDll = Join-Path $packageRootPath "Safe File Undo.ShellExt.dll"
$repairScript = Join-Path $toolsRoot "repair-shell-registration.ps1"
$unregisterScript = Join-Path $toolsRoot "dev-unregister-shell.ps1"
$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$registryRoot = "HKCU:\Software\Classes\SafeOpsPackageToolsTest-$([guid]::NewGuid().ToString("N"))"

function Assert-RegistryValue {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Name,

        [Parameter(Mandatory)]
        [string]$Expected
    )

    if (-not (Test-Path $Path)) {
        throw "Expected registry key was not found: $Path"
    }

    $actual = (Get-ItemProperty -Path $Path -Name $Name).$Name
    if ($actual -ne $Expected) {
        throw "Registry value mismatch for $Path [$Name]. Expected '$Expected', got '$actual'."
    }
}

if (-not (Test-Path $shellDll)) {
    throw "Packaged shell DLL was not found: $shellDll"
}

if (-not (Test-Path $repairScript)) {
    throw "Packaged shell repair script was not found: $repairScript"
}

if (-not (Test-Path $unregisterScript)) {
    throw "Packaged shell unregister script was not found: $unregisterScript"
}

try {
    & $repairScript -RegistryRoot $registryRoot

    $clsidRoot = Join-Path $registryRoot "CLSID\$clsid"
    $inproc = Join-Path $clsidRoot "InprocServer32"
    Assert-RegistryValue -Path $clsidRoot -Name "(default)" -Expected "Safe File Undo Explorer Command"
    Assert-RegistryValue -Path $inproc -Name "(default)" -Expected $shellDll
    Assert-RegistryValue -Path $inproc -Name "ThreadingModel" -Expected "Apartment"

    foreach ($target in @(
        (Join-Path $registryRoot "*\shell\Safe File Undo"),
        (Join-Path $registryRoot "Directory\shell\Safe File Undo")
    )) {
        Assert-RegistryValue -Path $target -Name "MUIVerb" -Expected "Safe File Undo..."
        Assert-RegistryValue -Path $target -Name "ExplorerCommandHandler" -Expected $clsid
        Assert-RegistryValue -Path $target -Name "SafeFileUndoExe" -Expected "Safe File Undo.exe"
    }

    foreach ($copyHook in @(
        (Join-Path $registryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo")
    )) {
        Assert-RegistryValue -Path $copyHook -Name "(default)" -Expected $clsid
    }

    & $unregisterScript -RegistryRoot $registryRoot
    foreach ($removedPath in @(
        (Join-Path $registryRoot "*\shell\Safe File Undo"),
        (Join-Path $registryRoot "Directory\shell\Safe File Undo"),
        (Join-Path $registryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "CLSID\$clsid")
    )) {
        if (Test-Path $removedPath) {
            throw "Packaged shell unregister left registry key behind: $removedPath"
        }
    }

    Write-Host "Safe File Undo packaged shell tools test passed."
}
finally {
    if (Test-Path $registryRoot) {
        Remove-Item -Path $registryRoot -Recurse -Force
    }
}
