[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\SafeOps-win-x64",
    [string]$CertificateThumbprint = "",
    [switch]$CheckOnly
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$packagePath = Join-Path $repoRoot $PackageRoot
$checksumsPath = Join-Path $repoRoot "artifacts\SHA256SUMS.txt"
$symbolsPath = Join-Path $repoRoot "artifacts\SafeOps-win-x64-symbols.zip"

if (-not (Test-Path $packagePath)) {
    throw "Package root was not found: $packagePath. Run safeops/src/SafeOps.Packaging/package-dev.ps1 first."
}

if (-not (Test-Path $checksumsPath)) {
    throw "SHA256 checksums were not found: $checksumsPath."
}

if (-not (Test-Path $symbolsPath)) {
    throw "Symbols archive was not found: $symbolsPath."
}

$signTargets = Get-ChildItem -Path $packagePath -File -Recurse |
    Where-Object { $_.Extension -in ".exe", ".dll" } |
    Sort-Object FullName

if ($signTargets.Count -eq 0) {
    throw "No signable binaries were found under $packagePath."
}

if ($CheckOnly) {
    Write-Host "Signing readiness check passed."
    Write-Host "Signable binaries: $($signTargets.Count)"
    Write-Host "Symbols: $symbolsPath"
    Write-Host "Checksums: $checksumsPath"
    return
}

if ([string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
    throw "CertificateThumbprint is required unless -CheckOnly is used."
}

$signtool = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -like "*\x64\signtool.exe" } |
    Select-Object -First 1 -ExpandProperty FullName

if ([string]::IsNullOrWhiteSpace($signtool)) {
    throw "signtool.exe was not found. Install the Windows SDK signing tools."
}

foreach ($target in $signTargets) {
    & $signtool sign /sha1 $CertificateThumbprint /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $target.FullName
    if ($LASTEXITCODE -ne 0) {
        throw "Signing failed for $($target.FullName)."
    }
}

Write-Host "Signed $($signTargets.Count) binaries."
