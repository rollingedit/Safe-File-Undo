[CmdletBinding()]
param(
    [string]$CertificateThumbprint = "",
    [string]$CertificatePath = "",
    [string]$CertificatePassword = $env:SAFEOPS_SIGNING_CERT_PASSWORD,
    [string]$PackageRoot = "artifacts\Safe File Undo-win-x64",
    [switch]$SkipSandbox,
    [switch]$SkipLiveExplorerClick
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$packageScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\package-dev.ps1"
$signingScript = Join-Path $repoRoot "safeops\tools\signing\sign-artifacts.ps1"
$signatureTest = Join-Path $repoRoot "safeops\tools\signing\test-signed-artifacts.ps1"
$checksumTest = Join-Path $repoRoot "safeops\tools\signing\test-package-checksums.ps1"
$liveExplorerClick = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-live-explorer-click.ps1"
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

$PackageRoot = Get-RelativePath -BasePath $repoRoot -TargetPath $packageRootParent
$PackageRoot = Join-Path $PackageRoot "Safe File Undo-$runtime"

if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint) -and -not [string]::IsNullOrWhiteSpace($CertificatePath)) {
    throw "Use either CertificateThumbprint or CertificatePath, not both."
}

if ([string]::IsNullOrWhiteSpace($CertificateThumbprint) -and [string]::IsNullOrWhiteSpace($CertificatePath)) {
    throw "CertificateThumbprint or CertificatePath is required for release validation."
}

Push-Location $repoRoot
try {
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $packageScript -OutputRoot $outputRoot -Runtime $runtime }

    if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
        Invoke-Native { powershell -ExecutionPolicy Bypass -File $signingScript -PackageRoot $PackageRoot -CertificateThumbprint $CertificateThumbprint }
    }
    else {
        if ([string]::IsNullOrWhiteSpace($CertificatePassword)) {
            Invoke-Native { powershell -ExecutionPolicy Bypass -File $signingScript -PackageRoot $PackageRoot -CertificatePath $CertificatePath }
        }
        else {
            Invoke-Native { powershell -ExecutionPolicy Bypass -File $signingScript -PackageRoot $PackageRoot -CertificatePath $CertificatePath -CertificatePassword $CertificatePassword }
        }
    }

    Invoke-Native { powershell -ExecutionPolicy Bypass -File $signatureTest -PackageRoot $PackageRoot }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $checksumTest -PackageRoot $PackageRoot }

    if (-not $SkipLiveExplorerClick) {
        Invoke-Native { powershell -ExecutionPolicy Bypass -File $liveExplorerClick -PackageRoot $PackageRoot -RegisterSparsePackage }
        Invoke-Native { powershell -ExecutionPolicy Bypass -File $nativeExplorerOwnershipTest -PackageRoot $PackageRoot }
    }

    if (-not $SkipSandbox) {
        Invoke-Native { powershell -ExecutionPolicy Bypass -File $sandboxTest -PackageRoot $PackageRoot -RegisterSparsePackage -RunOwnedInputLive -Launch }

        $resultPath = Join-Path $repoRoot "artifacts\Sandbox\sandbox-result.txt"
        $deadline = (Get-Date).AddMinutes(8)
        while ((Get-Date) -lt $deadline) {
            if (Test-Path $resultPath) {
                $result = Get-Content -Raw -Path $resultPath
                if ($result -match "FAIL:") {
                    throw "Windows Sandbox validation failed: $result"
                }

                if ($result -match "PASS") {
                    Write-Host $result
                    Write-Host "Safe File Undo release validation passed."
                    return
                }
            }

            Start-Sleep -Seconds 5
        }

        throw "Timed out waiting for Windows Sandbox result log: $resultPath"
    }

    Write-Host "Safe File Undo release validation passed."
}
finally {
    Pop-Location
}
