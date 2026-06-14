[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\Safe File Undo-win-x64",
    [string]$CertificateThumbprint = "",
    [string]$CertificatePath = "",
    [string]$CertificatePassword = $env:SAFEOPS_SIGNING_CERT_PASSWORD,
    [switch]$SkipTimestamp,
    [switch]$CheckOnly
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

$packagePath = Resolve-InputPath $PackageRoot
$packageParent = Split-Path -Parent $packagePath
$packageLeaf = Split-Path -Leaf $packagePath
$checksumsPath = Join-Path $packageParent "SHA256SUMS.txt"
$symbolsPath = Join-Path $packageParent "$packageLeaf-symbols.zip"
$manifestPath = Join-Path $packagePath "PACKAGE_MANIFEST.json"
$sparsePackageScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\build-sparse-package.ps1"
$sparsePackagePath = Join-Path $packagePath "Safe File Undo.Sparse.msix"
$sparsePackageOutputPath = Join-Path $packageParent "Safe File Undo.Sparse.msix"

function Get-RelativePath {
    param(
        [Parameter(Mandatory)]
        [string]$BasePath,

        [Parameter(Mandatory)]
        [string]$TargetPath
    )

    $baseUri = [Uri]((Resolve-Path $BasePath).Path.TrimEnd('\') + '\')
    $targetUri = [Uri](Resolve-Path $TargetPath).Path
    return [Uri]::UnescapeDataString($baseUri.MakeRelativeUri($targetUri).ToString()).Replace('/', '\')
}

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
    throw "Safe File Undo sparse package was not found: $sparsePackagePath."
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

if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint) -and -not [string]::IsNullOrWhiteSpace($CertificatePath)) {
    throw "Use either CertificateThumbprint or CertificatePath, not both."
}

if ([string]::IsNullOrWhiteSpace($CertificateThumbprint) -and [string]::IsNullOrWhiteSpace($CertificatePath)) {
    throw "CertificateThumbprint or CertificatePath is required unless -CheckOnly is used."
}

$signtool = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -like "*\x64\signtool.exe" } |
    Select-Object -First 1 -ExpandProperty FullName

if ([string]::IsNullOrWhiteSpace($signtool)) {
    throw "signtool.exe was not found. Install the Windows SDK signing tools."
}

foreach ($target in $signTargets) {
    if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
        $certificateArguments = @("sign", "/sha1", $CertificateThumbprint, "/fd", "SHA256")
        if (-not $SkipTimestamp) {
            $certificateArguments += @("/tr", "http://timestamp.digicert.com", "/td", "SHA256")
        }

        $certificateArguments += $target.FullName
        & $signtool @certificateArguments
    }
    else {
        if (-not (Test-Path $CertificatePath)) {
            throw "CertificatePath was not found: $CertificatePath"
        }

        $certificateArguments = @("sign", "/f", $CertificatePath, "/fd", "SHA256")
        if (-not [string]::IsNullOrWhiteSpace($CertificatePassword)) {
            $certificateArguments += @("/p", $CertificatePassword)
        }

        if (-not $SkipTimestamp) {
            $certificateArguments += @("/tr", "http://timestamp.digicert.com", "/td", "SHA256")
        }

        $certificateArguments += $target.FullName
        & $signtool @certificateArguments
    }

    if ($LASTEXITCODE -ne 0) {
        throw "Signing failed for $($target.FullName)."
    }
}

$certificateSubject = ""
if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
    $certificate = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My -ErrorAction SilentlyContinue |
        Where-Object { $_.Thumbprint -eq $CertificateThumbprint } |
        Select-Object -First 1
    if ($null -eq $certificate) {
        throw "Signing certificate was not found in CurrentUser or LocalMachine certificate stores: $CertificateThumbprint"
    }

    $certificateSubject = $certificate.Subject
}
else {
    $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet
    $certificate = if ([string]::IsNullOrWhiteSpace($CertificatePassword)) {
        [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($CertificatePath, "", $flags)
    }
    else {
        [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($CertificatePath, $CertificatePassword, $flags)
    }

    $certificateSubject = $certificate.Subject
}

$sparseOutputRoot = Get-RelativePath -BasePath $repoRoot -TargetPath $packageParent
$sparseArguments = @("-ExecutionPolicy", "Bypass", "-File", $sparsePackageScript, "-OutputRoot", $sparseOutputRoot, "-Publisher", $certificateSubject)
if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
    $sparseArguments += @("-CertificateThumbprint", $CertificateThumbprint)
}
else {
    $sparseArguments += @("-CertificatePath", $CertificatePath)
    if (-not [string]::IsNullOrWhiteSpace($CertificatePassword)) {
        $sparseArguments += @("-CertificatePassword", $CertificatePassword)
    }
}

if ($SkipTimestamp) {
    $sparseArguments += "-SkipTimestamp"
}

& powershell @sparseArguments
if ($LASTEXITCODE -ne 0) {
    throw "Sparse package build/signing failed."
}

Copy-Item -LiteralPath $sparsePackageOutputPath -Destination $sparsePackagePath -Force

$manifest = Get-Content -Raw -Path $manifestPath | ConvertFrom-Json
$manifest.signed = $true
$manifest | Add-Member -NotePropertyName "signedAtUtc" -NotePropertyValue ((Get-Date).ToUniversalTime().ToString("O")) -Force
if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
    $manifest | Add-Member -NotePropertyName "certificateThumbprint" -NotePropertyValue $CertificateThumbprint -Force
}

$manifest | Add-Member -NotePropertyName "certificateSubject" -NotePropertyValue $certificateSubject -Force
$manifest | ConvertTo-Json -Depth 4 | Set-Content -Path $manifestPath

Write-Checksums -PackagePath $packagePath -SymbolsPath $symbolsPath -Destination $checksumsPath

Write-Host "Signed $($signTargets.Count) binaries."
Write-Host "Updated package manifest: $manifestPath"
Write-Host "Updated checksums: $checksumsPath"
