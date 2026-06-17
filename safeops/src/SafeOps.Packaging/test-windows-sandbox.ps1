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

function Write-ResultLine {
    param(
        [Parameter(Mandatory)]
        [string]$Line,
        [switch]$Reset
    )

    for ($attempt = 1; $attempt -le 20; $attempt++) {
        try {
            $mode = if ($Reset) { [System.IO.FileMode]::Create } else { [System.IO.FileMode]::OpenOrCreate }
            $stream = [System.IO.File]::Open($resultPath, $mode, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::ReadWrite)
            try {
                if (-not $Reset) {
                    [void]$stream.Seek(0, [System.IO.SeekOrigin]::End)
                }

                $writer = [System.IO.StreamWriter]::new($stream)
                try {
                    $writer.WriteLine($Line)
                    $writer.Flush()
                    return
                }
                finally {
                    $writer.Dispose()
                }
            }
            finally {
                $stream.Dispose()
            }
        }
        catch [System.IO.IOException] {
            Start-Sleep -Milliseconds (100 * $attempt)
        }
    }

    throw "Could not write sandbox result after retries: $Line"
}

function Invoke-SafeOps {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments,
        [int]$TimeoutSeconds = 60
    )

    $exe = Join-Path $installRoot "Safe File Undo.exe"
    $label = $Arguments -join ' '
    Write-ResultLine "START $label"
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

    Write-ResultLine "PASS $label"
}

