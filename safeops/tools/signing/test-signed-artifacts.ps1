[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\SafeOps-win-x64"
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
$manifestPath = Join-Path $packagePath "PACKAGE_MANIFEST.json"
$sparsePackagePath = Join-Path $packagePath "SafeOps.Sparse.msix"

if (-not (Test-Path $packagePath)) {
    throw "Package root was not found: $packagePath"
}

if (-not (Test-Path $manifestPath)) {
    throw "Package manifest was not found: $manifestPath"
}

if (-not (Test-Path $sparsePackagePath)) {
    throw "Sparse package was not found: $sparsePackagePath"
}

$manifest = Get-Content -Raw -Path $manifestPath | ConvertFrom-Json
if ($manifest.signed -ne $true) {
    throw "Package manifest is not marked signed."
}

if ([string]::IsNullOrWhiteSpace($manifest.certificateSubject)) {
    throw "Package manifest is missing certificateSubject."
}

$targets = @(
    Get-ChildItem -Path $packagePath -File -Recurse |
        Where-Object { $_.Extension -in ".exe", ".dll" }
    Get-Item -LiteralPath $sparsePackagePath
) | Sort-Object FullName -Unique

foreach ($target in $targets) {
    $signature = Get-AuthenticodeSignature -LiteralPath $target.FullName
    if ($signature.Status -ne "Valid") {
        throw "Invalid signature for $($target.FullName): $($signature.Status) $($signature.StatusMessage)"
    }
}

Write-Host "SafeOps signed artifact validation passed."
Write-Host "Signed artifacts: $($targets.Count)"
Write-Host "Certificate: $($manifest.certificateSubject)"
