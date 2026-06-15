[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\Safe File Undo-win-x64",
    [switch]$AllowUnsigned,
    [switch]$RegisterSparsePackage,
    [switch]$Launch,
    [switch]$RunOwnedInputLive,
    [switch]$ManualFailureStressOnly,
    [switch]$AllowExistingSandbox
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$artifactsRoot = Resolve-Path (Join-Path $repoRoot "artifacts")
$sandboxRoot = Join-Path $artifactsRoot "Sandbox"
$runnerPath = Join-Path $sandboxRoot "run-safe-file-undo-sandbox.ps1"
$wsbPath = Join-Path $sandboxRoot "Safe File Undo Sandbox.wsb"
$resultPath = Join-Path $sandboxRoot "sandbox-result.txt"
$ownedInputLiveSource = Join-Path $PSScriptRoot "test-live-explorer-owned-input.ps1"
$ownedInputLiveRunner = Join-Path $sandboxRoot "test-live-explorer-owned-input.ps1"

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

if (-not (Test-Path (Join-Path $packageRootPath "Safe File Undo.exe"))) {
    throw "Safe File Undo package was not found at $packageRootPath. Run package-dev.ps1 first."
}

New-Item -ItemType Directory -Path $sandboxRoot -Force | Out-Null
if (Test-Path $resultPath) {
    Remove-Item -LiteralPath $resultPath -Force
}

if ($RunOwnedInputLive) {
    Copy-Item -LiteralPath $ownedInputLiveSource -Destination $ownedInputLiveRunner -Force
}

$runner = @'
$ErrorActionPreference = "Stop"

$desktopArtifacts = Join-Path $env:USERPROFILE "Desktop\artifacts"
$packageRoot = __SANDBOX_PACKAGE_ROOT__
$resultPath = Join-Path $desktopArtifacts "Sandbox\sandbox-result.txt"
$installRoot = Join-Path $env:LOCALAPPDATA "SafeOps\App"
$manifest = Join-Path $env:TEMP "safe-file-undo-sandbox-explorer.txt"

function Invoke-SafeOps {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments,
        [int]$TimeoutSeconds = 60
    )

    $exe = Join-Path $installRoot "Safe File Undo.exe"
    $label = $Arguments -join ' '
    "START $label" | Add-Content -Path $resultPath
    $process = Start-Process -FilePath $exe -ArgumentList $Arguments -PassThru -WindowStyle Hidden
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        try {
            $process.Kill()
        }
        catch {
        }

        throw "Safe File Undo command timed out after ${TimeoutSeconds}s: $label"
    }

    if ($process.ExitCode -ne 0) {
        throw "Safe File Undo command failed with exit code $($process.ExitCode): $label"
    }

    "PASS $label" | Add-Content -Path $resultPath
}

