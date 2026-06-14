[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$OutputRoot = "artifacts"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$appProject = Join-Path $repoRoot "safeops\src\SafeOps.App\SafeOps.App.csproj"
$desktopProject = Join-Path $repoRoot "safeops\src\SafeOps.Desktop\SafeOps.Desktop.csproj"
$shellProject = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\SafeOps.ShellExt.vcxproj"
$iconPath = Join-Path $repoRoot "safeops\assets\Safe File Undo.ico"
$sparsePackageScript = Join-Path $PSScriptRoot "build-sparse-package.ps1"
$dotNetSdkResolver = Join-Path $repoRoot "safeops\tools\build\resolve-dotnet-sdk.ps1"
$outputRootPath = Join-Path $repoRoot $OutputRoot
$publishRoot = Join-Path $outputRootPath "Safe File Undo-$Runtime"
$checksumsPath = Join-Path $outputRootPath "SHA256SUMS.txt"
$releaseNotesPath = Join-Path $publishRoot "RELEASE_NOTES.txt"
$packageManifestPath = Join-Path $publishRoot "PACKAGE_MANIFEST.json"
$symbolsArchivePath = Join-Path $outputRootPath "Safe File Undo-$Runtime-symbols.zip"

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

function Get-VsInstallationPath {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    if (-not (Test-Path $vswhere)) {
        throw "vswhere.exe was not found. Install Visual Studio Build Tools."
    }

    $installationPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if ([string]::IsNullOrWhiteSpace($installationPath)) {
        throw "Visual Studio Build Tools with C++ x64 tools were not found."
    }

    return $installationPath
}

function Copy-PackageDocument {
    param(
        [Parameter(Mandatory)]
        [string]$Source,

        [Parameter(Mandatory)]
        [string]$Destination
    )

    if (-not (Test-Path $Source)) {
        throw "Required package document was not found: $Source"
    }

    $destinationParent = Split-Path -Parent $Destination
    New-Item -ItemType Directory -Path $destinationParent -Force | Out-Null
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
}

function Write-ReleaseNotes {
    param(
        [Parameter(Mandatory)]
        [string]$Destination,

        [Parameter(Mandatory)]
        [string]$Runtime,

        [Parameter(Mandatory)]
        [string]$Configuration
    )

    $commit = (& git rev-parse --short HEAD).Trim()
    $branch = (& git rev-parse --abbrev-ref HEAD).Trim()
    $builtAt = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'")

    $lines = @(
        "Safe File Undo Developer Package",
        "",
        "Build: $commit",
        "Branch: $branch",
        "Configuration: $Configuration",
        "Runtime: $Runtime",
        "Built: $builtAt",
        "",
        "Status:",
        "- Developer package for local verification.",
        "- Shell extension, app, installer scripts, public docs, license, and SHA256 checksums are included.",
        "- The release-named installer scripts validate SHA256 checksums and enforce signed binaries unless -AllowUnsigned is passed for local validation.",
        "",
        "Verification:",
        "- Run safeops/tools/build/verify.ps1 from the repository root before shipping.",
        "- Run safeops/tools/signing/sign-artifacts.ps1 -PackageRoot <package> -CheckOnly before signing.",
        "- Sign binaries before using tools/install.ps1 without -AllowUnsigned.",
        "",
        "Important:",
        "- Safe File Undo never inspects or predicts Explorer's private native Ctrl+Z stack.",
        "- Explorer filesystem Ctrl+Z always interjects through Safe File Undo.",
        "- Exact undo applies only to Safe File Undo-owned operations.",
        "- Active Explorer undo with no exact Safe File Undo record is a tracking miss, not a shippable fallback.",
        "- Current automated release gates have passed; user manual audit and push approval are still required."
    )

    Set-Content -Path $Destination -Value $lines
}

function New-SymbolsArchive {
    param(
        [Parameter(Mandatory)]
        [string]$PackageRoot,

        [Parameter(Mandatory)]
        [string]$Destination
    )

    $symbols = Get-ChildItem -Path $PackageRoot -File -Recurse -Filter *.pdb | Sort-Object FullName
    if ($symbols.Count -eq 0) {
        throw "No PDB symbol files were found under package root: $PackageRoot"
    }

    $symbolsRoot = Join-Path (Split-Path -Parent $Destination) "symbols-staging"
    if (Test-Path $symbolsRoot) {
        Remove-Item -LiteralPath $symbolsRoot -Recurse -Force
    }

    New-Item -ItemType Directory -Path $symbolsRoot -Force | Out-Null
    foreach ($symbol in $symbols) {
        $packageRootFull = (Resolve-Path $PackageRoot).Path.TrimEnd('\')
        $relative = $symbol.FullName.Substring($packageRootFull.Length).TrimStart('\')
        $target = Join-Path $symbolsRoot $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath $symbol.FullName -Destination $target -Force
    }

    if (Test-Path $Destination) {
        Remove-Item -LiteralPath $Destination -Force
    }

    Compress-Archive -Path (Join-Path $symbolsRoot "*") -DestinationPath $Destination -Force
    Remove-Item -LiteralPath $symbolsRoot -Recurse -Force
}

function Write-PackageManifest {
    param(
        [Parameter(Mandatory)]
        [string]$Destination,

        [Parameter(Mandatory)]
        [string]$Runtime,

        [Parameter(Mandatory)]
        [string]$Configuration,

        [Parameter(Mandatory)]
        [string[]]$RequiredFiles
    )

    $commit = (& git rev-parse --short HEAD).Trim()
    $branch = (& git rev-parse --abbrev-ref HEAD).Trim()
    $builtAt = (Get-Date).ToUniversalTime().ToString("O")
    $manifest = [ordered]@{
        name = "Safe File Undo"
        packageKind = "DeveloperPackage"
        version = "0.0.0-dev"
        commit = $commit
        branch = $branch
        configuration = $Configuration
        runtime = $Runtime
        builtAtUtc = $builtAt
        entryPoint = "Safe File Undo.exe"
        desktopEntryPoint = "Safe File Undo.Desktop.exe"
        shellExtension = "Safe File Undo.ShellExt.dll"
        notificationProtocol = "safefileundo"
        startupCommand = "Safe File Undo.Desktop.exe --tray-ui"
        signed = $false
        requiredFiles = $RequiredFiles
    }

    $manifest | ConvertTo-Json -Depth 4 | Set-Content -Path $Destination
}

$vsInstallationPath = Get-VsInstallationPath
$msbuild = Join-Path $vsInstallationPath "MSBuild\Current\Bin\amd64\MSBuild.exe"
if (-not (Test-Path $msbuild)) {
    throw "MSBuild was not found: $msbuild"
}

if (Test-Path $publishRoot) {
    Remove-Item -LiteralPath $publishRoot -Recurse -Force
}

if (Test-Path $symbolsArchivePath) {
    Remove-Item -LiteralPath $symbolsArchivePath -Force
}

New-Item -ItemType Directory -Path $publishRoot -Force | Out-Null

Push-Location $repoRoot
try {
    Invoke-Native { & $dotnet publish $appProject -c $Configuration -r $Runtime --self-contained true -o $publishRoot }
    Invoke-Native { & $dotnet publish $desktopProject -c $Configuration -r $Runtime --self-contained true -o $publishRoot }
    $publishedAppHost = Join-Path $publishRoot "Safe File Undo.App.exe"
    $publishedDesktopHost = Join-Path $publishRoot "Safe File Undo.Desktop.exe"
    if (-not (Test-Path $publishedAppHost)) {
        throw "Published app host was not found: $publishedAppHost"
    }

    if (-not (Test-Path $publishedDesktopHost)) {
        throw "Published desktop host was not found: $publishedDesktopHost"
    }

    Copy-Item -LiteralPath $publishedAppHost -Destination (Join-Path $publishRoot "Safe File Undo.exe") -Force
    Remove-Item -LiteralPath $publishedAppHost -Force
    $packagedDesktopHost = Join-Path $publishRoot "Safe File Undo.Desktop.exe"
    if (-not [string]::Equals(
        [System.IO.Path]::GetFullPath($publishedDesktopHost),
        [System.IO.Path]::GetFullPath($packagedDesktopHost),
        [StringComparison]::OrdinalIgnoreCase))
    {
        Copy-Item -LiteralPath $publishedDesktopHost -Destination $packagedDesktopHost -Force
        Remove-Item -LiteralPath $publishedDesktopHost -Force
    }
    Copy-PackageDocument -Source $iconPath -Destination (Join-Path $publishRoot "Safe File Undo.ico")
    Invoke-Native { & $msbuild $shellProject /p:Configuration=$Configuration /p:Platform=x64 /m }

    $shellDll = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\x64\$Configuration\Safe File Undo.ShellExt.dll"
    if (-not (Test-Path $shellDll)) {
        throw "Shell extension DLL was not found after build: $shellDll"
    }

    Copy-Item -LiteralPath $shellDll -Destination (Join-Path $publishRoot "Safe File Undo.ShellExt.dll") -Force
    $packageToolsRoot = Join-Path $publishRoot "tools"
    $packageTools = @("build-sparse-package.ps1", "dev-register-shell.ps1", "dev-unregister-shell.ps1", "repair-shell-registration.ps1", "register-protocol.ps1", "unregister-protocol.ps1", "register-startup.ps1", "unregister-startup.ps1", "install.ps1", "uninstall.ps1", "install-dev.ps1", "uninstall-dev.ps1", "test-live-explorer-registration.ps1", "test-live-explorer-click.ps1", "test-live-explorer-ctrl-z.ps1")
    foreach ($tool in $packageTools) {
        Copy-PackageDocument -Source (Join-Path $PSScriptRoot $tool) -Destination (Join-Path $packageToolsRoot $tool)
    }

    Copy-PackageDocument -Source (Join-Path $repoRoot "README.md") -Destination (Join-Path $publishRoot "README.md")
    Copy-PackageDocument -Source (Join-Path $repoRoot "LICENSE") -Destination (Join-Path $publishRoot "LICENSE.txt")

    $packageDocsRoot = Join-Path $publishRoot "docs"
    $packageDocs = @("privacy.md", "troubleshooting.md", "installer.md", "uninstall.md", "supported-filesystems.md", "exactness-contract.md", "platform.md")
    foreach ($doc in $packageDocs) {
        Copy-PackageDocument -Source (Join-Path $repoRoot "safeops\docs\$doc") -Destination (Join-Path $packageDocsRoot $doc)
    }

    Write-ReleaseNotes -Destination $releaseNotesPath -Runtime $Runtime -Configuration $Configuration
    $requiredFiles = @(
        "Safe File Undo.exe",
        "Safe File Undo.Desktop.exe",
        "Safe File Undo.ShellExt.dll",
        "Safe File Undo.Notifications.dll",
        "Safe File Undo.ico",
        "README.md",
        "LICENSE.txt",
        "RELEASE_NOTES.txt"
    ) + ($packageTools | ForEach-Object { "tools/$_" }) + ($packageDocs | ForEach-Object { "docs/$_" })
    Write-PackageManifest -Destination $packageManifestPath -Runtime $Runtime -Configuration $Configuration -RequiredFiles $requiredFiles
    New-SymbolsArchive -PackageRoot $publishRoot -Destination $symbolsArchivePath
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $sparsePackageScript -OutputRoot $OutputRoot }
    Copy-Item -LiteralPath (Join-Path $outputRootPath "Safe File Undo.Sparse.msix") -Destination (Join-Path $publishRoot "Safe File Undo.Sparse.msix") -Force

    $files = @(
        Get-ChildItem -Path $publishRoot -File -Recurse
        Get-Item -LiteralPath $symbolsArchivePath
    ) | Sort-Object FullName
    $lines = foreach ($file in $files) {
        $hash = Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName
        $relative = Resolve-Path -Relative $file.FullName
        "$($hash.Hash.ToLowerInvariant())  $relative"
    }

    New-Item -ItemType Directory -Path $outputRootPath -Force | Out-Null
    Set-Content -Path $checksumsPath -Value $lines

    Write-Host "Safe File Undo dev package created: $publishRoot"
    Write-Host "Symbols: $symbolsArchivePath"
    Write-Host "Checksums: $checksumsPath"
}
finally {
    Pop-Location
}
