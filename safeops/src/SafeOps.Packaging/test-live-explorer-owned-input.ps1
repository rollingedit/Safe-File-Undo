[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\SafeOps-win-x64",
    [switch]$AllowForegroundAutomation
)

$ErrorActionPreference = "Stop"

if (-not $AllowForegroundAutomation) {
    throw "This test opens and controls File Explorer. Re-run with -AllowForegroundAutomation only in an isolated desktop, VM, or Sandbox."
}

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$resolvedPackageRoot = if ([System.IO.Path]::IsPathRooted($PackageRoot)) {
    Resolve-Path $PackageRoot
}
else {
    Resolve-Path (Join-Path $repoRoot $PackageRoot)
}

$safeOpsExe = Join-Path $resolvedPackageRoot "SafeOps.exe"
if (-not (Test-Path -LiteralPath $safeOpsExe)) {
    throw "SafeOps.exe was not found: $safeOpsExe"
}

$safeOpsDesktopExe = Join-Path $resolvedPackageRoot "SafeOps.Desktop.exe"
if (-not (Test-Path -LiteralPath $safeOpsDesktopExe)) {
    throw "SafeOps.Desktop.exe was not found: $safeOpsDesktopExe"
}

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class SafeOpsOwnedInputNative
{
    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll", SetLastError=true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public int type;
        public INPUTUNION data;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUTUNION
    {
        [FieldOffset(0)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    public static void SendCtrlV()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x56, 0, 0, UIntPtr.Zero);
        keybd_event(0x56, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
    }

    public static void SendCtrlC()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x43, 0, 0, UIntPtr.Zero);
        keybd_event(0x43, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
    }

    public static void SendCtrlX()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x58, 0, 0, UIntPtr.Zero);
        keybd_event(0x58, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
    }

    public static void SendDelete()
    {
        keybd_event(0x2E, 0, 0, UIntPtr.Zero);
        keybd_event(0x2E, 0, 0x0002, UIntPtr.Zero);
    }

    public static void SendF2()
    {
        keybd_event(0x71, 0, 0, UIntPtr.Zero);
        keybd_event(0x71, 0, 0x0002, UIntPtr.Zero);
    }

    public static bool ForceForegroundWindow(IntPtr hWnd)
    {
        ShowWindow(hWnd, 5);
        uint targetProcess;
        uint targetThread = GetWindowThreadProcessId(hWnd, out targetProcess);
        IntPtr foreground = GetForegroundWindow();
        uint foregroundProcess;
        uint foregroundThread = GetWindowThreadProcessId(foreground, out foregroundProcess);
        uint currentThread = GetCurrentThreadId();
        AttachThreadInput(currentThread, targetThread, true);
        AttachThreadInput(currentThread, foregroundThread, true);
        bool result = SetForegroundWindow(hWnd);
        AttachThreadInput(currentThread, foregroundThread, false);
        AttachThreadInput(currentThread, targetThread, false);
        IntPtr foregroundAfter = GetForegroundWindow();
        return result && (foregroundAfter == hWnd || GetAncestor(foregroundAfter, 2) == hWnd || GetAncestor(hWnd, 2) == foregroundAfter);
    }
}
"@

