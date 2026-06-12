[CmdletBinding()]
param(
    [string]$Configuration = "Debug",
    [string]$Platform = "x64",
    [string]$SafeOpsExe = "SafeOps.exe"
)

$ErrorActionPreference = "Stop"

$clsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$shellDll = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\x64\$Configuration\SafeOps.ShellExt.dll"

if (-not (Test-Path $shellDll)) {
    throw "Shell extension DLL was not found: $shellDll. Run safeops/tools/build/verify.ps1 first."
}

$classRoot = "HKCU:\Software\Classes"
$clsidRoot = Join-Path $classRoot "CLSID\$clsid"
$inproc = Join-Path $clsidRoot "InprocServer32"

New-Item -Path $inproc -Force | Out-Null
Set-ItemProperty -Path $clsidRoot -Name "(default)" -Value "SafeOps Explorer Command"
Set-ItemProperty -Path $inproc -Name "(default)" -Value $shellDll
Set-ItemProperty -Path $inproc -Name "ThreadingModel" -Value "Apartment"

$targets = @(
    "HKCU:\Software\Classes\*\shell\SafeOps",
    "HKCU:\Software\Classes\Directory\shell\SafeOps"
)

foreach ($target in $targets) {
    New-Item -Path $target -Force | Out-Null
    Set-ItemProperty -Path $target -Name "MUIVerb" -Value "SafeOps..."
    Set-ItemProperty -Path $target -Name "ExplorerCommandHandler" -Value $clsid
    Set-ItemProperty -Path $target -Name "SafeOpsExe" -Value $SafeOpsExe
}

Write-Host "Registered SafeOps shell extension for the current user."
Write-Host "CLSID: $clsid"
Write-Host "DLL: $shellDll"
Write-Host "Restart Explorer or sign out/in if the context menu does not refresh immediately."
