[CmdletBinding()]
param(
    [string]$Configuration = "Debug",
    [string]$Platform = "x64"
)

$ErrorActionPreference = "Stop"

$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$shellDll = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\x64\$Configuration\Safe File Undo.ShellExt.dll"
$testRootName = "SafeOpsRegistrationTest-$([guid]::NewGuid().ToString("N"))"
$registryRoot = "HKCU:\Software\Classes\$testRootName"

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

function Assert-ShellRegistration {
    param(
        [Parameter(Mandatory)]
        [string]$Root,

        [Parameter(Mandatory)]
        [string]$Dll
    )

    $clsidRoot = Join-Path $Root "CLSID\$clsid"
    $inproc = Join-Path $clsidRoot "InprocServer32"
    Assert-RegistryValue -Path $clsidRoot -Name "(default)" -Expected "Safe File Undo Explorer Command"
    Assert-RegistryValue -Path $inproc -Name "(default)" -Expected $Dll
    Assert-RegistryValue -Path $inproc -Name "ThreadingModel" -Expected "Apartment"

    foreach ($target in @(
        (Join-Path $Root "*\shell\Safe File Undo"),
        (Join-Path $Root "Directory\shell\Safe File Undo")
    )) {
        Assert-RegistryValue -Path $target -Name "MUIVerb" -Expected "Safe File Undo..."
        Assert-RegistryValue -Path $target -Name "ExplorerCommandHandler" -Expected $clsid
        Assert-RegistryValue -Path $target -Name "SafeFileUndoExe" -Expected "Safe File Undo.exe"
    }

    foreach ($copyHook in @(
        (Join-Path $Root "Directory\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $Root "*\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $Root "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo")
    )) {
        Assert-RegistryValue -Path $copyHook -Name "(default)" -Expected $clsid
    }
}

try {
    & (Join-Path $PSScriptRoot "dev-register-shell.ps1") `
        -Configuration $Configuration `
        -Platform $Platform `
        -ShellDll $shellDll `
        -SafeFileUndoExe "Safe File Undo.exe" `
        -RegistryRoot $registryRoot

    Assert-ShellRegistration -Root $registryRoot -Dll $shellDll

    Remove-Item -Path (Join-Path $registryRoot "Directory\shell\Safe File Undo") -Recurse -Force
    & (Join-Path $PSScriptRoot "repair-shell-registration.ps1") `
        -Configuration $Configuration `
        -Platform $Platform `
        -ShellDll $shellDll `
        -SafeFileUndoExe "Safe File Undo.exe" `
        -RegistryRoot $registryRoot
    Assert-ShellRegistration -Root $registryRoot -Dll $shellDll

    & (Join-Path $PSScriptRoot "dev-unregister-shell.ps1") -RegistryRoot $registryRoot
    foreach ($removedPath in @(
        (Join-Path $registryRoot "*\shell\Safe File Undo"),
        (Join-Path $registryRoot "Directory\shell\Safe File Undo"),
        (Join-Path $registryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo"),
        (Join-Path $registryRoot "CLSID\$clsid")
    )) {
        if (Test-Path $removedPath) {
            throw "Shell unregister left registry key behind: $removedPath"
        }
    }

    Write-Host "Safe File Undo shell registration test passed."
}
finally {
    if (Test-Path $registryRoot) {
        Remove-Item -Path $registryRoot -Recurse -Force
    }
}