function Start-SafeOpsTray {
    param(
        [string]$Exe,
        [string]$AppDataRoot,
        [string]$InstanceSuffix
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new($Exe)
    $start.Arguments = "--owned-input-tray-ui"
    $start.UseShellExecute = $false
    $start.Environment["SAFEOPS_APPDATA_ROOT"] = $AppDataRoot
    $start.Environment["SAFEOPS_INSTANCE_SUFFIX"] = $InstanceSuffix
    $start.Environment["SAFEOPS_OWNED_INPUT_TRACE"] = (Join-Path (Split-Path -Parent $AppDataRoot) "owned-input-trace.log")
    return [System.Diagnostics.Process]::Start($start)
}

function Wait-ForExplorerWindow {
    param(
        [string]$Folder,
        [int]$TimeoutSeconds = 20
    )

    $shell = New-Object -ComObject Shell.Application
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($window in $shell.Windows()) {
            try {
                $windowFolder = [System.IO.Path]::GetFullPath([string]$window.Document.Folder.Self.Path).TrimEnd('\')
                $expectedFolder = [System.IO.Path]::GetFullPath($Folder).TrimEnd('\')
                if ($windowFolder.Equals($expectedFolder, [System.StringComparison]::OrdinalIgnoreCase)) {
                    return [IntPtr]([int64]$window.HWND)
                }
            }
            catch {
            }
        }

        Start-Sleep -Milliseconds 250
    }

    return [IntPtr]::Zero
}

function Wait-ForSafeOpsPrompt {
    param([int]$TimeoutSeconds = 15)

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            "SafeOps")
        $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if ($window -ne $null) {
            return $window
        }

        Start-Sleep -Milliseconds 250
    }

    return $null
}

function Invoke-DialogOk {
    param([System.Windows.Automation.AutomationElement]$Dialog)

    $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $buttons = $Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
    foreach ($button in $buttons) {
        if ($button.Current.Name -in @("OK", "Yes", "Delete", "Move", "Copy", "Rename")) {
            $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            return
        }
    }

    foreach ($button in $buttons) {
        if ($button.Current.Name -notin @("Cancel", "No")) {
            $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            return
        }
    }

    throw "SafeOps prompt did not contain an affirmative button."
}

function Wait-ForNamedWindow {
    param(
        [string]$Name,
        [int]$TimeoutSeconds = 15
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $Name)
        $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if ($window -ne $null) {
            return $window
        }

        Start-Sleep -Milliseconds 250
    }

    return $null
}

function Invoke-RenameDialog {
    param(
        [System.Windows.Automation.AutomationElement]$Dialog,
        [string]$NewName
    )

    $editCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Edit)
    $edit = $Dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $editCondition)
    if ($edit -eq $null) {
        throw "SafeOps rename dialog did not contain a text box."
    }

    $valuePattern = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $valuePattern.SetValue($NewName)

    $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $buttons = $Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
    foreach ($button in $buttons) {
        if ($button.Current.Name -eq "Rename") {
            $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            return
        }
    }

    throw "SafeOps rename dialog did not contain a Rename button."
}

function Focus-ExplorerSelection {
    param([string]$Path)

    $folder = Split-Path -Parent $Path
    Start-Process explorer.exe -ArgumentList "/select,`"$Path`""
    $window = Wait-ForExplorerWindow -Folder $folder
    if ($window -eq [IntPtr]::Zero) {
        throw "Could not find live File Explorer window for $folder"
    }

    if (-not [SafeOpsOwnedInputNative]::ForceForegroundWindow($window)) {
        throw "Could not focus Explorer window $window"
    }

    Start-Sleep -Milliseconds 750
    return $window
}

function Focus-ExplorerFolder {
    param([string]$Folder)

    Start-Process explorer.exe -ArgumentList "`"$Folder`""
    $window = Wait-ForExplorerWindow -Folder $Folder
    if ($window -eq [IntPtr]::Zero) {
        throw "Could not find live File Explorer window for $Folder"
    }

    if (-not [SafeOpsOwnedInputNative]::ForceForegroundWindow($window)) {
        throw "Could not focus Explorer window $window"
    }

    Start-Sleep -Milliseconds 500
    return $window
}

