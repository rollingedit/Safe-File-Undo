[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\SafeOps-win-x64",
    [switch]$AllowUnsigned,
    [switch]$RegisterSparsePackage,
    [switch]$Launch
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$artifactsRoot = Resolve-Path (Join-Path $repoRoot "artifacts")
$sandboxRoot = Join-Path $artifactsRoot "Sandbox"
$runnerPath = Join-Path $sandboxRoot "run-safeops-sandbox.ps1"
$wsbPath = Join-Path $sandboxRoot "SafeOpsSandbox.wsb"
$resultPath = Join-Path $sandboxRoot "sandbox-result.txt"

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

$packageRootPath = Resolve-InputPath $PackageRoot
$artifactsRootPath = $artifactsRoot.Path.TrimEnd('\')
if (-not $packageRootPath.StartsWith($artifactsRootPath + "\", [StringComparison]::OrdinalIgnoreCase)) {
    throw "PackageRoot must be under the mapped artifacts directory for Windows Sandbox validation: $packageRootPath"
}

$sandboxPackageRelativePath = $packageRootPath.Substring($artifactsRootPath.Length).TrimStart('\')
$sandboxPackageExpression = '$desktopArtifacts'
foreach ($part in ($sandboxPackageRelativePath -split '\\')) {
    if (-not [string]::IsNullOrWhiteSpace($part)) {
        $escapedPart = $part.Replace("'", "''")
        $sandboxPackageExpression = "Join-Path ($sandboxPackageExpression) '$escapedPart'"
    }
}

if (-not (Test-Path (Join-Path $packageRootPath "SafeOps.exe"))) {
    throw "SafeOps package was not found at $packageRootPath. Run package-dev.ps1 first."
}

$installArgumentExpressions = @(
    '"-PackageRoot"', '$packageRoot',
    '"-InstallRoot"', '$installRoot'
)
if ($AllowUnsigned) {
    $installArgumentExpressions += '"-AllowUnsigned"'
}

if ($RegisterSparsePackage) {
    $installArgumentExpressions += '"-RegisterSparsePackage"'
}

$installArgumentText = $installArgumentExpressions -join ", "

New-Item -ItemType Directory -Path $sandboxRoot -Force | Out-Null
if (Test-Path $resultPath) {
    Remove-Item -LiteralPath $resultPath -Force
}

$runner = @'
$ErrorActionPreference = "Stop"

$desktopArtifacts = Join-Path $env:USERPROFILE "Desktop\artifacts"
$packageRoot = __SANDBOX_PACKAGE_ROOT__
$resultPath = Join-Path $desktopArtifacts "Sandbox\sandbox-result.txt"
$installRoot = Join-Path $env:LOCALAPPDATA "SafeOps\App"
$manifest = Join-Path $env:TEMP "safeops-sandbox-explorer.txt"

function Invoke-SafeOps {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    $exe = Join-Path $installRoot "SafeOps.exe"
    & $exe @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "SafeOps command failed with exit code ${LASTEXITCODE}: $($Arguments -join ' ')"
    }
}

try {
    "SafeOps Windows Sandbox verification started: $([DateTimeOffset]::Now.ToString('O'))" | Set-Content -Path $resultPath
    $installArguments = @(__INSTALL_ARGUMENTS__)
    & (Join-Path $packageRoot "tools\install.ps1") @installArguments
    "Installed" | Add-Content -Path $resultPath

    Invoke-SafeOps -Arguments @("--self-test-launch")
    Invoke-SafeOps -Arguments @("--ui", "--self-test-desktop")
    Invoke-SafeOps -Arguments @("--ui", "--self-test-tray-ui")
    Invoke-SafeOps -Arguments @("--self-test-notification-actions")

    Set-Content -Path $manifest -Value @("C:\Temp\safeops-sandbox.txt")
    Invoke-SafeOps -Arguments @("--ui", "--self-test-explorer-ui", "--manifest", $manifest)
    if (Test-Path $manifest) {
        throw "Desktop Explorer activation manifest was not consumed inside Windows Sandbox."
    }

    & (Join-Path $packageRoot "tools\uninstall.ps1") -InstallRoot $installRoot
    if (Test-Path $installRoot) {
        throw "Uninstall left install root behind inside Windows Sandbox: $installRoot"
    }

    "PASS" | Add-Content -Path $resultPath
}
catch {
    "FAIL: $($_.Exception.Message)" | Add-Content -Path $resultPath
    throw
}
'@
$runner = $runner.Replace("__SANDBOX_PACKAGE_ROOT__", $sandboxPackageExpression)
$runner = $runner.Replace("__INSTALL_ARGUMENTS__", $installArgumentText)
Set-Content -Path $runnerPath -Value $runner

$escapedArtifacts = [System.Security.SecurityElement]::Escape($artifactsRoot.Path)
$wsb = @"
<Configuration>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$escapedArtifacts</HostFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "&amp; (Join-Path `$env:USERPROFILE 'Desktop\artifacts\Sandbox\run-safeops-sandbox.ps1')"</Command>
  </LogonCommand>
</Configuration>
"@
Set-Content -Path $wsbPath -Value $wsb

Write-Host "Windows Sandbox harness created."
Write-Host "WSB: $wsbPath"
Write-Host "Result log: $resultPath"

if ($Launch) {
    $sandboxExe = Join-Path $env:WINDIR "System32\WindowsSandbox.exe"
    if (-not (Test-Path $sandboxExe)) {
        throw "WindowsSandbox.exe was not found. Enable Windows Sandbox before launching this harness."
    }

    Start-Process -FilePath $sandboxExe -ArgumentList "`"$wsbPath`""
    Write-Host "Windows Sandbox launched. Check the result log after the Sandbox run finishes."
}
