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
        return result && GetForegroundWindow() == hWnd;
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
        if ($button.Current.Name -in @("OK", "Yes")) {
            $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            return
        }
    }

    throw "SafeOps prompt did not contain an OK/Yes button."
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
$source = Join-Path $sourceRoot "owned-input-source.txt"
$destination = Join-Path $destinationRoot "owned-input-source.txt"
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
    Set-Content -LiteralPath $source -Value "SafeOps live owned input validation"

    Write-LiveLog "Starting SafeOps owned-input tray."
    $tray = Start-SafeOpsTray -Exe $safeOpsDesktopExe -AppDataRoot $appDataRoot -InstanceSuffix $instanceSuffix
    Start-Sleep -Seconds 2
    if ($tray.HasExited) {
        throw "SafeOps owned-input tray exited early with code $($tray.ExitCode)."
    }
    Wait-ForOwnedInputHook -TracePath $tracePath

    Write-LiveLog "Opening Explorer source selection and sending Ctrl+C."
    Start-Process explorer.exe -ArgumentList "/select,`"$source`""
    $sourceExplorer = Wait-ForExplorerWindow -Folder $sourceRoot
    if ($sourceExplorer -eq [IntPtr]::Zero) {
        throw "Could not find live File Explorer source window for $sourceRoot"
    }

    if (-not [SafeOpsOwnedInputNative]::ForceForegroundWindow($sourceExplorer)) {
        throw "Could not focus source Explorer window $sourceExplorer"
    }
    Start-Sleep -Milliseconds 750
    [SafeOpsOwnedInputNative]::SendCtrlC()
    Start-Sleep -Milliseconds 750

    Write-LiveLog "Opening Explorer destination."
    Start-Process explorer.exe -ArgumentList "`"$destinationRoot`""
    $explorer = Wait-ForExplorerWindow -Folder $destinationRoot
    if ($explorer -eq [IntPtr]::Zero) {
        throw "Could not find live File Explorer window for $destinationRoot"
    }

    Write-LiveLog "Sending Ctrl+V to Explorer window $explorer."
    if (-not [SafeOpsOwnedInputNative]::ForceForegroundWindow($explorer)) {
        throw "Could not focus destination Explorer window $explorer"
    }
    Start-Sleep -Milliseconds 500
    [SafeOpsOwnedInputNative]::SendCtrlV()

    Write-LiveLog "Waiting for SafeOps prompt."
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer Ctrl+V did not show a SafeOps ownership prompt."
    }

    Write-LiveLog "Accepting SafeOps prompt."
    Invoke-DialogOk -Dialog $prompt

    Write-LiveLog "Waiting for SafeOps-owned destination file."
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $destination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $destination)) {
        throw "SafeOps-owned Explorer Ctrl+V did not create destination file: $destination"
    }

    Stop-LiveTray -Process $tray

    Write-LiveLog "Checking SafeOps history."
    $history = Invoke-SafeOpsHistoryWithRetry -Exe $safeOpsExe -AppDataRoot $appDataRoot -InstanceSuffix $instanceSuffix
    if ($history -notmatch "Copy" -or $history -notmatch "Undo:\s*Available") {
        throw "SafeOps history did not show an exact copy with undo available. History: $history"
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