function Invoke-SafeOpsHistory {
    param(
        [string]$Exe,
        [string]$AppDataRoot,
        [string]$InstanceSuffix
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new($Exe)
    $start.Arguments = "--history"
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.Environment["SAFEOPS_APPDATA_ROOT"] = $AppDataRoot
    $start.Environment["SAFEOPS_INSTANCE_SUFFIX"] = $InstanceSuffix
    $process = [System.Diagnostics.Process]::Start($start)
    $output = $process.StandardOutput.ReadToEnd()
    $errorText = $process.StandardError.ReadToEnd()
    if (-not $process.WaitForExit(30000)) {
        try {
            $process.Kill($true)
        }
        catch [System.Management.Automation.MethodException] {
            $process.Kill()
        }

        throw "SafeOps history command timed out."
    }

    if ($process.ExitCode -ne 0) {
        throw "SafeOps history failed: $errorText"
    }

    return $output
}

function Invoke-SafeOpsHistoryWithRetry {
    param(
        [string]$Exe,
        [string]$AppDataRoot,
        [string]$InstanceSuffix,
        [int]$TimeoutSeconds = 20
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $lastError = $null
    while ((Get-Date) -lt $deadline) {
        try {
            return Invoke-SafeOpsHistory -Exe $Exe -AppDataRoot $AppDataRoot -InstanceSuffix $InstanceSuffix
        }
        catch {
            $lastError = $_
            Start-Sleep -Milliseconds 500
        }
    }

    throw $lastError
}

function Wait-ForOwnedInputHook {
    param(
        [string]$TracePath,
        [int]$TimeoutSeconds = 20
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ((Test-Path -LiteralPath $TracePath) -and
            ((Get-Content -LiteralPath $TracePath -ErrorAction SilentlyContinue) -match "registered")) {
            return
        }

        Start-Sleep -Milliseconds 250
    }

    throw "SafeOps owned-input hook did not register before live Explorer validation."
}

function Stop-LiveTray {
    param([System.Diagnostics.Process]$Process)

    if ($Process -ne $null -and -not $Process.HasExited) {
        try {
            $Process.Kill($true)
        }
        catch [System.Management.Automation.MethodException] {
            $Process.Kill()
        }

        $Process.WaitForExit(5000)
    }
}

$testRootParent = Join-Path ([Environment]::GetFolderPath("CommonDocuments")) "SafeOpsLiveOwnedInput"
$testRoot = Join-Path $testRootParent ([guid]::NewGuid().ToString("N"))
$appDataRoot = Join-Path $testRoot "AppData"
$sourceRoot = Join-Path $testRoot "Source"
$destinationRoot = Join-Path $testRoot "Destination"
$copySource = Join-Path $sourceRoot "copy-source.txt"
$copyDestination = Join-Path $destinationRoot "copy-source.txt"
$moveSource = Join-Path $sourceRoot "move-source.txt"
$moveDestination = Join-Path $destinationRoot "move-source.txt"
$deleteSource = Join-Path $sourceRoot "delete-source.txt"
$renameSource = Join-Path $sourceRoot "rename-source.txt"
$renameDestination = Join-Path $sourceRoot "renamed-by-safeops.txt"
$instanceSuffix = ".LiveOwnedInput." + [guid]::NewGuid().ToString("N")
$logPath = Join-Path $testRoot "live-owned-input.log"
$externalLogRoot = $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT
$tracePath = Join-Path $testRoot "owned-input-trace.log"
$tray = $null
$passed = $false

function Write-LiveLog {
    param([string]$Message)
    $line = "$(Get-Date -Format o) $Message"
    Write-Host $line
    Add-Content -LiteralPath $logPath -Value $line
}

try {
    New-Item -ItemType Directory -Path $appDataRoot, $sourceRoot, $destinationRoot | Out-Null
    Write-LiveLog "Preparing live owned-input test under $testRoot"
    Set-Content -LiteralPath $copySource -Value "SafeOps live owned input copy validation"
    Set-Content -LiteralPath $moveSource -Value "SafeOps live owned input move validation"
    Set-Content -LiteralPath $deleteSource -Value "SafeOps live owned input delete validation"
    Set-Content -LiteralPath $renameSource -Value "SafeOps live owned input rename validation"

    Write-LiveLog "Starting SafeOps owned-input tray."
    $tray = Start-SafeOpsTray -Exe $safeOpsDesktopExe -AppDataRoot $appDataRoot -InstanceSuffix $instanceSuffix
    Start-Sleep -Seconds 2
    if ($tray.HasExited) {
        throw "SafeOps owned-input tray exited early with code $($tray.ExitCode)."
    }
    Wait-ForOwnedInputHook -TracePath $tracePath

    Write-LiveLog "Proving Explorer Ctrl+C then Ctrl+V copy ownership."
    Focus-ExplorerSelection -Path $copySource | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlC()
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer Ctrl+V did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $copyDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $copyDestination)) {
        throw "SafeOps-owned Explorer Ctrl+V did not create copied file: $copyDestination"
    }

    Write-LiveLog "Proving Explorer Ctrl+X then Ctrl+V move ownership."
    Focus-ExplorerSelection -Path $moveSource | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlX()
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer Ctrl+V after Ctrl+X did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $moveDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $moveDestination) -or (Test-Path -LiteralPath $moveSource)) {
        throw "SafeOps-owned Explorer move did not move exactly from $moveSource to $moveDestination"
    }

    Write-LiveLog "Proving Explorer Delete ownership."
    Focus-ExplorerSelection -Path $deleteSource | Out-Null
    [SafeOpsOwnedInputNative]::SendDelete()
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer Delete did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $deleteSource)) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $deleteSource) {
        throw "SafeOps-owned Explorer Delete did not remove $deleteSource"
    }

    Write-LiveLog "Proving Explorer F2 rename ownership."
    Focus-ExplorerSelection -Path $renameSource | Out-Null
    [SafeOpsOwnedInputNative]::SendF2()
    $renameDialog = Wait-ForNamedWindow -Name "SafeOps Rename"
    if ($renameDialog -eq $null) {
        throw "Explorer F2 did not show the SafeOps rename dialog."
    }

    Invoke-RenameDialog -Dialog $renameDialog -NewName (Split-Path -Leaf $renameDestination)

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $renameDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $renameDestination) -or (Test-Path -LiteralPath $renameSource)) {
        throw "SafeOps-owned Explorer rename did not rename exactly from $renameSource to $renameDestination"
    }

    Stop-LiveTray -Process $tray

    Write-LiveLog "Checking SafeOps history."
    $history = Invoke-SafeOpsHistoryWithRetry -Exe $safeOpsExe -AppDataRoot $appDataRoot -InstanceSuffix $instanceSuffix
    foreach ($operation in @("Copy", "Move", "Delete", "Rename")) {
        if ($history -notmatch $operation) {
            throw "SafeOps history did not show $operation. History: $history"
        }
    }

    $undoAvailableCount = ([regex]::Matches($history, "Undo:\s*Available")).Count
    if ($undoAvailableCount -lt 4) {
        throw "SafeOps history did not show undo available for all four operations. History: $history"
    }

    $passed = $true
    Write-LiveLog "SafeOps live Explorer owned-input validation passed."
}
catch {
    try {
        Write-LiveLog "FAILED: $($_.Exception.Message)"
    }
    catch {
    }
    Write-Error $_
    throw
}
finally {
    Stop-LiveTray -Process $tray

    if ($passed -and (Test-Path -LiteralPath $testRoot)) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
    elseif (-not $passed) {
        if (-not [string]::IsNullOrWhiteSpace($externalLogRoot)) {
            try {
                New-Item -ItemType Directory -Path $externalLogRoot -Force | Out-Null
                Copy-Item -LiteralPath $logPath -Destination (Join-Path $externalLogRoot "live-owned-input.log") -Force -ErrorAction SilentlyContinue
                if (Test-Path -LiteralPath $tracePath) {
                    Copy-Item -LiteralPath $tracePath -Destination (Join-Path $externalLogRoot "owned-input-trace.log") -Force -ErrorAction SilentlyContinue
                }
            }
            catch {
            }
        }

        Write-Warning "Preserving failed live owned-input test root: $testRoot"
    }
}
