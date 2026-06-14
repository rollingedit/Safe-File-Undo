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

function Invoke-ShellAssociationChanged {
    if (-not ("SafeFileUndoShellNotify" -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class SafeFileUndoShellNotify
{
    [DllImport("shell32.dll")]
    public static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
}
"@
    }

    [SafeFileUndoShellNotify]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)
}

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

if (-not (Test-Path $ShellDll)) {
    throw "Shell extension DLL was not found: $ShellDll. Run safeops/tools/build/verify.ps1 first."
}

if (-not (Test-Path -LiteralPath $RegistryRoot)) {
    New-Item -Path $RegistryRoot -Force | Out-Null
}
$clsidRoot = Join-Path $RegistryRoot "CLSID\$clsid"
$inproc = Join-Path $clsidRoot "InprocServer32"

New-Item -Path $inproc -Force | Out-Null
Set-ItemProperty -LiteralPath $clsidRoot -Name "(default)" -Value "Safe File Undo Explorer Command"
Set-ItemProperty -LiteralPath $inproc -Name "(default)" -Value $ShellDll
Set-ItemProperty -LiteralPath $inproc -Name "ThreadingModel" -Value "Apartment"

$targets = @(
    (Join-Path $RegistryRoot "*\shell\Safe File Undo"),
    (Join-Path $RegistryRoot "Directory\shell\Safe File Undo")
)

foreach ($target in $targets) {
    New-Item -Path $target -Force | Out-Null
    Set-ItemProperty -LiteralPath $target -Name "MUIVerb" -Value "Safe File Undo..."
    Set-ItemProperty -LiteralPath $target -Name "ExplorerCommandHandler" -Value $clsid
    Set-ItemProperty -LiteralPath $target -Name "SafeFileUndoExe" -Value $SafeFileUndoExe
}

$copyHookTargets = @(
    (Join-Path $RegistryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
    (Join-Path $RegistryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
    (Join-Path $RegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo")
)

foreach ($copyHook in $copyHookTargets) {
    New-Item -Path $copyHook -Force | Out-Null
    Set-ItemProperty -LiteralPath $copyHook -Name "(default)" -Value $clsid
}

Invoke-ShellAssociationChanged

Write-Host "Registered Safe File Undo shell extension for the current user."
Write-Host "CLSID: $clsid"
Write-Host "DLL: $ShellDll"
Write-Host "Explorer was notified that shell registrations changed."
