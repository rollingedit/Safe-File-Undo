[CmdletBinding()]
param(
    [string]$OutputRoot = "artifacts",
    [string]$Publisher = "CN=Safe File Undo",
    [string]$Version = "0.0.1.0",
    [string]$CertificateThumbprint = "",
    [string]$CertificatePath = "",
    [string]$CertificatePassword = $env:SAFEOPS_SIGNING_CERT_PASSWORD,
    [switch]$SkipTimestamp
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$outputRootPath = Join-Path $repoRoot $OutputRoot
$stagingRoot = Join-Path $outputRootPath "Safe File Undo-sparse-staging"
$assetsRoot = Join-Path $stagingRoot "Assets"
$manifestPath = Join-Path $stagingRoot "AppxManifest.xml"
$sparsePackagePath = Join-Path $outputRootPath "Safe File Undo.Sparse.msix"
$clsid = "0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5"

function Get-WindowsSdkTool {
    param(
        [Parameter(Mandatory)]
        [string]$ToolName
    )

    $tool = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter $ToolName -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -like "*\x64\$ToolName" } |
        Sort-Object FullName -Descending |
        Select-Object -First 1 -ExpandProperty FullName

    if ([string]::IsNullOrWhiteSpace($tool)) {
        throw "$ToolName was not found. Install the Windows SDK."
    }

    return $tool
}

function Write-Png {
    param(
        [Parameter(Mandatory)]
        [string]$Path
    )

    Add-Type -AssemblyName System.Drawing
    $bitmap = New-Object System.Drawing.Bitmap 150, 150
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([System.Drawing.Color]::FromArgb(32, 96, 160))
        $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function Escape-Xml {
    param(
        [Parameter(Mandatory)]
        [string]$Value
    )

    return [Security.SecurityElement]::Escape($Value)
}

if (Test-Path $stagingRoot) {
    Remove-Item -LiteralPath $stagingRoot -Recurse -Force
}

New-Item -ItemType Directory -Path $assetsRoot -Force | Out-Null
Write-Png -Path (Join-Path $assetsRoot "StoreLogo.png")
Write-Png -Path (Join-Path $assetsRoot "Square44x44Logo.png")
Write-Png -Path (Join-Path $assetsRoot "Square150x150Logo.png")

$escapedPublisher = Escape-Xml $Publisher
$manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:uap10="http://schemas.microsoft.com/appx/manifest/uap/windows10/10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         xmlns:desktop4="http://schemas.microsoft.com/appx/manifest/desktop/windows10/4"
         xmlns:desktop5="http://schemas.microsoft.com/appx/manifest/desktop/windows10/5"
         xmlns:com="http://schemas.microsoft.com/appx/manifest/com/windows10"
         IgnorableNamespaces="uap uap10 rescap desktop4 desktop5 com">
  <Identity Name="SafeFileUndo" Publisher="$escapedPublisher" Version="$Version" ProcessorArchitecture="x64" />
  <Properties>
    <DisplayName>Safe File Undo</DisplayName>
    <PublisherDisplayName>Safe File Undo</PublisherDisplayName>
    <Logo>Assets\StoreLogo.png</Logo>
    <uap10:AllowExternalContent>true</uap10:AllowExternalContent>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.22621.0" />
  </Dependencies>
  <Capabilities>
    <rescap:Capability Name="runFullTrust" />
    <rescap:Capability Name="unvirtualizedResources" />
  </Capabilities>
  <Applications>
    <Application Id="SafeFileUndo" Executable="Safe File Undo.exe" uap10:TrustLevel="mediumIL" uap10:RuntimeBehavior="win32App">
      <uap:VisualElements DisplayName="Safe File Undo" Description="Safe File Undo" BackgroundColor="transparent" Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png" />
      <Extensions>
        <com:Extension Category="windows.comServer">
          <com:ComServer>
            <com:SurrogateServer DisplayName="Safe File Undo Explorer Command">
              <com:Class Id="$clsid" Path="Safe File Undo.ShellExt.dll" ThreadingModel="STA" />
            </com:SurrogateServer>
          </com:ComServer>
        </com:Extension>
        <desktop4:Extension Category="windows.fileExplorerContextMenus">
          <desktop4:FileExplorerContextMenus>
            <desktop5:ItemType Type="*">
              <desktop5:Verb Id="SafeFileUndoFile" Clsid="$clsid" />
            </desktop5:ItemType>
            <desktop5:ItemType Type="Directory">
              <desktop5:Verb Id="SafeFileUndoDirectory" Clsid="$clsid" />
            </desktop5:ItemType>
          </desktop4:FileExplorerContextMenus>
        </desktop4:Extension>
      </Extensions>
    </Application>
  </Applications>
</Package>
"@

$manifest | Set-Content -Path $manifestPath

if (Test-Path $sparsePackagePath) {
    Remove-Item -LiteralPath $sparsePackagePath -Force
}

$makeappx = Get-WindowsSdkTool "makeappx.exe"
& $makeappx pack /d $stagingRoot /p $sparsePackagePath /nv
if ($LASTEXITCODE -ne 0) {
    throw "Sparse package creation failed."
}

if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint) -and -not [string]::IsNullOrWhiteSpace($CertificatePath)) {
    throw "Use either CertificateThumbprint or CertificatePath, not both."
}

if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint) -or -not [string]::IsNullOrWhiteSpace($CertificatePath)) {
    $signtool = Get-WindowsSdkTool "signtool.exe"
    if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
        $certificateArguments = @("sign", "/sha1", $CertificateThumbprint, "/fd", "SHA256")
        if (-not $SkipTimestamp) {
            $certificateArguments += @("/tr", "http://timestamp.digicert.com", "/td", "SHA256")
        }

        $certificateArguments += $sparsePackagePath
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

        $certificateArguments += $sparsePackagePath
        & $signtool @certificateArguments
    }

    if ($LASTEXITCODE -ne 0) {
        throw "Sparse package signing failed: $sparsePackagePath"
    }
}

Write-Host "Safe File Undo sparse package created: $sparsePackagePath"
