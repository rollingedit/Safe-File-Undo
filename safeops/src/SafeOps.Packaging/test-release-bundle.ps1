[CmdletBinding()]
param(
    [string]$BundlePath = "artifacts\SafeOps-win-x64-local-release.zip"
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

$bundleFullPath = Resolve-InputPath $BundlePath
$bundleChecksumPath = "$bundleFullPath.sha256"

if (-not (Test-Path -LiteralPath $bundleChecksumPath)) {
    throw "Bundle checksum was not found: $bundleChecksumPath"
}

$expectedLine = Get-Content -Path $bundleChecksumPath -TotalCount 1
$expectedHash = ($expectedLine -split '\s+')[0]
$actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $bundleFullPath).Hash.ToLowerInvariant()
if (-not [string]::Equals($expectedHash, $actualHash, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Bundle checksum mismatch for $bundleFullPath"
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($bundleFullPath)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('/', '\') })
}
finally {
    $archive.Dispose()
}

$requiredEntries = @(
    "SafeOps-win-x64\SafeOps.exe",
    "SafeOps-win-x64\SafeOps.Desktop.exe",
    "SafeOps-win-x64\SafeOps.ShellExt.dll",
    "SafeOps-win-x64\PACKAGE_MANIFEST.json",
    "SafeOps-win-x64\RELEASE_NOTES.txt",
    "SafeOps-win-x64\tools\install.ps1",
    "SafeOps-win-x64\tools\uninstall.ps1",
    "SafeOps-win-x64\docs\privacy.md",
    "SHA256SUMS.txt",
    "SafeOps-win-x64-symbols.zip",
    "LOCAL_RELEASE_README.txt"
)

foreach ($entry in $requiredEntries) {
    if ($entries -notcontains $entry) {
        throw "Release bundle is missing required entry: $entry"
    }
}

Write-Host "SafeOps local release bundle validation passed."
Write-Host "Bundle: $bundleFullPath"
