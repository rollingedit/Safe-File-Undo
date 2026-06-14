[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\Safe File Undo-win-x64"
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

function Resolve-ChecksumPath {
    param(
        [Parameter(Mandatory)]
        [string]$Path
    )

    $normalized = $Path.Trim()
    if ($normalized.StartsWith(".\")) {
        $normalized = $normalized.Substring(2)
    }

    if ([System.IO.Path]::IsPathRooted($normalized)) {
        return [System.IO.Path]::GetFullPath($normalized)
    }

    return [System.IO.Path]::GetFullPath((Join-Path $repoRoot $normalized))
}

$packagePath = Resolve-InputPath $PackageRoot
$packageParent = Split-Path -Parent $packagePath
$packageLeaf = Split-Path -Leaf $packagePath
$checksumsPath = Join-Path $packageParent "SHA256SUMS.txt"
$symbolsPath = Join-Path $packageParent "$packageLeaf-symbols.zip"

if (-not (Test-Path $packagePath)) {
    throw "Package root was not found: $packagePath"
}

if (-not (Test-Path $checksumsPath)) {
    throw "SHA256 checksums were not found: $checksumsPath"
}

if (-not (Test-Path $symbolsPath)) {
    throw "Symbols archive was not found: $symbolsPath"
}

$expectedFiles = @(
    Get-ChildItem -Path $packagePath -File -Recurse
    Get-Item -LiteralPath $symbolsPath
) | Sort-Object FullName -Unique

$expectedByPath = @{}
foreach ($file in $expectedFiles) {
    $expectedByPath[[System.IO.Path]::GetFullPath($file.FullName).ToLowerInvariant()] = $file.FullName
}

$seen = @{}
$lines = @(Get-Content -Path $checksumsPath | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
if ($lines.Count -eq 0) {
    throw "SHA256 checksums file is empty: $checksumsPath"
}

foreach ($line in $lines) {
    if ($line -notmatch '^([0-9a-fA-F]{64})\s\s(.+)$') {
        throw "Invalid checksum line: $line"
    }

    $expectedHash = $matches[1].ToLowerInvariant()
    $pathText = $matches[2]
    $targetPath = Resolve-ChecksumPath $pathText
    $key = $targetPath.ToLowerInvariant()

    if (-not $expectedByPath.ContainsKey($key)) {
        throw "Checksum references a file outside the package artifact set: $pathText"
    }

    if ($seen.ContainsKey($key)) {
        throw "Duplicate checksum entry: $pathText"
    }

    if (-not (Test-Path $targetPath)) {
        throw "Checksum target was not found: $pathText"
    }

    $actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $targetPath).Hash.ToLowerInvariant()
    if ($actualHash -ne $expectedHash) {
        throw "Checksum mismatch for $pathText. Expected $expectedHash, got $actualHash."
    }

    $seen[$key] = $true
}

foreach ($expectedPath in $expectedByPath.Keys) {
    if (-not $seen.ContainsKey($expectedPath)) {
        throw "SHA256 checksums missing package artifact: $($expectedByPath[$expectedPath])"
    }
}

Write-Host "Safe File Undo package checksum validation passed."
Write-Host "Checked artifacts: $($seen.Count)"
Write-Host "Checksums: $checksumsPath"
