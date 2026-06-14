[CmdletBinding()]
param(
    [string]$Configuration = "Debug",
    [string]$Platform = "x64"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$solution = Join-Path $repoRoot "safeops\SafeOps.sln"
$shellProject = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\SafeOps.ShellExt.vcxproj"
$shellDll = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\x64\$Configuration\Safe File Undo.ShellExt.dll"
$appProject = Join-Path $repoRoot "safeops\src\SafeOps.App\SafeOps.App.csproj"
$desktopProject = Join-Path $repoRoot "safeops\src\SafeOps.Desktop\SafeOps.Desktop.csproj"
$packageScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\package-dev.ps1"
$signingScript = Join-Path $repoRoot "safeops\tools\signing\sign-artifacts.ps1"
$checksumScript = Join-Path $repoRoot "safeops\tools\signing\test-package-checksums.ps1"
$shellRegistrationTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-shell-registration.ps1"
$packagedShellToolsTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-packaged-shell-tools.ps1"
$packagedInstallTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-packaged-install.ps1"
$windowsSandboxTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-windows-sandbox.ps1"
$localReleaseValidation = Join-Path $repoRoot "safeops\tools\build\validate-local-release.ps1"
$releasePackageScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\package-release.ps1"
$releaseBundleTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-release-bundle.ps1"
$virtualBoxReadinessTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-virtualbox-vm-readiness.ps1"
$liveExplorerCtrlZ = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-live-explorer-ctrl-z.ps1"
$liveExplorerOwnedInput = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-live-explorer-owned-input.ps1"
$nativeExplorerOwnershipTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-native-explorer-operation-ownership.ps1"
$virtualBoxReleaseTest = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\test-virtualbox-vm-release.ps1"
$virtualBoxInstallMediaScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\set-virtualbox-vm-install-media.ps1"
$virtualBoxWindows11ReadinessScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\set-virtualbox-vm-windows11-readiness.ps1"
$virtualBoxWindows11InstallScript = Join-Path $repoRoot "safeops\src\SafeOps.Packaging\start-virtualbox-vm-windows11-install.ps1"
$dotNetSdkResolver = Join-Path $repoRoot "safeops\tools\build\resolve-dotnet-sdk.ps1"
. $dotNetSdkResolver
$dotnet = Initialize-SafeOpsDotNetSdk -RepoRoot $repoRoot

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

function Invoke-PackagedGuiSelfTest {
    param(
        [Parameter(Mandatory)]
        [string]$Executable,

        [Parameter(Mandatory)]
        [string]$Argument
    )

    $process = Start-Process -FilePath $Executable -ArgumentList $Argument -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        throw "Packaged GUI self-test '$Argument' failed with exit code $($process.ExitCode)."
    }
}

