[CmdletBinding()]
param(
    [string]$OutputRoot = "artifacts\LocalSignedProbe",
    [string]$Subject = "CN=SafeOps Local Test Signing",
    [int]$DaysValid = 7
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$packageScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\package-dev.ps1"
$signingScript = Join-Path $repoRoot "safeops\tools\signing\sign-artifacts.ps1"
$signatureTest = Join-Path $repoRoot "safeops\tools\signing\test-signed-artifacts.ps1"
$checksumTest = Join-Path $repoRoot "safeops\tools\signing\test-package-checksums.ps1"
$certificatePath = Join-Path $env:TEMP ("safeops-local-signing-" + [guid]::NewGuid().ToString("N") + ".cer")

function Remove-CurrentUserCertificate {
    param(
        [string]$Thumbprint = "",
        [string]$Subject = ""
    )

    foreach ($storeName in @(
        [System.Security.Cryptography.X509Certificates.StoreName]::My,
        [System.Security.Cryptography.X509Certificates.StoreName]::Root
    )) {
        $store = [System.Security.Cryptography.X509Certificates.X509Store]::new(
            $storeName,
            [System.Security.Cryptography.X509Certificates.StoreLocation]::CurrentUser)
        $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        try {
            $matches = @($store.Certificates | Where-Object {
                (-not [string]::IsNullOrWhiteSpace($Thumbprint) -and $_.Thumbprint -eq $Thumbprint) -or
                (-not [string]::IsNullOrWhiteSpace($Subject) -and $_.Subject -eq $Subject)
            })

            foreach ($match in $matches) {
                $store.Remove($match)
            }
        }
        finally {
            $store.Close()
        }
    }
}

function Resolve-PackageRoot {
    param(
        [Parameter(Mandatory)]
        [string]$Root
    )

    if ([System.IO.Path]::IsPathRooted($Root)) {
        $outputRootPath = $Root
    }
    else {
        $outputRootPath = Join-Path $repoRoot $Root
    }

    return Join-Path $outputRootPath "SafeOps-win-x64"
}

$thumbprint = ""
try {
    Remove-CurrentUserCertificate -Subject $Subject

    $certificate = New-SelfSignedCertificate `
        -Type CodeSigningCert `
        -Subject $Subject `
        -CertStoreLocation Cert:\CurrentUser\My `
        -KeyUsage DigitalSignature `
        -KeyExportPolicy Exportable `
        -NotAfter (Get-Date).AddDays($DaysValid)
    $thumbprint = $certificate.Thumbprint

    Export-Certificate -Cert $certificate -FilePath $certificatePath | Out-Null
    Import-Certificate -FilePath $certificatePath -CertStoreLocation Cert:\CurrentUser\Root | Out-Null

    powershell -ExecutionPolicy Bypass -File $packageScript -OutputRoot $OutputRoot
    $packageRoot = Resolve-PackageRoot -Root $OutputRoot

    powershell -ExecutionPolicy Bypass -File $signingScript -PackageRoot $packageRoot -CertificateThumbprint $thumbprint -SkipTimestamp
    powershell -ExecutionPolicy Bypass -File $signatureTest -PackageRoot $packageRoot
    powershell -ExecutionPolicy Bypass -File $checksumTest -PackageRoot $packageRoot

    Write-Host "SafeOps local signing validation passed."
    Write-Host "PackageRoot: $packageRoot"
}
finally {
    if (-not [string]::IsNullOrWhiteSpace($thumbprint)) {
        Remove-CurrentUserCertificate -Thumbprint $thumbprint
    }

    Remove-CurrentUserCertificate -Subject $Subject

    if (Test-Path $certificatePath) {
        Remove-Item -LiteralPath $certificatePath -Force
    }
}