try {
    New-Item -ItemType Directory -Path (Split-Path -Parent $resultPath) -Force | Out-Null
    "Safe File Undo Windows Sandbox verification started: $([DateTimeOffset]::Now.ToString('O'))" | Set-Content -Path $resultPath
    $installParameters = @{
        PackageRoot = $packageRoot
        InstallRoot = $installRoot
        NoLaunch = $true
    }
    if (__ALLOW_UNSIGNED__) {
        $installParameters.AllowUnsigned = $true
    }
    if (__REGISTER_SPARSE_PACKAGE__) {
        $installParameters.RegisterSparsePackage = $true
    }

    & (Join-Path $packageRoot "tools\install.ps1") @installParameters
    "Installed" | Add-Content -Path $resultPath

    Invoke-SafeOps -Arguments @("--self-test-launch")
    Invoke-SafeOps -Arguments @("--self-test-single-instance")
    Invoke-SafeOps -Arguments @("--self-test-owned-explorer-operation")

    if (__RUN_OWNED_INPUT_LIVE__) {
        $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT = Join-Path $desktopArtifacts "Sandbox\OwnedInputLive"
        if (Test-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT) {
            Remove-Item -LiteralPath $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT -Recurse -Force
        }
        New-Item -ItemType Directory -Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT -Force | Out-Null

        "START owned-input-live" | Add-Content -Path $resultPath
        "entered live-owned-input launcher: $([DateTimeOffset]::Now.ToString('O'))" | Set-Content -Path (Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "launcher.log")
        $liveScript = Join-Path $desktopArtifacts "Sandbox\test-live-explorer-owned-input.ps1"
        $liveStdout = Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "live-owned-input.stdout.log"
        $liveStderr = Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "live-owned-input.stderr.log"
        $liveWrapper = Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "run-live-owned-input.ps1"
        @"
`$ErrorActionPreference = "Stop"
"wrapper-start: `$([DateTimeOffset]::Now.ToString('O'))" | Add-Content -Path (Join-Path `$env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "launcher.log")
"script: $liveScript" | Add-Content -Path (Join-Path `$env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "launcher.log")
`$liveArgs = @("-PackageRoot", "$installRoot", "-AllowForegroundAutomation", "-UseDefaultAppData")
if (__MANUAL_FAILURE_STRESS_ONLY__) {
    `$liveArgs += "-ManualFailureStressOnly"
}
& "$liveScript" @liveArgs
"wrapper-end: `$([DateTimeOffset]::Now.ToString('O')) exit=`$LASTEXITCODE" | Add-Content -Path (Join-Path `$env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "launcher.log")
if (`$LASTEXITCODE -ne `$null -and `$LASTEXITCODE -ne 0) { exit `$LASTEXITCODE }
"@ | Set-Content -Path $liveWrapper
        $liveProcess = Start-Process -FilePath "powershell.exe" -ArgumentList @(
            "-NoProfile",
            "-Sta",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            $liveWrapper
        ) -PassThru -WindowStyle Hidden -RedirectStandardOutput $liveStdout -RedirectStandardError $liveStderr
        if (-not $liveProcess.WaitForExit(1200000)) {
            try {
                $liveProcess.Kill()
            }
            catch {
            }

            throw "Live owned-input Explorer validation timed out after 1200s. See $liveStdout and $liveStderr."
        }

        $livePassMarker = Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "owned-input-live.pass"
        if (-not (Test-Path -LiteralPath $livePassMarker)) {
            if ($liveProcess.ExitCode -ne 0) {
                throw "Live owned-input Explorer validation failed with exit code $($liveProcess.ExitCode)."
            }

            throw "Live owned-input Explorer validation did not write a fresh pass marker."
        }

        if ($liveProcess.ExitCode -ne $null -and $liveProcess.ExitCode -ne 0) {
            throw "Live owned-input Explorer validation failed with exit code $($liveProcess.ExitCode)."
        }

        "OwnedInputLivePASS" | Add-Content -Path $resultPath
    }

    Invoke-SafeOps -Arguments @("--ui", "--self-test-explorer-ctrl-z-ui")
    Invoke-SafeOps -Arguments @("--self-test-notification-actions")

    Set-Content -Path $manifest -Value @("C:\Temp\safe-file-undo-sandbox.txt")
    Invoke-SafeOps -Arguments @("--from-explorer", "--manifest", $manifest)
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
$trueLiteral = '$' + 'true'
$falseLiteral = '$' + 'false'
$escapedTrueLiteral = '`$true'
$escapedFalseLiteral = '`$false'
$runner = $runner.Replace("__ALLOW_UNSIGNED__", $(if ($AllowUnsigned.IsPresent) { $trueLiteral } else { $falseLiteral }))
$runner = $runner.Replace("__REGISTER_SPARSE_PACKAGE__", $(if ($RegisterSparsePackage.IsPresent) { $trueLiteral } else { $falseLiteral }))
$runner = $runner.Replace("__RUN_OWNED_INPUT_LIVE__", $(if ($RunOwnedInputLive.IsPresent) { $trueLiteral } else { $falseLiteral }))
$runner = $runner.Replace("__MANUAL_FAILURE_STRESS_ONLY__", $(if ($ManualFailureStressOnly.IsPresent) { $escapedTrueLiteral } else { $escapedFalseLiteral }))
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
    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "&amp; (Join-Path `$env:USERPROFILE 'Desktop\artifacts\Sandbox\run-safe-file-undo-sandbox.ps1')"</Command>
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

    $existingSandbox = @(Get-Process WindowsSandbox,WindowsSandboxClient -ErrorAction SilentlyContinue)
    if ($existingSandbox.Count -gt 0 -and -not $AllowExistingSandbox) {
        $processList = ($existingSandbox | ForEach-Object { "$($_.ProcessName)($($_.Id))" }) -join ", "
        throw "Windows Sandbox is already running: $processList. Close the existing Sandbox session or rerun with -AllowExistingSandbox if you intentionally want to reuse the active Sandbox environment."
    }

    Start-Process -FilePath $sandboxExe -ArgumentList "`"$wsbPath`""
    Write-Host "Windows Sandbox launched. Check the result log after the Sandbox run finishes."
}