function Assert-NoProhibitedUndoLanguage {
    $prohibited = @("probably", "likely", "maybe", "inferred", "best effort", "partial", "attempt", "guess")
    $paths = @(
        (Join-Path $repoRoot "README.md"),
        (Join-Path $repoRoot "safeops\docs\architecture.md"),
        (Join-Path $repoRoot "safeops\docs\exactness-contract.md"),
        (Join-Path $repoRoot "safeops\docs\installer.md"),
        (Join-Path $repoRoot "safeops\docs\operation-ownership.md"),
        (Join-Path $repoRoot "safeops\docs\privacy.md"),
        (Join-Path $repoRoot "safeops\docs\platform.md"),
        (Join-Path $repoRoot "safeops\docs\supported-filesystems.md"),
        (Join-Path $repoRoot "safeops\docs\troubleshooting.md"),
        (Join-Path $repoRoot "safeops\docs\uninstall.md"),
        (Join-Path $repoRoot "safeops\src\SafeOps.App\Program.cs"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Desktop\App.xaml"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Desktop\App.xaml.cs"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Desktop\MainWindow.xaml"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Desktop\MainWindow.xaml.cs"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Desktop\ProgressWindow.xaml"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Desktop\ProgressWindow.xaml.cs"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Desktop\ExplorerCtrlZBridge.cs"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Desktop\SafeOpsWorkspace.cs"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Desktop\TrayStatusController.cs"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Notifications\SafeOpsNotificationFactory.cs")
    )

    foreach ($path in $paths) {
        if (-not (Test-Path -LiteralPath $path)) {
            continue
        }

        $content = Get-Content -Raw -Path $path
        $content = $content.Replace("partial class", "class")
        foreach ($word in $prohibited) {
            if ($content.IndexOf($word, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                throw "Prohibited undo language '$word' was found in $path"
            }
        }
    }
}

function Assert-PlatformStack {
    $projectFiles = Get-ChildItem -Path (Join-Path $repoRoot "safeops") -Recurse -Filter *.csproj
    foreach ($projectFile in $projectFiles) {
        [xml]$project = Get-Content -Raw -Path $projectFile.FullName
        $targetFramework = $project.Project.PropertyGroup.TargetFramework | Select-Object -First 1
        $allowsWindowsApi = $projectFile.FullName -like "*\SafeOps.App\*" -or
            $projectFile.FullName -like "*\SafeOps.Desktop\*" -or
            $projectFile.FullName -like "*\SafeOps.Setup\*" -or
            $projectFile.FullName -like "*\SafeOps.Notifications\*" -or
            $projectFile.FullName -like "*\SafeOps.Notifications.Tests\*"
        if ($allowsWindowsApi) {
            if ($targetFramework -ne "net10.0-windows10.0.19041.0") {
                throw "Unexpected Windows target framework '$targetFramework' in $($projectFile.FullName)."
            }
        }
        elseif ($targetFramework -ne "net10.0") {
            throw "Unexpected target framework '$targetFramework' in $($projectFile.FullName)."
        }
    }

    [xml]$shellProjectXml = Get-Content -Raw -Path $shellProject
    $projectConfigurations = @($shellProjectXml.Project.ItemGroup.ProjectConfiguration.Include)
    if ($projectConfigurations.Count -eq 0 -or ($projectConfigurations | Where-Object { $_ -notlike "*|x64" })) {
        throw "Safe File Undo shell extension must only define x64 project configurations."
    }

    $languageStandards = @($shellProjectXml.Project.ItemDefinitionGroup.ClCompile.LanguageStandard)
    if ($languageStandards.Count -eq 0 -or ($languageStandards | Where-Object { $_ -ne "stdcpp20" })) {
        throw "Safe File Undo shell extension must compile as C++20."
    }

    $storageDatabase = Join-Path $repoRoot "safeops\src\SafeOps.Storage\SafeOpsDatabase.cs"
    $storageDatabaseContent = Get-Content -Raw -Path $storageDatabase
    if ($storageDatabaseContent.IndexOf("schema_migrations", [StringComparison]::Ordinal) -lt 0) {
        throw "Safe File Undo storage must keep explicit SQLite schema migrations."
    }

    $autoHotkeyFiles = Get-ChildItem -Path $repoRoot -Recurse -File -Include *.ahk,*.ahk2 -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notlike "*\.git\*" -and $_.FullName -notlike "*\artifacts\*" }
    if ($autoHotkeyFiles.Count -gt 0) {
        throw "AutoHotkey files are not allowed in the shipping product."
    }
}

function Assert-NoNormalOperationModalBlocks {
    $bridgePath = Join-Path $repoRoot "safeops\src\SafeOps.Desktop\ExplorerOwnedInputBridge.cs"
    if (Test-Path -LiteralPath $bridgePath) {
        throw "The old normal-input bridge must not ship because it could swallow normal Explorer actions: $bridgePath"
    }

    $forbidden = @(
        "ShowNativeWarning",
        "MessageBoxW",
        "No file changes were made",
        "requires exactly one selected",
        "Cannot undo exactly",
        "does not know",
        "could not identify",
        "unknown operation",
        "blocked Explorer",
        "blocked this Explorer action"
    )

    $paths = @(
        (Join-Path $repoRoot "safeops\src\SafeOps.Desktop"),
        (Join-Path $repoRoot "safeops\src\SafeOps.App"),
        (Join-Path $repoRoot "safeops\src\SafeOps.Setup"),
        (Join-Path $repoRoot "safeops\src\SafeOps.ShellExt")
    )
    foreach ($file in Get-ChildItem -LiteralPath $paths -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object {
            $_.FullName -notlike "*\bin\*" -and
            $_.FullName -notlike "*\obj\*" -and
            $_.Extension -in @(".cs", ".xaml", ".cpp", ".h")
        }) {
        $content = Get-Content -Raw -LiteralPath $file.FullName
        foreach ($text in $forbidden) {
            if ($content.IndexOf($text, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                throw "Shipping code must not contain modal/blocking text '$text' in $($file.FullName)."
            }
        }
    }
}

function Assert-NoNormalShortcutGlobalHotkeys {
    $bridgePath = Join-Path $repoRoot "safeops\src\SafeOps.Desktop\ExplorerOwnedInputBridge.cs"
    if (Test-Path -LiteralPath $bridgePath) {
        throw "The old normal-input bridge must not ship because it could swallow normal Explorer shortcuts: $bridgePath"
    }

    $forbidden = @(
        "CopyHotKeyId",
        "CutHotKeyId",
        "PasteHotKeyId",
        "RegisterOwnedHotKey",
        "ForwardHotKey"
    )

    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $repoRoot "safeops\src\SafeOps.Desktop") -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object {
            $_.FullName -notlike "*\bin\*" -and
            $_.FullName -notlike "*\obj\*" -and
            $_.Extension -eq ".cs"
        }) {
        $content = Get-Content -Raw -LiteralPath $file.FullName
        foreach ($text in $forbidden) {
            if ($content.IndexOf($text, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                throw "Normal Explorer shortcuts must not be owned through global registered hotkeys because that can silently swallow user input. Found '$text' in $($file.FullName)."
            }
        }
    }
}

