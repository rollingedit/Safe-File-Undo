[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$OutputRoot = "artifacts"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$appProject = Join-Path $repoRoot "safeops\src\SafeOps.App\SafeOps.App.csproj"
$shellProject = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\SafeOps.ShellExt.vcxproj"
$outputRootPath = Join-Path $repoRoot $OutputRoot
$publishRoot = Join-Path $outputRootPath "SafeOps-$Runtime"
$checksumsPath = Join-Path $outputRootPath "SHA256SUMS.txt"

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

$vsInstallationPath = Get-VsInstallationPath
$msbuild = Join-Path $vsInstallationPath "MSBuild\Current\Bin\amd64\MSBuild.exe"
if (-not (Test-Path $msbuild)) {
    throw "MSBuild was not found: $msbuild"
}

if (Test-Path $publishRoot) {
    Remove-Item -LiteralPath $publishRoot -Recurse -Force
}

New-Item -ItemType Directory -Path $publishRoot -Force | Out-Null

Push-Location $repoRoot
try {
    Invoke-Native { dotnet publish $appProject -c $Configuration -r $Runtime --self-contained false -o $publishRoot }
    Invoke-Native { & $msbuild $shellProject /p:Configuration=$Configuration /p:Platform=x64 /m }

    $shellDll = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\x64\$Configuration\SafeOps.ShellExt.dll"
    if (-not (Test-Path $shellDll)) {
        throw "Shell extension DLL was not found after build: $shellDll"
    }

    Copy-Item -LiteralPath $shellDll -Destination (Join-Path $publishRoot "SafeOps.ShellExt.dll") -Force

    $files = Get-ChildItem -Path $publishRoot -File -Recurse | Sort-Object FullName
    $lines = foreach ($file in $files) {
        $hash = Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName
        $relative = Resolve-Path -Relative $file.FullName
        "$($hash.Hash.ToLowerInvariant())  $relative"
    }

    New-Item -ItemType Directory -Path $outputRootPath -Force | Out-Null
    Set-Content -Path $checksumsPath -Value $lines

    Write-Host "SafeOps dev package created: $publishRoot"
    Write-Host "Checksums: $checksumsPath"
}
finally {
    Pop-Location
}
