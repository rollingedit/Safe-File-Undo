[CmdletBinding()]
param(
    [string]$RegistryRoot = "HKCU:\Software\Classes"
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

$paths = @(
    (Join-Path $RegistryRoot "*\shell\Safe File Undo"),
    (Join-Path $RegistryRoot "Directory\shell\Safe File Undo"),
    (Join-Path $RegistryRoot "Directory\shellex\CopyHookHandlers\Safe File Undo"),
    (Join-Path $RegistryRoot "*\shellex\CopyHookHandlers\Safe File Undo"),
    (Join-Path $RegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo"),
    (Join-Path $RegistryRoot "*\shell\SafeOps"),
    (Join-Path $RegistryRoot "Directory\shell\SafeOps"),
    (Join-Path $RegistryRoot "Directory\shellex\CopyHookHandlers\SafeOps"),
    (Join-Path $RegistryRoot "*\shellex\CopyHookHandlers\SafeOps"),
    (Join-Path $RegistryRoot "AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps"),
    (Join-Path $RegistryRoot "CLSID\$clsid")
)

foreach ($path in $paths) {
    if (Test-Path -LiteralPath $path) {
        Remove-Item -LiteralPath $path -Recurse -Force
    }
}

Invoke-ShellAssociationChanged

Write-Host "Unregistered Safe File Undo shell extension for the current user."