function Assert-ShellOperationOwnershipContract {
    $shellPath = Join-Path $repoRoot "safeops\src\SafeOps.ShellExt\ShellCommand.cpp"
    $shell = Get-Content -Raw -Path $shellPath

    foreach ($required in @(
        "RunSafeOpsOperation",
        "WaitForSingleObject",
        "GetExitCodeProcess",
        "return IDYES;",
        "return IDCANCEL;"
    )) {
        if ($shell.IndexOf($required, [StringComparison]::Ordinal) -lt 0) {
            throw "Safe File Undo shell operation ownership contract is missing '$required' in $shellPath."
        }
    }

    $copyCallbackIndex = $shell.IndexOf("CopyCallback(", [StringComparison]::Ordinal)
    if ($copyCallbackIndex -lt 0) {
        throw "Safe File Undo shell extension must implement ICopyHookW::CopyCallback."
    }

    $failedLaunchIndex = $shell.IndexOf("if (FAILED(launchResult) || exitCode != 0)", $copyCallbackIndex, [StringComparison]::Ordinal)
    $allowAfterFailureIndex = -1
    if ($failedLaunchIndex -ge 0) {
        $allowAfterFailureIndex = $shell.IndexOf("return IDYES;", $failedLaunchIndex, [StringComparison]::Ordinal)
    }

    $cancelAfterSuccessIndex = -1
    if ($allowAfterFailureIndex -ge 0) {
        $cancelAfterSuccessIndex = $shell.IndexOf("return IDCANCEL;", $allowAfterFailureIndex, [StringComparison]::Ordinal)
    }
    if ($failedLaunchIndex -lt 0 -or $allowAfterFailureIndex -lt 0 -or $cancelAfterSuccessIndex -lt 0) {
        throw "Safe File Undo shell hook must allow Explorer on ownership failure and only cancel Explorer after successful safe ownership."
    }
}

function Assert-InstalledTrayTracksNativeExplorerOperationsWithoutAsyncSwallow {
    $trayPath = Join-Path $repoRoot "safeops\src\SafeOps.Desktop\TrayStatusController.cs"
    $bridgePath = Join-Path $repoRoot "safeops\src\SafeOps.Desktop\ExplorerOwnedInputBridge.cs"
    $watcherPath = Join-Path $repoRoot "safeops\src\SafeOps.Desktop\ExplorerNativeOperationWatcher.cs"
    $tray = Get-Content -Raw -Path $trayPath
    $watcher = Get-Content -Raw -Path $watcherPath

    if (Test-Path -LiteralPath $bridgePath) {
        throw "The unsafe normal-input hook file must not exist in the shipping desktop project."
    }

    if ($tray.IndexOf("enableOwnedInputBridge", [StringComparison]::Ordinal) -ge 0 -or
        $tray.IndexOf("ExplorerOwnedInputBridge", [StringComparison]::Ordinal) -ge 0) {
        throw "Installed Safe File Undo tray must not contain an owned-input hook switch."
    }

    if ($watcher.IndexOf("FileSystemWatcher", [StringComparison]::Ordinal) -lt 0) {
        throw "Safe File Undo native operation watcher must observe Explorer filesystem operations without owning normal input."
    }

    if ($tray.IndexOf("enableNativeOperationWatcher: true", [StringComparison]::Ordinal) -lt 0) {
        throw "Installed Safe File Undo tray must enable the non-swallowing native operation watcher so real Explorer operations create Ctrl+Z ledger entries."
    }

    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $repoRoot "safeops\src\SafeOps.Desktop") -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object {
            $_.FullName -notlike "*\bin\*" -and
            $_.FullName -notlike "*\obj\*" -and
            $_.Extension -eq ".cs"
        }) {
        $content = Get-Content -Raw -LiteralPath $file.FullName
        foreach ($forbidden in @("TryDispatchOwnedKeyboardInput", "ReplayKeyboardInput(input)", "await Task.Delay(50)")) {
            if ($content.IndexOf($forbidden, [StringComparison]::Ordinal) -ge 0) {
                throw "Explorer operation tracking must not use the old async swallow/replay keyboard path. Found '$forbidden' in $($file.FullName)."
            }
        }
    }
}