try {
    New-Item -ItemType Directory -Path (Split-Path -Parent $resultPath) -Force | Out-Null
    Write-ResultLine "Safe File Undo Windows Sandbox verification started: $([DateTimeOffset]::Now.ToString('O'))" -Reset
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
    Write-ResultLine "Installed"

    Invoke-SafeOps -Arguments @("--self-test-launch")
    Invoke-SafeOps -Arguments @("--self-test-single-instance")
    Invoke-SafeOps -Arguments @("--self-test-owned-explorer-operation")

    if (__RUN_OWNED_INPUT_LIVE__) {
        $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT = Join-Path $desktopArtifacts "Sandbox\OwnedInputLive"
        if (Test-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT) {
            Remove-Item -LiteralPath $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT -Recurse -Force
        }
        New-Item -ItemType Directory -Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT -Force | Out-Null

        Write-ResultLine "START owned-input-live"
        "entered live-owned-input launcher: $([DateTimeOffset]::Now.ToString('O'))" | Set-Content -Path (Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "launcher.log")
        $liveScript = Join-Path $desktopArtifacts "Sandbox\test-live-explorer-owned-input.ps1"
        $liveStdout = Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "live-owned-input.stdout.log"
        $liveStderr = Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "live-owned-input.stderr.log"
        $liveWrapper = Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "run-live-owned-input.ps1"
        @"
`$ErrorActionPreference = "Stop"
"wrapper-start: `$([DateTimeOffset]::Now.ToString('O'))" | Add-Content -Path (Join-Path `$env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "launcher.log")
"script: $liveScript" | Add-Content -Path (Join-Path `$env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "launcher.log")
`$env:SAFEOPS_ALLOW_FOREGROUND_AUTOMATION = "1"
`$env:SAFEOPS_USE_DEFAULT_APPDATA = "1"
__MANUAL_FAILURE_STRESS_ENV__
& "$liveScript" -PackageRoot "$installRoot"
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
        $ownedInputLiveTimeoutSeconds = 3600
        $ownedInputIdleTimeoutSeconds = 180
        $liveDeadline = (Get-Date).AddSeconds($ownedInputLiveTimeoutSeconds)
        $liveLastProgressUtc = [DateTime]::UtcNow
        $liveLastProgressSignature = ""
        while (-not $liveProcess.HasExited) {
            $progressFiles = @($liveStdout, $liveStderr, (Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "live.log"), (Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "launcher.log")) |
                Where-Object { Test-Path -LiteralPath $_ }
            $progressSignature = ($progressFiles | ForEach-Object {
                $item = Get-Item -LiteralPath $_
                "$($item.FullName)|$($item.Length)|$($item.LastWriteTimeUtc.Ticks)"
            }) -join ";"
            if ($progressSignature -ne $liveLastProgressSignature) {
                $liveLastProgressSignature = $progressSignature
                $liveLastProgressUtc = [DateTime]::UtcNow
                Write-ResultLine "PROGRESS owned-input-live $([DateTimeOffset]::Now.ToString('O'))"
            }

            if ((Get-Date) -gt $liveDeadline) {
                try {
                    $liveProcess.Kill()
                }
                catch {
                }

                throw "Live owned-input Explorer validation timed out after ${ownedInputLiveTimeoutSeconds}s. See $liveStdout and $liveStderr."
            }

            if (([DateTime]::UtcNow - $liveLastProgressUtc).TotalSeconds -gt $ownedInputIdleTimeoutSeconds) {
                try {
                    $liveProcess.Kill()
                }
                catch {
                }

                throw "Live owned-input Explorer validation made no log/stdout/stderr progress for ${ownedInputIdleTimeoutSeconds}s. See $liveStdout and $liveStderr."
            }

            Start-Sleep -Seconds 2
            $liveProcess.Refresh()
        }

        $livePassMarker = Join-Path $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT "owned-input-live.pass"
        if (-not (Test-Path -LiteralPath $livePassMarker)) {
            if ($liveProcess.ExitCode -ne 0) {
                $stderrTail = if (Test-Path -LiteralPath $liveStderr) { ((Get-Content -LiteralPath $liveStderr -Tail 20 -ErrorAction SilentlyContinue) -join " | ") } else { "" }
                throw "Live owned-input Explorer validation failed with exit code $($liveProcess.ExitCode). $stderrTail"
            }

            throw "Live owned-input Explorer validation did not write a fresh pass marker."
        }

        if ($liveProcess.ExitCode -ne $null -and $liveProcess.ExitCode -ne 0) {
            throw "Live owned-input Explorer validation failed with exit code $($liveProcess.ExitCode)."
        }

        Write-ResultLine "OwnedInputLivePASS"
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

    Write-ResultLine "PASS"
}
catch {
    Write-ResultLine "FAIL: $($_.Exception.Message)"
    throw
}
'@
$runner = $runner.Replace("__SANDBOX_PACKAGE_ROOT__", $sandboxPackageExpression)
$trueLiteral = '$' + 'true'
$falseLiteral = '$' + 'false'
$runner = $runner.Replace("__ALLOW_UNSIGNED__", $(if ($AllowUnsigned.IsPresent) { $trueLiteral } else { $falseLiteral }))
$runner = $runner.Replace("__REGISTER_SPARSE_PACKAGE__", $(if ($RegisterSparsePackage.IsPresent) { $trueLiteral } else { $falseLiteral }))
$runner = $runner.Replace("__RUN_OWNED_INPUT_LIVE__", $(if ($RunOwnedInputLive.IsPresent) { $trueLiteral } else { $falseLiteral }))
$runner = $runner.Replace("__MANUAL_FAILURE_STRESS_ENV__", $(if ($ManualFailureStressOnly.IsPresent) { '`$env:SAFEOPS_MANUAL_FAILURE_STRESS_ONLY = "1"' } else { "" }))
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

    $startedSandbox = Start-Process -FilePath $sandboxExe -ArgumentList "`"$wsbPath`"" -PassThru
    Write-Host "Windows Sandbox launched. Waiting for completion..."

    $deadline = (Get-Date).AddMinutes(75)
    $noResultDeadline = (Get-Date).AddMinutes(3)
    $idleDeadline = (Get-Date).AddMinutes(5)
    $lastPrintedLine = $null
    $lastProgressSignature = $null
    $finalResult = $null
    while ((Get-Date) -lt $deadline) {
        if (Test-Path -LiteralPath $resultPath) {
            $content = @(Get-Content -LiteralPath $resultPath -ErrorAction SilentlyContinue)
            if ($content.Count -gt 0) {
                $resultItem = Get-Item -LiteralPath $resultPath
                $progressSignature = "$($resultItem.Length)|$($resultItem.LastWriteTimeUtc.Ticks)"
                if ($progressSignature -ne $lastProgressSignature) {
                    $lastProgressSignature = $progressSignature
                    $idleDeadline = (Get-Date).AddMinutes(5)
                }

                $lastLine = $content[-1]
                if ($lastLine -ne $lastPrintedLine) {
                    Write-Host $lastLine
                    $lastPrintedLine = $lastLine
                }

                $failure = @($content | Where-Object { $_ -match '^FAIL:' } | Select-Object -First 1)
                if ($failure.Count -gt 0) {
                    $finalResult = $failure[0]
                    break
                }

                if ($lastLine -eq "PASS") {
                    $finalResult = "PASS"
                    break
                }
            }
        }
        elseif ((Get-Date) -gt $noResultDeadline) {
            $finalResult = "NO_RESULT_TIMEOUT"
            break
        }

        if ((Get-Date) -gt $idleDeadline) {
            $finalResult = "IDLE_TIMEOUT"
            break
        }

        Start-Sleep -Seconds 2
    }

    if ($finalResult -eq $null) {
        $finalResult = "TIMEOUT"
    }

    if (-not $AllowExistingSandbox) {
        Get-Process WindowsSandbox,WindowsSandboxClient -ErrorAction SilentlyContinue |
            Stop-Process -Force -ErrorAction SilentlyContinue
        Write-Host "Windows Sandbox closed."
    }
    elseif (-not $startedSandbox.HasExited) {
        Write-Host "Windows Sandbox left running because -AllowExistingSandbox was used."
    }

    if ($finalResult -eq "PASS") {
        Write-Host "Windows Sandbox validation passed."
        return
    }

    if ($finalResult -eq "TIMEOUT") {
        throw "Windows Sandbox validation timed out. Result log: $resultPath"
    }

    if ($finalResult -eq "NO_RESULT_TIMEOUT") {
        throw "Windows Sandbox validation did not create a result log within 3 minutes. Result log: $resultPath"
    }

    if ($finalResult -eq "IDLE_TIMEOUT") {
        throw "Windows Sandbox validation made no result-log progress for 5 minutes. Last line: $lastPrintedLine"
    }

    throw "Windows Sandbox validation failed: $finalResult"
}
