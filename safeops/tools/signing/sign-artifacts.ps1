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
$manifestPath = Join-Path $packagePath "PACKAGE_MANIFEST.json"
$sparsePackageScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\build-sparse-package.ps1"
$sparsePackagePath = Join-Path $packagePath "SafeOps.Sparse.msix"

function Write-Checksums {
    param(
        [Parameter(Mandatory)]
        [string]$PackagePath,

        [Parameter(Mandatory)]
        [string]$SymbolsPath,

        [Parameter(Mandatory)]
        [string]$Destination
    )

    $files = @(
        Get-ChildItem -Path $PackagePath -File -Recurse
        Get-Item -LiteralPath $SymbolsPath
    ) | Sort-Object FullName

    $lines = foreach ($file in $files) {
        $hash = Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName
        $relative = Resolve-Path -Relative $file.FullName
        "$($hash.Hash.ToLowerInvariant())  $relative"
    }

    Set-Content -Path $Destination -Value $lines
}

if (-not (Test-Path $packagePath)) {
    throw "Package root was not found: $packagePath. Run safeops/src/SafeOps.Packaging/package-dev.ps1 first."
}

if (-not (Test-Path $checksumsPath)) {
    throw "SHA256 checksums were not found: $checksumsPath."
}

if (-not (Test-Path $symbolsPath)) {
    throw "Symbols archive was not found: $symbolsPath."
}

if (-not (Test-Path $manifestPath)) {
    throw "Package manifest was not found: $manifestPath."
}

if (-not (Test-Path $sparsePackagePath)) {
    throw "SafeOps sparse package was not found: $sparsePackagePath."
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
    Write-Host "Sparse package: $sparsePackagePath"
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

$certificate = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My -ErrorAction SilentlyContinue |
    Where-Object { $_.Thumbprint -eq $CertificateThumbprint } |
    Select-Object -First 1
if ($null -eq $certificate) {
    throw "Signing certificate was not found in CurrentUser or LocalMachine certificate stores: $CertificateThumbprint"
}

& powershell -ExecutionPolicy Bypass -File $sparsePackageScript -OutputRoot "artifacts" -Publisher $certificate.Subject -CertificateThumbprint $CertificateThumbprint
if ($LASTEXITCODE -ne 0) {
    throw "Sparse package build/signing failed."
}

Copy-Item -LiteralPath (Join-Path $repoRoot "artifacts\SafeOps.Sparse.msix") -Destination (Join-Path $packagePath "SafeOps.Sparse.msix") -Force

$manifest = Get-Content -Raw -Path $manifestPath | ConvertFrom-Json
$manifest.signed = $true
$manifest | Add-Member -NotePropertyName "signedAtUtc" -NotePropertyValue ((Get-Date).ToUniversalTime().ToString("O")) -Force
$manifest | Add-Member -NotePropertyName "certificateThumbprint" -NotePropertyValue $CertificateThumbprint -Force
$manifest | ConvertTo-Json -Depth 4 | Set-Content -Path $manifestPath

Write-Checksums -PackagePath $packagePath -SymbolsPath $symbolsPath -Destination $checksumsPath

Write-Host "Signed $($signTargets.Count) binaries."
Write-Host "Updated package manifest: $manifestPath"
Write-Host "Updated checksums: $checksumsPath"