function Assert-SharedDefaultAppDataRoot {
    $appProgramPath = Join-Path $repoRoot "safeops\src\SafeOps.App\Program.cs"
    $desktopWorkspacePath = Join-Path $repoRoot "safeops\src\SafeOps.Desktop\SafeOpsWorkspace.cs"
    $appProgram = Get-Content -Raw -Path $appProgramPath
    $desktopWorkspace = Get-Content -Raw -Path $desktopWorkspacePath

    foreach ($content in @($appProgram, $desktopWorkspace)) {
        if ($content.IndexOf('"Safe File Undo"', [StringComparison]::Ordinal) -lt 0) {
            throw "Safe File Undo app and desktop must share the default app-data root name."
        }
    }

    $getRootIndex = $appProgram.IndexOf("static string GetLocalAppDataRoot()", [StringComparison]::Ordinal)
    if ($getRootIndex -lt 0) {
        throw "Safe File Undo app default app-data root function was not found."
    }

    $getRootBody = $appProgram.Substring($getRootIndex, [Math]::Min(600, $appProgram.Length - $getRootIndex))
    if ($getRootBody.IndexOf('"SafeOps"', [StringComparison]::Ordinal) -ge 0) {
        throw "Safe File Undo broker must not write normal installed transactions to the legacy %LOCALAPPDATA%\\SafeOps root."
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
    Assert-NoProhibitedUndoLanguage
    Assert-PlatformStack
    Assert-NoNormalOperationModalBlocks
    Assert-NoNormalShortcutGlobalHotkeys
    Assert-ShellOperationOwnershipContract
    Assert-InstalledTrayTracksNativeExplorerOperationsWithoutAsyncSwallow
    Assert-SharedDefaultAppDataRoot
    Invoke-Native { & $dotnet build $solution }
    Invoke-Native { & $dotnet test $solution --no-build }

    Invoke-Native { & $msbuild $shellProject /p:Configuration=$Configuration /p:Platform=$Platform /m }

    $exports = & $dumpbin /exports $shellDll
    if (-not ($exports | Select-String -Pattern "DllGetClassObject" -Quiet)) {
        throw "Safe File Undo.ShellExt.dll does not export DllGetClassObject."
    }

    if (-not ($exports | Select-String -Pattern "DllCanUnloadNow" -Quiet)) {
        throw "Safe File Undo.ShellExt.dll does not export DllCanUnloadNow."
    }

    Invoke-Native { powershell -ExecutionPolicy Bypass -File $shellRegistrationTest -Configuration $Configuration -Platform $Platform }

    Invoke-Native { & $dotnet run --project $appProject --no-build -- --repair }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --health }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-launch }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-tray }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-tray-background }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-explorer-chooser }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-notification-actions }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-toast }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-application-restart }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-application-recovery }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-integration-repair }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-upgrade-guard }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-single-instance }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-owned-explorer-operation }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-operation-recovery }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-retention-sweep }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-history }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-cli-operations }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-cli-failure }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-preview }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-cli-undo-delete }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-cli-undo-move-rename }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-cli-undo-copy-replace }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-cli-undo-folder-merge }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-file-ops }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-journaled-delete }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-journaled-move }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-journaled-copy }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-journaled-replace }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-journaled-rename }
    Invoke-Native { & $dotnet run --project $appProject --no-build -- --self-test-journaled-folder-merge }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $packageScript }
    $packagedRoot = Join-Path $repoRoot "artifacts\Safe File Undo-win-x64"
    $packagedDesktopExe = Join-Path $packagedRoot "Safe File Undo.Desktop.exe"
    if (-not (Test-Path -LiteralPath $packagedDesktopExe)) {
        throw "Packaged Safe File Undo desktop executable was not found: $packagedDesktopExe"
    }

    Invoke-PackagedGuiSelfTest -Executable $packagedDesktopExe -Argument "--self-test-desktop"
    Invoke-PackagedGuiSelfTest -Executable $packagedDesktopExe -Argument "--self-test-tray-ui"
    Invoke-PackagedGuiSelfTest -Executable $packagedDesktopExe -Argument "--self-test-explorer-ctrl-z-ui"
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $packagedShellToolsTest -PackageRoot "artifacts\Safe File Undo-win-x64" }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $packagedInstallTest -PackageRoot "artifacts\Safe File Undo-win-x64" }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $nativeExplorerOwnershipTest -PackageRoot "artifacts\Safe File Undo-win-x64" }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $windowsSandboxTest -PackageRoot "artifacts\Safe File Undo-win-x64" -AllowUnsigned }
    [scriptblock]::Create((Get-Content -Raw -Path $localReleaseValidation)) | Out-Null
    [scriptblock]::Create((Get-Content -Raw -Path $releasePackageScript)) | Out-Null
    [scriptblock]::Create((Get-Content -Raw -Path $releaseBundleTest)) | Out-Null
    [scriptblock]::Create((Get-Content -Raw -Path $virtualBoxReadinessTest)) | Out-Null
    [scriptblock]::Create((Get-Content -Raw -Path $liveExplorerCtrlZ)) | Out-Null
    [scriptblock]::Create((Get-Content -Raw -Path $liveExplorerOwnedInput)) | Out-Null
    [scriptblock]::Create((Get-Content -Raw -Path $nativeExplorerOwnershipTest)) | Out-Null
    [scriptblock]::Create((Get-Content -Raw -Path $virtualBoxReleaseTest)) | Out-Null
    [scriptblock]::Create((Get-Content -Raw -Path $virtualBoxInstallMediaScript)) | Out-Null
    [scriptblock]::Create((Get-Content -Raw -Path $virtualBoxWindows11ReadinessScript)) | Out-Null
    [scriptblock]::Create((Get-Content -Raw -Path $virtualBoxWindows11InstallScript)) | Out-Null
    $sandboxRunner = Join-Path $repoRoot "artifacts\Sandbox\run-safe-file-undo-sandbox.ps1"
    $sandboxRunnerContent = Get-Content -Raw -Path $sandboxRunner
    if ($sandboxRunnerContent.IndexOf('$installParameters = @{', [StringComparison]::Ordinal) -lt 0) {
        throw "Windows Sandbox runner must bind installer arguments by name."
    }

    if ($sandboxRunnerContent.IndexOf('if ($true) {', [StringComparison]::Ordinal) -lt 0 -or
        $sandboxRunnerContent.IndexOf('$installParameters.AllowUnsigned = $true', [StringComparison]::Ordinal) -lt 0) {
        throw "Windows Sandbox local validation runner did not include AllowUnsigned."
    }

    Invoke-Native { powershell -ExecutionPolicy Bypass -File $windowsSandboxTest -PackageRoot "artifacts\Safe File Undo-win-x64" -RegisterSparsePackage }
    $sandboxRunnerContent = Get-Content -Raw -Path $sandboxRunner
    if ($sandboxRunnerContent.IndexOf('if ($false) {', [StringComparison]::Ordinal) -lt 0 -or
        $sandboxRunnerContent.IndexOf('$installParameters.AllowUnsigned = $true', [StringComparison]::Ordinal) -lt 0) {
        throw "Windows Sandbox release validation runner must not include AllowUnsigned."
    }

    if ($sandboxRunnerContent.IndexOf('if ($true) {', [StringComparison]::Ordinal) -lt 0 -or
        $sandboxRunnerContent.IndexOf('$installParameters.RegisterSparsePackage = $true', [StringComparison]::Ordinal) -lt 0) {
        throw "Windows Sandbox release validation runner did not include RegisterSparsePackage."
    }

    $signingScriptContent = Get-Content -Raw -Path $signingScript
    if ($signingScriptContent.IndexOf('"-OutputRoot", "artifacts"', [StringComparison]::Ordinal) -ge 0) {
        throw "Signing script must build the sparse package under the selected package root parent, not hardcoded artifacts."
    }

    Invoke-Native { powershell -ExecutionPolicy Bypass -File $checksumScript -PackageRoot "artifacts\Safe File Undo-win-x64" }
    Invoke-Native { powershell -ExecutionPolicy Bypass -File $signingScript -PackageRoot "artifacts\Safe File Undo-win-x64" -CheckOnly }

    $manifest = Join-Path $env:TEMP ("safeops-manifest-" + [guid]::NewGuid().ToString("N") + ".txt")
    try {
        Set-Content -Path $manifest -Value @("C:\Temp\a.txt", "C:\Temp\b.txt")
        Invoke-Native { & $dotnet run --project $appProject --no-build -- --from-explorer --manifest $manifest }
        if (Test-Path $manifest) {
            throw "Safe File Undo Explorer activation did not remove the consumed manifest: $manifest"
        }
    }
    finally {
        if (Test-Path $manifest) {
            Remove-Item -LiteralPath $manifest
        }
    }

    Write-Host "Safe File Undo verification passed."
}
finally {
    Pop-Location
}
