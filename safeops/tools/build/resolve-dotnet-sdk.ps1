function Initialize-SafeOpsDotNetSdk {
    param(
        [Parameter(Mandatory)]
        [string]$RepoRoot
    )

    $globalJsonPath = Join-Path $RepoRoot "global.json"
    if (-not (Test-Path -LiteralPath $globalJsonPath)) {
        throw "global.json was not found: $globalJsonPath"
    }

    $globalJson = Get-Content -LiteralPath $globalJsonPath -Raw | ConvertFrom-Json
    $requiredVersion = [string]$globalJson.sdk.version
    if ([string]::IsNullOrWhiteSpace($requiredVersion)) {
        throw "global.json does not declare sdk.version."
    }

    $candidatePaths = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($env:SAFEOPS_DOTNET_EXE)) {
        $candidatePaths.Add($env:SAFEOPS_DOTNET_EXE)
    }

    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $candidatePaths.Add((Join-Path $env:LOCALAPPDATA "Microsoft\dotnet10\dotnet.exe"))
        $candidatePaths.Add((Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"))
    }

    $candidatePaths.Add((Join-Path $env:ProgramFiles "dotnet\dotnet.exe"))

    $pathDotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($pathDotnet) {
        $candidatePaths.Add($pathDotnet.Source)
    }

    $checked = New-Object System.Collections.Generic.List[string]
    foreach ($candidate in $candidatePaths | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique) {
        $resolvedCandidate = $candidate
        if (-not [System.IO.Path]::IsPathRooted($resolvedCandidate)) {
            $command = Get-Command $resolvedCandidate -ErrorAction SilentlyContinue
            if (-not $command) {
                $checked.Add($resolvedCandidate)
                continue
            }

            $resolvedCandidate = $command.Source
        }

        if (-not (Test-Path -LiteralPath $resolvedCandidate)) {
            $checked.Add($resolvedCandidate)
            continue
        }

        Push-Location $RepoRoot
        try {
            $version = (& $resolvedCandidate --version 2>$null)
            if ($LASTEXITCODE -eq 0 -and [string]::Equals($version.Trim(), $requiredVersion, [StringComparison]::OrdinalIgnoreCase)) {
                $dotnetRoot = Split-Path -Parent $resolvedCandidate
                $env:DOTNET_ROOT = $dotnetRoot
                $env:PATH = $dotnetRoot + [System.IO.Path]::PathSeparator + $env:PATH
                return $resolvedCandidate
            }
        }
        finally {
            Pop-Location
        }

        $checked.Add($resolvedCandidate)
    }

    throw "SafeOps requires .NET SDK $requiredVersion from global.json. Install it, put it on PATH, or set SAFEOPS_DOTNET_EXE to dotnet.exe. Checked: $($checked -join '; ')"
}
