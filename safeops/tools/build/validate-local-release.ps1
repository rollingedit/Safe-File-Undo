[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\Safe File Undo-win-x64",
    [switch]$SkipSandbox,
    [switch]$SkipLiveExplorerClick
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$packageScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\package-dev.ps1"
$releasePackageScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\package-release.ps1"
$releaseBundleTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-release-bundle.ps1"
$signingReadinessScript = Join-Path $repoRoot "safeops\tools\signing\sign-artifacts.ps1"
$localSigningScript = Join-Path $repoRoot "safeops\tools\signing\test-local-signing.ps1"
$checksumTest = Join-Path $repoRoot "safeops\tools\signing\test-package-checksums.ps1"
$liveExplorerClick = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-live-explorer-click.ps1"
$liveExplorerCtrlZ = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-live-explorer-ctrl-z.ps1"
$nativeExplorerOwnershipTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-native-explorer-operation-ownership.ps1"
$sandboxTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-windows-sandbox.ps1"

function Resolve-InputPath {
    param(
        [Parameter(Mandatory)]
        [string]$Path
    )

    if ([System.IO.Path]::IsPathRooted($Path)) {
        return $Path
    }

    return (Join-Path $repoRoot $Path)
}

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

function Invoke-Native {
    param(
        [Parameter(Mandatory)]
        [scriptblock]$Command
    )

    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code $LASTEXITCODE."
    }
}

function Wait-ForSandboxResult {
    param(
        [Parameter(Mandatory)]
        [string]$ResultPath
    )

    $deadline = (Get-Date).AddMinutes(12)
    while ((Get-Date) -lt $deadline) {
        if (Test-Path -LiteralPath $ResultPath) {
            $lines = @(Get-Content -LiteralPath $ResultPath)
            $failLine = $lines | Where-Object { $_.StartsWith("FAIL:", [StringComparison]::Ordinal) } | Select-Object -First 1
            if ($failLine) {
                throw "Windows Sandbox validation failed: $($lines -join [Environment]::NewLine)"
            }

            if ($lines | Where-Object { [string]::Equals($_, "PASS", [StringComparison]::Ordinal) }) {
                return $lines
            }
        }

        Start-Sleep -Seconds 5
    }

    if (Test-Path -LiteralPath $ResultPath) {
        $content = Get-Content -LiteralPath $ResultPath -Raw
        throw "Timed out waiting for Windows Sandbox PASS. Current result log: $content"
    }

    throw "Timed out waiting for Windows Sandbox result log: $ResultPath"
}

$packageRootFullPath = Resolve-InputPath $PackageRoot
$packageRootParent = Split-Path -Parent $packageRootFullPath
$packageRootLeaf = Split-Path -Leaf $packageRootFullPath
if (-not $packageRootLeaf.StartsWith("Safe File Undo-", [StringComparison]::OrdinalIgnoreCase)) {
    throw "PackageRoot folder must be named Safe File Undo-<runtime> so package-dev.ps1 can rebuild it: $PackageRoot"
}

$runtime = $packageRootLeaf.Substring("Safe File Undo-".Length)
if ([string]::IsNullOrWhiteSpace($runtime)) {
    throw "PackageRoot folder must include a runtime suffix, for example artifacts\Safe File Undo-win-x64."
}

if (-not (Test-Path $packageRootParent)) {
    New-Item -ItemType Directory -Path $packageRootParent -Force | Out-Null
}

$outputRoot = Get-RelativePath -BasePath $repoRoot -TargetPath $packageRootParent
$rebuiltPackageRoot = Join-Path $packageRootParent "Safe File Undo-$runtime"
$rebuiltPackageRootFullPath = [System.IO.Path]::GetFullPath($rebuiltPackageRoot)
$packageRootFullPath = [System.IO.Path]::GetFullPath($packageRootFullPath)
if (-not [string]::Equals($rebuiltPackageRootFullPath, $packageRootFullPath, [StringComparison]::OrdinalIgnoreCase)) {
    throw "PackageRoot must resolve to the package folder rebuilt by package-dev.ps1: $rebuiltPackageRootFullPath"
}

$PackageRoot = Get-RelativePath -BasePath $repoRoot -TargetPath $packageRootFullPath

Push-Location $repoRoot
try {
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $packageScript -OutputRoot $outputRoot -Runtime $runtime }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $releasePackageScript -OutputRoot $outputRoot -Runtime $runtime }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $releaseBundleTest -BundlePath (Join-Path $outputRoot "Safe File Undo-$runtime-local-release.zip") }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $checksumTest -PackageRoot $PackageRoot }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $signingReadinessScript -PackageRoot $PackageRoot -CheckOnly }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $localSigningScript }

    if (-not $SkipLiveExplorerClick) {
        Invoke-Native { powershell -ExecutionPolicy Bypass -File $liveExplorerClick -PackageRoot $PackageRoot -AllowUnsigned }
        Invoke-Native { powershell -ExecutionPolicy Bypass -File $liveExplorerCtrlZ -PackageRoot $PackageRoot }
        Invoke-Native { powershell -ExecutionPolicy Bypass -File $nativeExplorerOwnershipTest -PackageRoot $PackageRoot }
    }

    if (-not $SkipSandbox) {
        Invoke-Native { powershell -ExecutionPolicy Bypass -File $sandboxTest -PackageRoot $PackageRoot -AllowUnsigned -RunOwnedInputLive -Launch }
        $resultPath = Join-Path $repoRoot "artifacts\Sandbox\sandbox-result.txt"
        $result = Wait-ForSandboxResult -ResultPath $resultPath
        Write-Host ($result -join [Environment]::NewLine)
    }

    Write-Host "Safe File Undo local release validation passed."
}
finally {
    Pop-Location
}
