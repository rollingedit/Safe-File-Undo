[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$OutputRoot = "artifacts"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$packageScript = Join-Path $PSScriptRoot "package-dev.ps1"
$setupProject = Join-Path $repoRoot "safeops\src\SafeOps.Setup\SafeOps.Setup.csproj"
$dotNetSdkResolver = Join-Path $repoRoot "safeops\tools\build\resolve-dotnet-sdk.ps1"
$outputRootPath = Join-Path $repoRoot $OutputRoot
$packageRoot = Join-Path $outputRootPath "Safe File Undo-$Runtime"
$checksumsPath = Join-Path $outputRootPath "SHA256SUMS.txt"
$symbolsPath = Join-Path $outputRootPath "Safe File Undo-$Runtime-symbols.zip"
$bundleStagingRoot = Join-Path $outputRootPath "release-staging"
$bundleRoot = Join-Path $bundleStagingRoot "Safe File Undo-$Runtime-local-release"
$bundlePath = Join-Path $outputRootPath "Safe File Undo-$Runtime-local-release.zip"
$bundleChecksumPath = "$bundlePath.sha256"
$setupPublishRoot = Join-Path $outputRootPath "SafeFileUndoSetup-publish"
$setupPath = Join-Path $outputRootPath "Safe File Undo Setup.exe"
$topLevelSparsePackage = Join-Path $outputRootPath "Safe File Undo.Sparse.msix"

. $dotNetSdkResolver
$dotnet = Initialize-SafeOpsDotNetSdk -RepoRoot $repoRoot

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

function Assert-CleanTrackedSourceTree {
    Push-Location $repoRoot
    try {
        $status = @(& git status --porcelain --untracked-files=no)
        if ($LASTEXITCODE -ne 0) {
            throw "Could not read git status before release packaging."
        }

        if ($status.Count -gt 0) {
            $details = ($status | Select-Object -First 20) -join [Environment]::NewLine
            throw "Refusing to build release artifacts from uncommitted tracked changes. Commit the public source/test milestone first, then rebuild the installer. Dirty tracked files:$([Environment]::NewLine)$details"
        }
    }
    finally {
        Pop-Location
    }
}

function Copy-RequiredItem {
    param(
        [Parameter(Mandatory)]
        [string]$Source,

        [Parameter(Mandatory)]
        [string]$Destination
    )

    if (-not (Test-Path -LiteralPath $Source)) {
        throw "Required release item was not found: $Source"
    }

    $parent = Split-Path -Parent $Destination
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    Copy-Item -LiteralPath $Source -Destination $Destination -Recurse -Force
}

Push-Location $repoRoot
try {
    Assert-CleanTrackedSourceTree
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $packageScript -Configuration $Configuration -Runtime $Runtime -OutputRoot $OutputRoot }

    if (Test-Path -LiteralPath $bundleStagingRoot) {
        Remove-Item -LiteralPath $bundleStagingRoot -Recurse -Force
    }

    if (Test-Path -LiteralPath $bundlePath) {
        Remove-Item -LiteralPath $bundlePath -Force
    }

    if (Test-Path -LiteralPath $bundleChecksumPath) {
        Remove-Item -LiteralPath $bundleChecksumPath -Force
    }

    if (Test-Path -LiteralPath $setupPublishRoot) {
        Remove-Item -LiteralPath $setupPublishRoot -Recurse -Force
    }

    if (Test-Path -LiteralPath $setupPath) {
        Remove-Item -LiteralPath $setupPath -Force
    }

    New-Item -ItemType Directory -Path $bundleRoot -Force | Out-Null
    Copy-RequiredItem -Source $packageRoot -Destination (Join-Path $bundleRoot "Safe File Undo-$Runtime")
    Copy-RequiredItem -Source $checksumsPath -Destination (Join-Path $bundleRoot "SHA256SUMS.txt")
    Copy-RequiredItem -Source $symbolsPath -Destination (Join-Path $bundleRoot "Safe File Undo-$Runtime-symbols.zip")

    $readme = @(
        "Safe File Undo Local Release",
        "",
        "Install:",
        "powershell -ExecutionPolicy Bypass -File .\Safe File Undo-$Runtime\tools\install.ps1 -PackageRoot .\Safe File Undo-$Runtime -AllowUnsigned",
        "",
        "Uninstall:",
        "powershell -ExecutionPolicy Bypass -File .\Safe File Undo-$Runtime\tools\uninstall.ps1",
        "",
        "Remove app data as well:",
        "powershell -ExecutionPolicy Bypass -File .\Safe File Undo-$Runtime\tools\uninstall.ps1 -RemoveData",
        "",
        "Package checksum validation:",
        "The installer validates package contents against SHA256SUMS.txt before copying files.",
        "",
        "Notes:",
        "- This local release is self-contained for $Runtime.",
        "- It uses the no-paid-signing path and must be installed with -AllowUnsigned.",
        "- Default uninstall removes app integration and binaries but preserves transaction and payload data.",
        "- Safe File Undo never inspects or predicts Explorer's private native Ctrl+Z stack.",
        "- Explorer filesystem Ctrl+Z always interjects through Safe File Undo.",
        "- Exact undo applies only to operations performed through Safe File Undo.",
        "- Active Explorer undo with no exact Safe File Undo record is a tracking miss, not a shippable fallback.",
        "- Current automated release gates have passed; user manual audit and push approval are still required."
    )
    Set-Content -Path (Join-Path $bundleRoot "LOCAL_RELEASE_README.txt") -Value $readme

    Compress-Archive -Path (Join-Path $bundleRoot "*") -DestinationPath $bundlePath -Force
    $bundleHash = Get-FileHash -Algorithm SHA256 -LiteralPath $bundlePath
    Set-Content -Path $bundleChecksumPath -Value "$($bundleHash.Hash.ToLowerInvariant())  $(Split-Path -Leaf $bundlePath)"

    Invoke-Native { & $dotnet publish $setupProject -c $Configuration -r $Runtime --self-contained true -o $setupPublishRoot /p:SetupPayloadZip="$bundlePath" }
    $publishedSetup = Join-Path $setupPublishRoot "Safe File Undo.Setup.exe"
    if (-not (Test-Path -LiteralPath $publishedSetup)) {
        throw "Published setup executable was not found: $publishedSetup"
    }

    Copy-Item -LiteralPath $publishedSetup -Destination $setupPath -Force
    $setupHash = Get-FileHash -Algorithm SHA256 -LiteralPath $setupPath
    Set-Content -Path "$setupPath.sha256" -Value "$($setupHash.Hash.ToLowerInvariant())  $(Split-Path -Leaf $setupPath)"

    if (Test-Path -LiteralPath $topLevelSparsePackage) {
        Remove-Item -LiteralPath $topLevelSparsePackage -Force
    }

    Write-Host "Safe File Undo local release bundle created: $bundlePath"
    Write-Host "Bundle checksum: $bundleChecksumPath"
    Write-Host "Safe File Undo setup executable created: $setupPath"
    Write-Host "Setup checksum: $setupPath.sha256"
}
finally {
    Pop-Location
}
