[CmdletBinding()]
param(
    [string]$CertificateThumbprint = "",
    [string]$CertificatePath = "",
    [string]$CertificatePassword = $env:SAFEOPS_SIGNING_CERT_PASSWORD,
    [string]$PackageRoot = "artifacts\SafeOps-win-x64",
    [switch]$SkipSandbox,
    [switch]$SkipLiveExplorerClick
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$packageScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\package-dev.ps1"
$signingScript = Join-Path $repoRoot "safeops\tools\signing\sign-artifacts.ps1"
$signatureTest = Join-Path $repoRoot "safeops\tools\signing\test-signed-artifacts.ps1"
$liveExplorerClick = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-live-explorer-click.ps1"
$sandboxTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-windows-sandbox.ps1"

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

if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint) -and -not [string]::IsNullOrWhiteSpace($CertificatePath)) {
    throw "Use either CertificateThumbprint or CertificatePath, not both."
}

if ([string]::IsNullOrWhiteSpace($CertificateThumbprint) -and [string]::IsNullOrWhiteSpace($CertificatePath)) {
    throw "CertificateThumbprint or CertificatePath is required for release validation."
}

Push-Location $repoRoot
try {
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $packageScript }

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

    if (-not $SkipLiveExplorerClick) {
        Invoke-Native { powershell -ExecutionPolicy Bypass -File $liveExplorerClick -PackageRoot $PackageRoot -RegisterSparsePackage }
    }

    if (-not $SkipSandbox) {
        Invoke-Native { powershell -ExecutionPolicy Bypass -File $sandboxTest -PackageRoot $PackageRoot -RegisterSparsePackage -Launch }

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
                    Write-Host "SafeOps release validation passed."
                    return
                }
            }

            Start-Sleep -Seconds 5
        }

        throw "Timed out waiting for Windows Sandbox result log: $resultPath"
    }

    Write-Host "SafeOps release validation passed."
}
finally {
    Pop-Location
}
