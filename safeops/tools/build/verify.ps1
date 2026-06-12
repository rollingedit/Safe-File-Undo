[CmdletBinding()]
param(
    [string]$Configuration = "Debug",
    [string]$Platform = "x64"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$solution = Join-Path $repoRoot "safeops\SafeOps.sln"
$shellProject = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\SafeOps.ShellExt.vcxproj"
$shellDll = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\x64\$Configuration\SafeOps.ShellExt.dll"
$appProject = Join-Path $repoRoot "safeops\src\SafeOps.App\SafeOps.App.csproj"
$packageScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\package-dev.ps1"
$signingScript = Join-Path $repoRoot "safeops\tools\signing\sign-artifacts.ps1"
$shellRegistrationTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-shell-registration.ps1"
$packagedShellToolsTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-packaged-shell-tools.ps1"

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

function Get-VsTool {
    param(
        [Parameter(Mandatory)]
        [string]$InstallationPath,

        [Parameter(Mandatory)]
        [string]$RelativePath
    )

    $toolPath = Join-Path $installationPath $RelativePath
    if (-not (Test-Path $toolPath)) {
        throw "Required Visual Studio tool was not found: $toolPath"
    }

    return $toolPath
}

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

$vsInstallationPath = Get-VsInstallationPath
$msbuild = Get-VsTool $vsInstallationPath "MSBuild\Current\Bin\amd64\MSBuild.exe"
$dumpbin = Get-ChildItem -Path (Join-Path $vsInstallationPath "VC\Tools\MSVC") -Recurse -Filter dumpbin.exe |
    Where-Object { $_.FullName -like "*\bin\Hostx64\x64\dumpbin.exe" } |
    Select-Object -First 1 -ExpandProperty FullName

if ([string]::IsNullOrWhiteSpace($dumpbin)) {
    throw "dumpbin.exe was not found."
}

Push-Location $repoRoot
try {
    Invoke-Native { dotnet build $solution }
    Invoke-Native { dotnet test $solution --no-build }

    Invoke-Native { & $msbuild $shellProject /p:Configuration=$Configuration /p:Platform=$Platform /m }

    $exports = & $dumpbin /exports $shellDll
    if (-not ($exports | Select-String -Pattern "DllGetClassObject" -Quiet)) {
        throw "SafeOps.ShellExt.dll does not export DllGetClassObject."
    }

    if (-not ($exports | Select-String -Pattern "DllCanUnloadNow" -Quiet)) {
        throw "SafeOps.ShellExt.dll does not export DllCanUnloadNow."
    }

    Invoke-Native { powershell -ExecutionPolicy Bypass -File $shellRegistrationTest -Configuration $Configuration -Platform $Platform }

    Invoke-Native { dotnet run --project $appProject --no-build -- --repair }
    Invoke-Native { dotnet run --project $appProject --no-build -- --health }
    Invoke-Native { dotnet run --project $appProject --no-build -- --self-test-history }
    Invoke-Native { dotnet run --project $appProject --no-build -- --self-test-file-ops }
    Invoke-Native { dotnet run --project $appProject --no-build -- --self-test-journaled-delete }
    Invoke-Native { dotnet run --project $appProject --no-build -- --self-test-journaled-move }
    Invoke-Native { dotnet run --project $appProject --no-build -- --self-test-journaled-copy }
    Invoke-Native { dotnet run --project $appProject --no-build -- --self-test-journaled-replace }
    Invoke-Native { dotnet run --project $appProject --no-build -- --self-test-journaled-rename }
    Invoke-Native { dotnet run --project $appProject --no-build -- --self-test-journaled-folder-merge }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $packageScript }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $packagedShellToolsTest -PackageRoot "artifacts\SafeOps-win-x64" }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $signingScript -PackageRoot "artifacts\SafeOps-win-x64" -CheckOnly }

    $manifest = Join-Path $env:TEMP ("safeops-manifest-" + [guid]::NewGuid().ToString("N") + ".txt")
    try {
        Set-Content -Path $manifest -Value @("C:\Temp\a.txt", "C:\Temp\b.txt")
        Invoke-Native { dotnet run --project $appProject --no-build -- --from-explorer --manifest $manifest }
        if (Test-Path $manifest) {
            throw "SafeOps Explorer activation did not remove the consumed manifest: $manifest"
        }
    }
    finally {
        if (Test-Path $manifest) {
            Remove-Item -LiteralPath $manifest
        }
    }

    Write-Host "SafeOps verification passed."
}
finally {
    Pop-Location
}
