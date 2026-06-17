[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\Safe File Undo-win-x64",
    [switch]$AllowForegroundAutomation,
    [switch]$UseDefaultAppData,
    [string]$TestRootParent,
    [switch]$InitialCopyOnly,
    [switch]$ManualFailureStressOnly
)

$ErrorActionPreference = "Stop"

if ($env:SAFEOPS_ALLOW_FOREGROUND_AUTOMATION -eq "1") {
    $AllowForegroundAutomation = $true
}

if ($env:SAFEOPS_USE_DEFAULT_APPDATA -eq "1") {
    $UseDefaultAppData = $true
}

if ($env:SAFEOPS_MANUAL_FAILURE_STRESS_ONLY -eq "1") {
    $ManualFailureStressOnly = $true
}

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

$safeOpsExe = Join-Path $resolvedPackageRoot "Safe File Undo.exe"
if (-not (Test-Path -LiteralPath $safeOpsExe)) {
    throw "Safe File Undo.exe was not found: $safeOpsExe"
}

$safeOpsDesktopExe = Join-Path $resolvedPackageRoot "Safe File Undo.Desktop.exe"
if (-not (Test-Path -LiteralPath $safeOpsDesktopExe)) {
    throw "Safe File Undo.Desktop.exe was not found: $safeOpsDesktopExe"
}

function Assert-NoConflictingInstalledShellRegistration {
    param([string]$PackageRootPath)

    $expectedRoot = [System.IO.Path]::GetFullPath($PackageRootPath).TrimEnd('\') + '\'
    $registeredExe = $null
    foreach ($path in @(
        "HKCU:\Software\Classes\*\shell\Safe File Undo",
        "HKCU:\Software\Classes\Directory\shell\Safe File Undo"
    )) {
        if (-not (Test-Path -LiteralPath $path)) {
            continue
        }

        $value = (Get-ItemProperty -LiteralPath $path -Name "SafeFileUndoExe" -ErrorAction SilentlyContinue).SafeFileUndoExe
        if (-not [string]::IsNullOrWhiteSpace($value)) {
            $registeredExe = [System.IO.Path]::GetFullPath($value)
            break
        }
    }

    if ([string]::IsNullOrWhiteSpace($registeredExe)) {
        return
    }

    if (-not $registeredExe.StartsWith($expectedRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Live Explorer proof is polluted by an installed Safe File Undo shell registration outside the package under test: $registeredExe. Run the rebuilt installer refresh/uninstall first, or run this proof in a clean Sandbox/VM."
    }
}

Assert-NoConflictingInstalledShellRegistration -PackageRootPath $resolvedPackageRoot

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class SafeOpsOwnedInputNative
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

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

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll")]
    public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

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

    public static void SendEscape()
    {
        keybd_event(0x1B, 0, 0, UIntPtr.Zero);
        keybd_event(0x1B, 0, 0x0002, UIntPtr.Zero);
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

    public static void SendEnter()
    {
        keybd_event(0x0D, 0, 0, UIntPtr.Zero);
        keybd_event(0x0D, 0, 0x0002, UIntPtr.Zero);
    }

    public static void SendF2()
    {
        keybd_event(0x71, 0, 0, UIntPtr.Zero);
        keybd_event(0x71, 0, 0x0002, UIntPtr.Zero);
    }

    public static void SendCtrlZ()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x5A, 0, 0, UIntPtr.Zero);
        keybd_event(0x5A, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
    }

    public static void SendCtrlShiftZ()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x10, 0, 0, UIntPtr.Zero);
        keybd_event(0x5A, 0, 0, UIntPtr.Zero);
        keybd_event(0x5A, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x10, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
    }

    public static void SendCtrlShiftN()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x10, 0, 0, UIntPtr.Zero);
        keybd_event(0x4E, 0, 0, UIntPtr.Zero);
        keybd_event(0x4E, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x10, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
    }

    public static void LeftClick(int x, int y)
    {
        SetCursorPos(x, y);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
    }

    public static void RightClick(int x, int y)
    {
        SetCursorPos(x, y);
        mouse_event(0x0008, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x0010, 0, 0, 0, UIntPtr.Zero);
    }

    public static void LeftDown(int x, int y)
    {
        SetCursorPos(x, y);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
    }

    public static void LeftUp(int x, int y)
    {
        SetCursorPos(x, y);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
    }

    public static void MoveMouse(int x, int y)
    {
        SetCursorPos(x, y);
        mouse_event(0x0001, 0, 0, 0, UIntPtr.Zero);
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

function Set-WindowRectangle {
    param(
        [IntPtr]$Window,
        [int]$X,
        [int]$Y,
        [int]$Width,
        [int]$Height
    )

    [void][SafeOpsOwnedInputNative]::ShowWindow($Window, 9)
    Start-Sleep -Milliseconds 150
    [void][SafeOpsOwnedInputNative]::MoveWindow($Window, $X, $Y, $Width, $Height, $true)
    Start-Sleep -Milliseconds 300
}

function Set-WindowsByTitleRectangle {
    param(
        [string]$Title,
        [int]$X,
        [int]$Y,
        [int]$Width,
        [int]$Height
    )

    [void][SafeOpsOwnedInputNative]::EnumWindows([SafeOpsOwnedInputNative+EnumWindowsProc]{
        param([IntPtr]$hWnd, [IntPtr]$lParam)

        if ([SafeOpsOwnedInputNative]::IsWindowVisible($hWnd) -and (Get-WindowText -Window $hWnd) -eq $Title) {
            Set-WindowRectangle -Window $hWnd -X $X -Y $Y -Width $Width -Height $Height
        }

        return $true
    }, [IntPtr]::Zero)
}

function Get-WindowText {
    param([IntPtr]$Window)

    $builder = [System.Text.StringBuilder]::new(512)
    [void][SafeOpsOwnedInputNative]::GetWindowText($Window, $builder, $builder.Capacity)
    return $builder.ToString()
}

function Find-TopLevelWindowByTitle {
    param([string]$Title)

    $script:SafeOpsOwnedInputFoundWindow = [IntPtr]::Zero
    [void][SafeOpsOwnedInputNative]::EnumWindows([SafeOpsOwnedInputNative+EnumWindowsProc]{
        param([IntPtr]$hWnd, [IntPtr]$lParam)

        if ([SafeOpsOwnedInputNative]::IsWindowVisible($hWnd) -and (Get-WindowText -Window $hWnd) -eq $Title) {
            $script:SafeOpsOwnedInputFoundWindow = $hWnd
            return $false
        }

        return $true
    }, [IntPtr]::Zero)

    return $script:SafeOpsOwnedInputFoundWindow
}

function Get-AutomationElementFromHandleWithRetry {
    param(
        [IntPtr]$Window,
        [string]$Context,
        [int]$TimeoutSeconds = 8
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $lastError = $null
    while ((Get-Date) -lt $deadline) {
        try {
            $element = [System.Windows.Automation.AutomationElement]::FromHandle($Window)
            if ($element -ne $null) {
                return $element
            }
        }
        catch {
            $lastError = $_.Exception.Message
        }

        try {
            [void][SafeOpsOwnedInputNative]::ForceForegroundWindow((Get-ExplorerRootWindow -Window $Window))
        }
        catch {
        }

        Start-Sleep -Milliseconds 250
    }

    if ([string]::IsNullOrWhiteSpace($lastError)) {
        throw "$Context could not read UI Automation element for window $Window"
    }

    throw "$Context could not read UI Automation element for window $Window`: $lastError"
}

function Start-SafeOpsTray {
    param(
        [string]$Exe,
        [string]$AppDataRoot,
        [string]$InstanceSuffix,
        [string]$TraceRoot
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new($Exe)
    $start.Arguments = "--tray-ui"
    $start.UseShellExecute = $false
    if (-not [string]::IsNullOrWhiteSpace($AppDataRoot)) {
        $start.Environment["SAFEOPS_APPDATA_ROOT"] = $AppDataRoot
    }

    if (-not [string]::IsNullOrWhiteSpace($InstanceSuffix)) {
        $start.Environment["SAFEOPS_INSTANCE_SUFFIX"] = $InstanceSuffix
    }

    $start.Environment["SAFEOPS_OWNED_INPUT_TRACE"] = (Join-Path $TraceRoot "owned-input-trace.log")
    $start.Environment["SAFEOPS_CTRLZ_TRACE"] = (Join-Path $TraceRoot "ctrlz-trace.log")
    return [System.Diagnostics.Process]::Start($start)
}

function Wait-ForExplorerWindow {
    param(
        [string]$Folder,
        [int]$TimeoutSeconds = 20
    )

    $shell = New-Object -ComObject Shell.Application
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $expectedTitle = "$(Split-Path -Leaf ([System.IO.Path]::GetFullPath($Folder).TrimEnd('\'))) - File Explorer"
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

        $script:SafeOpsOwnedInputExplorerWindowByTitle = [IntPtr]::Zero
        [void][SafeOpsOwnedInputNative]::EnumWindows([SafeOpsOwnedInputNative+EnumWindowsProc]{
            param([IntPtr]$hWnd, [IntPtr]$lParam)

            if ([SafeOpsOwnedInputNative]::IsWindowVisible($hWnd)) {
                $title = Get-WindowText -Window $hWnd
                if ($title.Equals($expectedTitle, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $script:SafeOpsOwnedInputExplorerWindowByTitle = $hWnd
                    return $false
                }
            }

            return $true
        }, [IntPtr]::Zero)

        if ($script:SafeOpsOwnedInputExplorerWindowByTitle -ne [IntPtr]::Zero) {
            return $script:SafeOpsOwnedInputExplorerWindowByTitle
        }

        Start-Sleep -Milliseconds 250
    }

    return [IntPtr]::Zero
}

function Get-OpenExplorerFolderSummary {
    try {
        $shell = New-Object -ComObject Shell.Application
        $folders = New-Object System.Collections.Generic.List[string]
        foreach ($window in @($shell.Windows())) {
            try {
                $folders.Add([string]$window.Document.Folder.Self.Path)
            }
            catch {
            }
        }

        return $folders -join " | "
    }
    catch {
        return "unavailable: $($_.Exception.Message)"
    }
}

function Get-TestExplorerWindowForReuse {
    param([string]$Root)

    if ([string]::IsNullOrWhiteSpace($Root) -or -not (Test-Path -LiteralPath $Root -PathType Container)) {
        return $null
    }

    try {
        $rootFullPath = [System.IO.Path]::GetFullPath($Root).TrimEnd('\')
        $shell = New-Object -ComObject Shell.Application
        foreach ($window in @($shell.Windows())) {
            try {
                $folder = [System.IO.Path]::GetFullPath([string]$window.Document.Folder.Self.Path).TrimEnd('\')
                if ($folder.Equals($rootFullPath, [System.StringComparison]::OrdinalIgnoreCase) -or
                    $folder.StartsWith($rootFullPath + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
                    return $window
                }
            }
            catch {
            }
        }
    }
    catch {
    }

    return $null
}

function Get-RemainingStepSeconds {
    param(
        [datetime]$Deadline,
        [int]$DefaultSeconds = 1
    )

    $remaining = [int][Math]::Ceiling(($Deadline - (Get-Date)).TotalSeconds)
    if ($remaining -lt 1) {
        return $DefaultSeconds
    }

    return $remaining
}

function Wait-ForExplorerSelection {
    param(
        [string]$Path,
        [int]$TimeoutSeconds = 20
    )

    $folder = Split-Path -Parent $Path
    $expectedPath = [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
    $shell = New-Object -ComObject Shell.Application
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($window in $shell.Windows()) {
            try {
                $windowFolder = [System.IO.Path]::GetFullPath([string]$window.Document.Folder.Self.Path).TrimEnd('\')
                if (-not $windowFolder.Equals([System.IO.Path]::GetFullPath($folder).TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) {
                    continue
                }

                foreach ($item in $window.Document.SelectedItems()) {
                    $selectedPath = [System.IO.Path]::GetFullPath([string]$item.Path).TrimEnd('\')
                    if ($selectedPath.Equals($expectedPath, [System.StringComparison]::OrdinalIgnoreCase)) {
                        return [IntPtr]([int64]$window.HWND)
                    }
                }
            }
            catch {
            }
        }

        Start-Sleep -Milliseconds 250
    }

    return [IntPtr]::Zero
}

function Assert-NoAutomaticSafeOpsWindow {
    param([string]$Context)

    foreach ($title in @("Safe File Undo", "Safe File Undo Rename", "Item Not Found")) {
        $window = Wait-ForNamedWindow -Name $title -TimeoutSeconds 1
        if ($window -ne $null) {
            throw "$Context opened unexpected window '$title'. Normal Explorer operations must stay silent."
        }
    }
}

function Assert-NoNativeExplorerInterruptedAction {
    param([string]$Context)

    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $windows = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Children,
        [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($window in $windows) {
        $title = $window.Current.Name
        if ($title -eq "Replace or Skip Files" -or $title -match '^[1-9]\d* Interrupted Actions?$') {
            Write-LiveLog "$Context opened native Explorer interrupted action '$title'; closing it."
            [SafeOpsOwnedInputNative]::SetForegroundWindow([IntPtr]$window.Current.NativeWindowHandle)
            Start-Sleep -Milliseconds 100
            [SafeOpsOwnedInputNative]::SendEscape()
            Start-Sleep -Milliseconds 500
            throw "$Context opened native Explorer interrupted action '$title'. The proof must own or avoid native Explorer modal prompts."
        }
    }
}

function Assert-ClipboardContainsPath {
    param(
        [string]$ExpectedPath,
        [string]$Context,
        [int]$TimeoutSeconds = 8
    )

    $expectedFullPath = [System.IO.Path]::GetFullPath($ExpectedPath)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $lastPaths = @()
    while ((Get-Date) -lt $deadline) {
        try {
            if ([System.Windows.Forms.Clipboard]::ContainsFileDropList()) {
                $dropList = [System.Windows.Forms.Clipboard]::GetFileDropList()
                $lastPaths = @($dropList | ForEach-Object { [System.IO.Path]::GetFullPath([string]$_) })
                if ($lastPaths | Where-Object { $_.Equals($expectedFullPath, [System.StringComparison]::OrdinalIgnoreCase) }) {
                    Write-LiveLog "$Context placed expected file on clipboard: $expectedFullPath"
                    return
                }
            }
        }
        catch {
            Write-LiveLog "$Context clipboard check skipped transient failure: $($_.Exception.Message)"
        }

        Start-Sleep -Milliseconds 250
    }

    throw "$Context did not place expected file on clipboard. Expected: $expectedFullPath Last clipboard paths: $($lastPaths -join ', ')"
}

function Assert-ClipboardContainsPaths {
    param(
        [string[]]$ExpectedPaths,
        [string]$Context,
        [int]$TimeoutSeconds = 8
    )

    $expectedFullPaths = @($ExpectedPaths | ForEach-Object { [System.IO.Path]::GetFullPath($_) })
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $lastPaths = @()
    while ((Get-Date) -lt $deadline) {
        try {
            if ([System.Windows.Forms.Clipboard]::ContainsFileDropList()) {
                $dropList = [System.Windows.Forms.Clipboard]::GetFileDropList()
                $lastPaths = @($dropList | ForEach-Object { [System.IO.Path]::GetFullPath([string]$_) })
                $missing = @($expectedFullPaths | Where-Object {
                    $expected = $_
                    -not ($lastPaths | Where-Object { $_.Equals($expected, [System.StringComparison]::OrdinalIgnoreCase) })
                })
                if ($missing.Count -eq 0) {
                    Write-LiveLog "$Context placed expected files on clipboard: $($expectedFullPaths -join ', ')"
                    return
                }
            }
        }
        catch {
            Write-LiveLog "$Context clipboard check skipped transient failure: $($_.Exception.Message)"
        }

        Start-Sleep -Milliseconds 250
    }

    throw "$Context did not place expected files on clipboard. Expected: $($expectedFullPaths -join ', ') Last clipboard paths: $($lastPaths -join ', ')"
}

function Invoke-ExplorerContextMenuCommandAndVerifyClipboard {
    param(
        [IntPtr]$ExplorerWindow,
        [string]$CommandName,
        [string]$ItemName,
        [string]$ExpectedClipboardPath
    )

    $lastError = $null
    for ($attempt = 1; $attempt -le 2; $attempt++) {
        if ($attempt -eq 1) {
            Invoke-ExplorerContextMenuCommand -ExplorerWindow $ExplorerWindow -CommandName $CommandName -ItemName $ItemName
        }
        else {
            Invoke-ExplorerContextMenuKeyboardCommand -ExplorerWindow $ExplorerWindow -CommandName $CommandName
        }

        try {
            Assert-ClipboardContainsPath -ExpectedPath $ExpectedClipboardPath -Context "Explorer context-menu $CommandName"
            return
        }
        catch {
            $lastError = $_
            Write-LiveLog "Explorer context-menu $CommandName attempt $attempt did not update clipboard: $($_.Exception.Message)"
            Start-Sleep -Milliseconds 500
        }
    }

    throw $lastError
}

function Invoke-ExplorerKeyboardClipboardCommandAndVerify {
    param(
        [string]$Path,
        [string]$CommandName
    )

    $lastError = $null
    $itemName = Split-Path -Leaf $Path
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $window = Focus-ExplorerSelection -Path $Path
        try {
            [System.Windows.Forms.Clipboard]::Clear()
        }
        catch {
        }

        Start-Sleep -Milliseconds 150
        if ($CommandName -eq "Copy") {
            [SafeOpsOwnedInputNative]::SendCtrlC()
        }
        elseif ($CommandName -eq "Cut") {
            [SafeOpsOwnedInputNative]::SendCtrlX()
        }
        else {
            throw "Unsupported Explorer keyboard clipboard command: $CommandName"
        }

        try {
            Assert-ClipboardContainsPath -ExpectedPath $Path -Context "Explorer Ctrl+$($CommandName[0])"
            return
        }
        catch {
            $lastError = $_
            Write-LiveLog "Explorer Ctrl+$($CommandName[0]) attempt $attempt did not update clipboard: $($_.Exception.Message)"
            Start-Sleep -Milliseconds 500
        }
    }

    throw $lastError
}

function Invoke-ExplorerKeyboardCopyAllInFolderAndVerify {
    param(
        [string]$Folder,
        [string[]]$ExpectedClipboardPaths
    )

    $lastError = $null
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $window = Focus-ExplorerFolder -Folder $Folder
        Assert-ForegroundExplorerWindow -Window $window -Context "Explorer multi-file Ctrl+C attempt $attempt"
        [System.Windows.Forms.SendKeys]::SendWait("^a")
        Start-Sleep -Milliseconds 500
        [SafeOpsOwnedInputNative]::SendCtrlC()

        try {
            Assert-ClipboardContainsPaths -ExpectedPaths $ExpectedClipboardPaths -Context "Explorer multi-file Ctrl+C"
            return
        }
        catch {
            $lastError = $_
            Write-LiveLog "Explorer multi-file Ctrl+C attempt $attempt did not update clipboard: $($_.Exception.Message)"
            Start-Sleep -Milliseconds 500
        }
    }

    throw $lastError
}

function Invoke-ExplorerKeyboardCutAllInFolderAndVerify {
    param(
        [string]$Folder,
        [string[]]$ExpectedClipboardPaths
    )

    $lastError = $null
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $window = Focus-ExplorerFolder -Folder $Folder
        Assert-ForegroundExplorerWindow -Window $window -Context "Explorer multi-file Ctrl+X attempt $attempt"
        [System.Windows.Forms.SendKeys]::SendWait("^a")
        Start-Sleep -Milliseconds 500
        [SafeOpsOwnedInputNative]::SendCtrlX()

        try {
            Assert-ClipboardContainsPaths -ExpectedPaths $ExpectedClipboardPaths -Context "Explorer multi-file Ctrl+X"
            return
        }
        catch {
            $lastError = $_
            Write-LiveLog "Explorer multi-file Ctrl+X attempt $attempt did not update clipboard: $($_.Exception.Message)"
            Start-Sleep -Milliseconds 500
        }
    }

    throw $lastError
}

function New-LargeBinaryFiles {
    param(
        [string]$Folder,
        [string]$Prefix,
        [int]$Count,
        [int]$MegabytesPerFile,
        [string]$Extension = ".flac"
    )

    New-Item -ItemType Directory -Path $Folder -Force | Out-Null
    if (-not $Extension.StartsWith(".")) {
        $Extension = ".$Extension"
    }

    $bufferSize = 1024 * 1024
    $buffer = New-Object byte[] $bufferSize
    for ($index = 0; $index -lt $buffer.Length; $index++) {
        $buffer[$index] = [byte](($index * 31 + 17) % 251)
    }

    $paths = New-Object System.Collections.Generic.List[string]
    for ($fileIndex = 0; $fileIndex -lt $Count; $fileIndex++) {
        $path = Join-Path $Folder ("{0}-{1:D3}{2}" -f $Prefix, $fileIndex, $Extension)
        $stream = [System.IO.File]::Open($path, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        try {
            for ($megabyte = 0; $megabyte -lt $MegabytesPerFile; $megabyte++) {
                $stream.Write($buffer, 0, $buffer.Length)
            }
        }
        finally {
            $stream.Dispose()
        }

        $paths.Add($path)
    }

    return $paths.ToArray()
}

function New-MixedBinaryFiles {
    param(
        [string]$Folder,
        [string]$Prefix,
        [int]$Count,
        [int]$MegabytesPerFile,
        [string[]]$Extensions
    )

    New-Item -ItemType Directory -Path $Folder -Force | Out-Null
    $bufferSize = 1024 * 1024
    $buffer = New-Object byte[] $bufferSize
    for ($index = 0; $index -lt $buffer.Length; $index++) {
        $buffer[$index] = [byte](($index * 17 + 43) % 251)
    }

    $paths = New-Object System.Collections.Generic.List[string]
    for ($fileIndex = 0; $fileIndex -lt $Count; $fileIndex++) {
        $extension = $Extensions[$fileIndex % $Extensions.Count]
        if (-not $extension.StartsWith(".")) {
            $extension = ".$extension"
        }

        $path = Join-Path $Folder ("{0}-{1:D3}{2}" -f $Prefix, $fileIndex, $extension)
        $stream = [System.IO.File]::Open($path, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        try {
            for ($megabyte = 0; $megabyte -lt $MegabytesPerFile; $megabyte++) {
                $stream.Write($buffer, 0, $buffer.Length)
            }
        }
        finally {
            $stream.Dispose()
        }

        $paths.Add($path)
    }

    return $paths.ToArray()
}

function New-SparseLargeFile {
    param(
        [string]$Path,
        [long]$Bytes
    )

    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    [System.IO.File]::WriteAllBytes($Path, [byte[]]::new(0))
    try {
        & fsutil.exe sparse setflag $Path | Out-Null
    }
    catch {
        Write-LiveLog "Could not mark sparse test file with fsutil; continuing with FileStream length: $($_.Exception.Message)"
    }

    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
    try {
        $stream.SetLength($Bytes)
        $stream.Position = 0
        $stream.WriteByte(0x53)
        $stream.Position = $Bytes - 1
        $stream.WriteByte(0x55)
    }
    finally {
        $stream.Dispose()
    }
}

function Invoke-LiveProcessWithTimeout {
    param(
        [string]$FilePath,
        [string[]]$ArgumentList,
        [int]$TimeoutSeconds,
        [string]$Context
    )

    $stdout = Join-Path $env:TEMP ("safe-file-undo-live-stdout-{0}.log" -f ([guid]::NewGuid().ToString("N")))
    $stderr = Join-Path $env:TEMP ("safe-file-undo-live-stderr-{0}.log" -f ([guid]::NewGuid().ToString("N")))
    $process = Start-Process -FilePath $FilePath -ArgumentList $ArgumentList -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        try {
            $process.Kill()
            $process.WaitForExit(5000) | Out-Null
        }
        catch {
        }

        $out = if (Test-Path -LiteralPath $stdout) { Get-Content -LiteralPath $stdout -Raw } else { "" }
        $err = if (Test-Path -LiteralPath $stderr) { Get-Content -LiteralPath $stderr -Raw } else { "" }
        Remove-Item -LiteralPath $stdout, $stderr -Force -ErrorAction SilentlyContinue
        throw "$Context timed out after ${TimeoutSeconds}s. Stdout=$out Stderr=$err"
    }

    $output = @()
    if (Test-Path -LiteralPath $stdout) {
        $output += Get-Content -LiteralPath $stdout
    }
    if (Test-Path -LiteralPath $stderr) {
        $output += Get-Content -LiteralPath $stderr
    }

    $exitCode = $process.ExitCode
    Remove-Item -LiteralPath $stdout, $stderr -Force -ErrorAction SilentlyContinue
    return [pscustomobject]@{
        ExitCode = $exitCode
        Output = $output
    }
}

function New-TestVhdDriveRoot {
    param(
        [string]$Root
    )

    $letter = @(86..90 | ForEach-Object { [char]$_ } | Where-Object { -not (Test-Path ("{0}:\" -f $_)) } | Select-Object -First 1)[0]
    if ($letter -eq $null) {
        throw "No free drive letter was available for VHD-backed cross-volume proof."
    }

    $vhdPath = Join-Path $Root "safeops-cross-volume.vhdx"
    $diskpartScript = Join-Path $Root "create-safeops-cross-volume-vhd.txt"
    @"
create vdisk file="$vhdPath" maximum=512 type=expandable
select vdisk file="$vhdPath"
attach vdisk
create partition primary
format fs=ntfs quick label=SafeOpsXVol
assign letter=$letter
exit
"@ | Set-Content -LiteralPath $diskpartScript

    Write-LiveLog "Creating VHD-backed cross-volume test drive ${letter}: at $vhdPath"
    $vds = Get-Service -Name vds -ErrorAction SilentlyContinue
    if ($vds -ne $null) {
        Write-LiveLog "Virtual Disk Service state before VHD proof: $($vds.Status)"
        if ($vds.Status -ne "Running") {
            try {
                Start-Service -Name vds -ErrorAction Stop
                $vds.WaitForStatus("Running", [TimeSpan]::FromSeconds(10))
                Write-LiveLog "Virtual Disk Service started for VHD proof."
            }
            catch {
                Write-LiveLog "Virtual Disk Service could not be started for VHD proof: $($_.Exception.Message)"
            }
        }
    }
    else {
        Write-LiveLog "Virtual Disk Service was not present before VHD proof."
    }

    $diskpartResult = Invoke-LiveProcessWithTimeout -FilePath "diskpart.exe" -ArgumentList @("/s", $diskpartScript) -TimeoutSeconds 45 -Context "DiskPart VHD-backed cross-volume setup"
    $diskpartText = $diskpartResult.Output -join ' | '
    if (($diskpartResult.ExitCode -ne $null -and $diskpartResult.ExitCode -ne 0) -or
        $diskpartText -match "Virtual Disk Service error|DiskPart has encountered an error|failed to initialize") {
        Write-LiveLog "DiskPart could not create a VHD-backed drive in this Sandbox. Falling back to subst drive-letter proof. Exit=$($diskpartResult.ExitCode) Output=$($diskpartResult.Output -join ' | ')"
        $substTarget = Join-Path $Root "SubstDriveRoot"
        New-Item -ItemType Directory -Path $substTarget -Force | Out-Null
        $substResult = Invoke-LiveProcessWithTimeout -FilePath "subst.exe" -ArgumentList @(("{0}:" -f $letter), $substTarget) -TimeoutSeconds 10 -Context "subst fallback drive-letter setup"
        if ($substResult.ExitCode -ne $null -and $substResult.ExitCode -ne 0) {
            throw "Could not create VHD or subst drive-letter proof drive. Subst exit=$($substResult.ExitCode) Output=$($substResult.Output -join ' | ')"
        }
    }
    else {
        Write-LiveLog "DiskPart VHD-backed cross-volume setup completed. Output=$($diskpartResult.Output -join ' | ')"
    }

    $driveRoot = "{0}:\" -f $letter
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $driveRoot)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $driveRoot)) {
        throw "Cross-volume/drive-letter test drive did not appear: $driveRoot"
    }

    $testDriveRoot = Join-Path $driveRoot "SafeOpsCrossVolume"
    New-Item -ItemType Directory -Path $testDriveRoot -Force | Out-Null
    return $testDriveRoot
}

function Join-LeafPaths {
    param(
        [string]$Folder,
        [string[]]$SourcePaths
    )

    return @($SourcePaths | ForEach-Object { Join-Path $Folder (Split-Path -Leaf $_) })
}

function Get-ExplorerContextMenuAccelerator {
    param([string]$CommandName)

    switch ($CommandName) {
        "Copy" { return "c" }
        "Cut" { return "t" }
        "Rename" { return "m" }
        "Delete" { return "d" }
        "Paste" { return "p" }
        default { throw "No context-menu keyboard accelerator is defined for $CommandName." }
    }
}

function Invoke-ExplorerContextMenuKeyboardCommand {
    param(
        [IntPtr]$ExplorerWindow,
        [string]$CommandName
    )

    $accelerator = Get-ExplorerContextMenuAccelerator -CommandName $CommandName

    [void][SafeOpsOwnedInputNative]::ForceForegroundWindow($ExplorerWindow)
    Start-Sleep -Milliseconds 250
    Write-LiveLog "Opening Explorer context menu by keyboard for '$CommandName'."
    [System.Windows.Forms.SendKeys]::SendWait("+{F10}")
    Start-Sleep -Milliseconds 500
    [System.Windows.Forms.SendKeys]::SendWait($accelerator)
}

function Get-AutomationValueText {
    param([System.Windows.Automation.AutomationElement]$Element)

    if ($Element -eq $null) {
        return ""
    }

    $patternObject = $null
    if ($Element.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$patternObject)) {
        $pattern = [System.Windows.Automation.ValuePattern]$patternObject
        return [string]$pattern.Current.Value
    }

    return [string]$Element.Current.Name
}

function Wait-ForFocusedInlineRenameEdit {
    param(
        [string]$ExpectedCurrentName = "",
        [int]$TimeoutSeconds = 4
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $focused = [System.Windows.Automation.AutomationElement]::FocusedElement
        if ($focused -ne $null -and
            $focused.Current.ControlType -eq [System.Windows.Automation.ControlType]::Edit) {
            $focusedText = Get-AutomationValueText -Element $focused
            Write-LiveLog "Focused inline rename candidate name='$($focused.Current.Name)' value='$focusedText' rect='$($focused.Current.BoundingRectangle)' hasKeyboardFocus='$($focused.Current.HasKeyboardFocus)'"
            if ([string]::IsNullOrWhiteSpace($ExpectedCurrentName) -or
                $focusedText -eq $ExpectedCurrentName -or
                $focusedText -eq [System.IO.Path]::GetFileNameWithoutExtension($ExpectedCurrentName)) {
                return $focused
            }
        }

        Start-Sleep -Milliseconds 100
    }

    return $null
}

function Rename-ExplorerInlineSelection {
    param(
        [string]$NewName,
        [string]$ExpectedCurrentName = ""
    )

    $editElement = Wait-ForFocusedInlineRenameEdit -ExpectedCurrentName $ExpectedCurrentName -TimeoutSeconds 8

    if ($editElement -eq $null) {
        throw "Explorer inline rename edit did not become focused before typing the new name."
    }

    Write-LiveLog "Inline rename selected edit type='$($editElement.Current.ControlType.ProgrammaticName)' name='$($editElement.Current.Name)' rect='$($editElement.Current.BoundingRectangle)'"
    try {
        $editElement.SetFocus()
        Start-Sleep -Milliseconds 100
    }
    catch {
        Write-LiveLog "Inline rename SetFocus failed: $($_.Exception.Message)"
    }

    $valuePatternObject = $null
    $targetNewName = $NewName
    if ($editElement.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$valuePatternObject)) {
        $valuePattern = [System.Windows.Automation.ValuePattern]$valuePatternObject
        $valueBefore = $valuePattern.Current.Value
        $newNameStem = [System.IO.Path]::GetFileNameWithoutExtension($NewName)
        if (-not [string]::IsNullOrWhiteSpace($newNameStem) -and
            -not [string]::IsNullOrWhiteSpace([System.IO.Path]::GetExtension($NewName)) -and
            -not [string]::IsNullOrWhiteSpace($valueBefore) -and
            [string]::IsNullOrWhiteSpace([System.IO.Path]::GetExtension($valueBefore))) {
            $targetNewName = $newNameStem
        }

        Write-LiveLog "Inline rename selected edit value-before='$valueBefore' target='$targetNewName' readOnly='$($valuePattern.Current.IsReadOnly)'"
    }

    Write-LiveLog "Inline rename replacing text through focused keyboard input."
    Click-ElementCenter -Element $editElement
    Start-Sleep -Milliseconds 250
    [System.Windows.Forms.SendKeys]::SendWait("^a")
    Start-Sleep -Milliseconds 150
    [System.Windows.Forms.SendKeys]::SendWait($targetNewName)
    Start-Sleep -Milliseconds 250

    $verified = $false
    $verifyDeadline = (Get-Date).AddSeconds(4)
    while ((Get-Date) -lt $verifyDeadline) {
        $current = [System.Windows.Automation.AutomationElement]::FocusedElement
        if ($current -eq $null -or
            $current.Current.ControlType -ne [System.Windows.Automation.ControlType]::Edit) {
            $current = $editElement
        }

        $currentPatternObject = $null
        if ($current.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$currentPatternObject)) {
            $currentPattern = [System.Windows.Automation.ValuePattern]$currentPatternObject
            Write-LiveLog "Inline rename verify value='$($currentPattern.Current.Value)' expected='$targetNewName'"
            if ($currentPattern.Current.Value -eq $targetNewName) {
                $verified = $true
                break
            }
        }

        Start-Sleep -Milliseconds 100
    }

    if (-not $verified) {
        throw "Explorer inline rename edit did not contain expected value '$targetNewName' before Enter."
    }

    [SafeOpsOwnedInputNative]::SendEnter()
}

function Start-ExplorerF2RenameAndVerify {
    param(
        [string]$Path,
        [string]$Context
    )

    $itemName = Split-Path -Leaf $Path
    $lastError = $null
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            $window = Focus-ExplorerSelection -Path $Path
            Select-ExplorerItemInWindow -ExplorerWindow $window -ItemName $itemName
            [SafeOpsOwnedInputNative]::SendF2()
            Assert-NoAutomaticSafeOpsWindow -Context $Context

            $editElement = Wait-ForFocusedInlineRenameEdit -ExpectedCurrentName $itemName -TimeoutSeconds 4
            if ($editElement -ne $null) {
                Write-LiveLog "$Context opened inline rename edit on attempt $attempt."
                return
            }

            $lastError = "$Context did not open inline rename edit on attempt $attempt."
            Write-LiveLog $lastError
        }
        catch {
            $lastError = $_.Exception.Message
            Write-LiveLog "$Context attempt $attempt failed to start inline rename: $lastError"
        }

        Start-Sleep -Milliseconds 500
    }

    throw $lastError
}

function Wait-ForNamedWindow {
    param(
        [string]$Name,
        [int]$TimeoutSeconds = 15
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ($Name -eq "Safe File Undo Ctrl+Z") {
            $nativePromptWindow = Find-TopLevelWindowByTitle -Title $Name
            if ($nativePromptWindow -ne [IntPtr]::Zero) {
                $nativePromptElement = [System.Windows.Automation.AutomationElement]::FromHandle($nativePromptWindow)
                if ($nativePromptElement -ne $null) {
                    return $nativePromptElement
                }
            }

            $safeDialog = Find-SafeFileUndoCtrlZDialog
            if ($safeDialog -ne $null) {
                return $safeDialog
            }
        }

        $root = [System.Windows.Automation.AutomationElement]::RootElement
        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $Name)
        $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if ($window -ne $null) {
            return $window
        }

        $nativeWindow = Find-TopLevelWindowByTitle -Title $Name
        if ($nativeWindow -ne [IntPtr]::Zero) {
            $element = [System.Windows.Automation.AutomationElement]::FromHandle($nativeWindow)
            if ($element -ne $null) {
                return $element
            }
        }

        Start-Sleep -Milliseconds 250
    }

    return $null
}

function Find-SafeFileUndoCtrlZDialog {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $windowCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Window)
    $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $windowCondition)
    foreach ($window in $windows) {
        $name = $window.Current.Name
        try {
            $processName = (Get-Process -Id $window.Current.ProcessId -ErrorAction Stop).ProcessName
            if ($processName -eq "explorer") {
                continue
            }
        }
        catch {
        }

        $text = Get-DialogText -Dialog $window
        $buttons = Get-DialogButtonNames -Dialog $window
        $hasApprove = $buttons | Where-Object { $_ -eq "Approve Safe File Undo Ctrl+Z undo" -or $_ -eq "Approve" }
        $hasReject = $buttons | Where-Object { $_ -eq "Reject Safe File Undo Ctrl+Z undo" -or $_ -eq "Reject" }
        if ($hasApprove -and $hasReject -and
            ($name -match "Safe File Undo|Ctrl\+Z|Undo|Redo" -or $text -match "Safe File Undo|Ctrl\+Z|Action:|Item:|Items:|Undo|Redo")) {
            Write-LiveLog "Detected Safe File Undo Ctrl+Z dialog by contract. Window='$name' Buttons='$($buttons -join ', ')' Text='$text'"
            return $window
        }
    }

    return $null
}

function Get-DialogText {
    param([System.Windows.Automation.AutomationElement]$Dialog)

    $textCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)
    $values = New-Object System.Collections.Generic.List[string]
    foreach ($text in $texts) {
        if (-not [string]::IsNullOrWhiteSpace($text.Current.Name)) {
            $values.Add($text.Current.Name)
        }
    }

    return ($values -join "`n")
}

function Get-DialogButtonNames {
    param([System.Windows.Automation.AutomationElement]$Dialog)

    $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $buttons = $Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
    $values = New-Object System.Collections.Generic.List[string]
    foreach ($button in $buttons) {
        if (-not [string]::IsNullOrWhiteSpace($button.Current.Name)) {
            $values.Add($button.Current.Name)
        }
    }

    return $values
}

function Test-DialogLabelValue {
    param(
        [string]$DialogText,
        [string]$Label,
        [string]$ExpectedValue
    )

    if ($DialogText -match [regex]::Escape("${Label}: $ExpectedValue")) {
        return $true
    }

    $lines = @($DialogText -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_.Length -gt 0 })
    for ($index = 0; $index -lt $lines.Count; $index++) {
        if ($lines[$index] -eq "${Label}:" -and
            $index + 1 -lt $lines.Count -and
            $lines[$index + 1] -eq $ExpectedValue) {
            return $true
        }
    }

    return $false
}

function Get-CtrlZRenderedLatencySince {
    param(
        [datetime]$Start,
        [int]$TimeoutSeconds = 2
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if (Test-Path -LiteralPath $ctrlZTracePath) {
            foreach ($line in Get-Content -LiteralPath $ctrlZTracePath -Tail 120 -ErrorAction SilentlyContinue) {
                if ($line -notmatch 'native-dialog-content-rendered') {
                    continue
                }

                $spaceIndex = $line.IndexOf(' ')
                if ($spaceIndex -le 0) {
                    continue
                }

                try {
                    $stamp = [datetimeoffset]::Parse($line.Substring(0, $spaceIndex))
                    $startOffset = [datetimeoffset]$Start
                    if ($stamp -ge $startOffset) {
                        return ($stamp - $startOffset).TotalSeconds
                    }
                }
                catch {
                }
            }
        }

        Start-Sleep -Milliseconds 100
    }

    return $null
}

function Assert-CtrlZPromptLatency {
    param(
        [string]$Context,
        [datetime]$PromptStart,
        [double]$ObservedLatency,
        [double]$MaxPromptSeconds,
        [string]$PromptKind = "prompt"
    )

    $renderLatency = Get-CtrlZRenderedLatencySince -Start $PromptStart
    if ($renderLatency -ne $null) {
        if ($renderLatency -gt $MaxPromptSeconds) {
            throw "Explorer Ctrl+Z $PromptKind after $Context rendered too slowly: $([Math]::Round($renderLatency, 2))s > ${MaxPromptSeconds}s."
        }

        Write-LiveLog "Ctrl+Z $PromptKind after $Context rendered in $([Math]::Round($renderLatency, 2))s; verifier found it in $([Math]::Round($ObservedLatency, 2))s."
        return
    }

    if ($ObservedLatency -gt $MaxPromptSeconds) {
        throw "Explorer Ctrl+Z $PromptKind after $Context was too slow and no render trace was found: $([Math]::Round($ObservedLatency, 2))s > ${MaxPromptSeconds}s."
    }

    Write-LiveLog "Ctrl+Z $PromptKind after $Context appeared in $([Math]::Round($ObservedLatency, 2))s."
}

function Invoke-NativeExplorerReplaceIfPrompted {
    param(
        [string]$Context,
        [int]$TimeoutSeconds = 8
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($title in @("Replace or Skip Files", "1 Interrupted Action")) {
            $dialog = Wait-ForNamedWindow -Name $title -TimeoutSeconds 1
            if ($dialog -eq $null) {
                continue
            }

            $dialogName = $dialog.Current.Name
            if ($dialogName -match '^[2-9]\d* Interrupted Actions$') {
                throw "$Context opened duplicate native Explorer interrupted actions: '$dialogName'."
            }

            $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Button)
            $buttons = $dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
            foreach ($button in $buttons) {
                $name = ($button.Current.Name -replace '&', '').Trim()
                if ($name -eq "Replace the file in the destination") {
                    Write-LiveLog "$Context accepted native Explorer overwrite prompt."
                    $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
                    $pattern.Invoke()
                    Start-Sleep -Milliseconds 500
                    return $true
                }
            }

            throw "$Context opened native Explorer overwrite prompt but the Replace option was not found. Buttons: $((Get-DialogButtonNames -Dialog $dialog) -join ', ')"
        }

        Start-Sleep -Milliseconds 250
    }

    Write-LiveLog "$Context did not show a native Explorer overwrite prompt within ${TimeoutSeconds}s."
    return $false
}

function Invoke-NativeExplorerTooBigDeleteIfPrompted {
    param(
        [string]$Context,
        [ValidateSet("Yes", "No")]
        [string]$Choice,
        [int]$TimeoutSeconds = 8
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($title in @("Delete File", "Delete Multiple Items", "3 Interrupted Actions")) {
            $dialog = Wait-ForNamedWindow -Name $title -TimeoutSeconds 1
            if ($dialog -eq $null) {
                continue
            }

            $dialogText = Get-DialogText -Dialog $dialog
            if ($dialogText -notmatch "too big to recycle|permanently delete") {
                continue
            }

            $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Button)
            $buttons = $dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
            foreach ($button in $buttons) {
                $name = ($button.Current.Name -replace '&', '').Trim()
                if ($name -eq $Choice) {
                    Write-LiveLog "$Context answered native permanent-delete prompt with $Choice."
                    $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
                    $pattern.Invoke()
                    Start-Sleep -Milliseconds 500
                    return $true
                }
            }

            throw "$Context opened native permanent-delete prompt but the $Choice button was not found. Buttons: $((Get-DialogButtonNames -Dialog $dialog) -join ', ')"
        }

        Start-Sleep -Milliseconds 250
    }

    return $false
}

function Assert-CtrlZDialogContract {
    param(
        [System.Windows.Automation.AutomationElement]$Dialog,
        [string]$ExpectedTitle,
        [string]$ExpectedAction,
        [string]$ExpectedItem,
        [string]$ForbiddenFullPath,
        [IntPtr]$ExpectedOwnerWindow = [IntPtr]::Zero
    )

    $dialogText = Get-DialogText -Dialog $Dialog
    $buttonNames = Get-DialogButtonNames -Dialog $Dialog
    $buttonText = ($buttonNames -join "`n")

    if ($dialogText -notmatch [regex]::Escape($ExpectedTitle)) {
        throw "Safe File Undo Ctrl+Z dialog title/content did not identify '$ExpectedTitle'. Dialog text: $dialogText"
    }

    if (-not (Test-DialogLabelValue -DialogText $dialogText -Label "Action" -ExpectedValue $ExpectedAction)) {
        throw "Safe File Undo Ctrl+Z dialog did not show exact action '$ExpectedAction'. Dialog text: $dialogText"
    }

    if (-not (Test-DialogLabelValue -DialogText $dialogText -Label "Item" -ExpectedValue $ExpectedItem) -and
        -not (Test-DialogLabelValue -DialogText $dialogText -Label "Items" -ExpectedValue $ExpectedItem)) {
        throw "Safe File Undo Ctrl+Z dialog did not show exact item '$ExpectedItem'. Dialog text: $dialogText"
    }

    if ($dialogText -match "Cannot undo exactly|Unknown|Transaction:|Payload") {
        throw "Safe File Undo Ctrl+Z dialog exposed blocked/unknown/debug text. Dialog text: $dialogText"
    }

    if (-not [string]::IsNullOrWhiteSpace($ForbiddenFullPath) -and $dialogText.IndexOf($ForbiddenFullPath, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        throw "Safe File Undo Ctrl+Z dialog primary text exposed a full path instead of a short path. Dialog text: $dialogText"
    }

    if (-not ($buttonNames | Where-Object { $_ -eq "Approve Safe File Undo Ctrl+Z undo" -or $_ -eq "Approve" })) {
        throw "Safe File Undo Ctrl+Z dialog did not contain an Approve button. Buttons: $buttonText"
    }

    if (-not ($buttonNames | Where-Object { $_ -eq "Reject Safe File Undo Ctrl+Z undo" -or $_ -eq "Reject" })) {
        throw "Safe File Undo Ctrl+Z dialog did not contain a Reject button. Buttons: $buttonText"
    }

    $rect = $Dialog.Current.BoundingRectangle
    if (-not $rect.IsEmpty -and $rect.Width -gt 360) {
        throw "Safe File Undo Ctrl+Z dialog is too wide for the compact prompt contract. Width: $($rect.Width). Dialog text: $dialogText"
    }

    if ($ExpectedOwnerWindow -ne [IntPtr]::Zero) {
        Assert-DialogCenteredOverWindow -Dialog $Dialog -OwnerWindow $ExpectedOwnerWindow
    }
}

function Assert-DialogCenteredOverWindow {
    param(
        [System.Windows.Automation.AutomationElement]$Dialog,
        [IntPtr]$OwnerWindow
    )

    $ownerRect = [SafeOpsOwnedInputNative+RECT]::new()
    if (-not [SafeOpsOwnedInputNative]::GetWindowRect($OwnerWindow, [ref]$ownerRect)) {
        throw "Could not read owner Explorer window bounds for Ctrl+Z dialog centering."
    }

    $dialogRect = $Dialog.Current.BoundingRectangle
    if ($dialogRect.IsEmpty) {
        throw "Could not read Ctrl+Z dialog bounds for centering proof."
    }

    $ownerCenterX = $ownerRect.Left + (($ownerRect.Right - $ownerRect.Left) / 2)
    $ownerCenterY = $ownerRect.Top + (($ownerRect.Bottom - $ownerRect.Top) / 2)
    $dialogCenterX = $dialogRect.Left + ($dialogRect.Width / 2)
    $dialogCenterY = $dialogRect.Top + ($dialogRect.Height / 2)
    $deltaX = [Math]::Abs($ownerCenterX - $dialogCenterX)
    $deltaY = [Math]::Abs($ownerCenterY - $dialogCenterY)
    if ($deltaX -gt 80 -or $deltaY -gt 80) {
        throw "Safe File Undo Ctrl+Z dialog is not centered over the active Explorer window. Delta: ${deltaX}x${deltaY}; dialog='$dialogRect'; owner=$($ownerRect.Left),$($ownerRect.Top),$($ownerRect.Right),$($ownerRect.Bottom)."
    }
}

function Save-ElementScreenshot {
    param(
        [System.Windows.Automation.AutomationElement]$Element,
        [string]$Path
    )

    $lastError = $null
    for ($attempt = 1; $attempt -le 10; $attempt++) {
        $rect = $Element.Current.BoundingRectangle
        if ($rect.IsEmpty -or $rect.Width -le 0 -or $rect.Height -le 0) {
            $lastError = "empty rectangle: $($Element.Current.Name)"
            Start-Sleep -Milliseconds 150
            continue
        }

        $screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
        $left = [int][Math]::Max($screen.Left, [Math]::Floor($rect.Left))
        $top = [int][Math]::Max($screen.Top, [Math]::Floor($rect.Top))
        $right = [int][Math]::Min($screen.Right, [Math]::Ceiling($rect.Right))
        $bottom = [int][Math]::Min($screen.Bottom, [Math]::Ceiling($rect.Bottom))
        $width = $right - $left
        $height = $bottom - $top
        if ($width -le 0 -or $height -le 0 -or $width -gt 1200 -or $height -gt 900) {
            $lastError = "invalid rectangle '$rect' clamped to ${left},${top},${right},${bottom}"
            Start-Sleep -Milliseconds 150
            continue
        }

        $bitmap = $null
        $graphics = $null
        try {
            Start-Sleep -Milliseconds 150
            $bitmap = [System.Drawing.Bitmap]::new($width, $height)
            $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
            $graphics.CopyFromScreen($left, $top, 0, 0, [System.Drawing.Size]::new($width, $height))
            $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)

            if (Test-ScreenshotHasDialogContent -Path $Path) {
                return
            }

            $lastError = "captured dialog before prompt content rendered"
            Start-Sleep -Milliseconds 250
        }
        catch {
            $lastError = $_.Exception.Message
            Start-Sleep -Milliseconds 150
        }
        finally {
            if ($graphics -ne $null) {
                $graphics.Dispose()
            }

            if ($bitmap -ne $null) {
                $bitmap.Dispose()
            }
        }
    }

    throw "Screenshot capture failed for '$($Element.Current.Name)' after retries: $lastError"
}

function Test-ScreenshotHasDialogContent {
    param([string]$Path)

    $bitmap = $null
    try {
        $bitmap = [System.Drawing.Bitmap]::FromFile($Path)
        $darkPixels = 0
        $samples = 0
        for ($y = 0; $y -lt $bitmap.Height; $y += 2) {
            for ($x = 0; $x -lt $bitmap.Width; $x += 2) {
                $pixel = $bitmap.GetPixel($x, $y)
                if ($pixel.R -lt 120 -and $pixel.G -lt 120 -and $pixel.B -lt 120) {
                    $darkPixels++
                }

                $samples++
            }
        }

        return ($samples -gt 0 -and $darkPixels -ge 150)
    }
    catch {
        Write-LiveLog "Screenshot content check failed for '$Path': $($_.Exception.Message)"
        return $false
    }
    finally {
        if ($bitmap -ne $null) {
            $bitmap.Dispose()
        }
    }
}

function Invoke-CtrlZReject {
    param([System.Windows.Automation.AutomationElement]$Dialog)

    $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $buttons = $Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
    foreach ($button in $buttons) {
        if ($button.Current.Name -eq "Reject Safe File Undo Ctrl+Z undo" -or $button.Current.Name -eq "Reject") {
            $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            return
        }
    }

    throw "Safe File Undo Ctrl+Z dialog did not contain a Reject button."
}

function Invoke-CtrlZApprove {
    param([System.Windows.Automation.AutomationElement]$Dialog)

    $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $buttons = $Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
    foreach ($button in $buttons) {
        if ($button.Current.Name -eq "Approve Safe File Undo Ctrl+Z undo" -or $button.Current.Name -eq "Approve") {
            $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            return
        }
    }

    throw "Safe File Undo Ctrl+Z dialog did not contain an Approve button."
}

function Assert-CtrlZRejectProof {
    param(
        [string]$Context,
        [string]$FocusFolder,
        [string]$ExpectedExistingPath,
        [string]$ExpectedAbsentPath = "",
        [string]$ExpectedTitle,
        [string]$ExpectedAction,
        [string]$ExpectedItem,
        [string]$ForbiddenFullPath,
        [string]$ScreenshotName,
        [double]$MaxPromptSeconds = 5.0
    )

    Write-LiveLog "Proving Explorer Ctrl+Z prompt after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    if (-not (Test-Path -LiteralPath $ExpectedExistingPath)) {
        throw "Ctrl+Z precondition failed for $Context before pressing Ctrl+Z: expected path to exist: $ExpectedExistingPath"
    }

    if (-not [string]::IsNullOrWhiteSpace($ExpectedAbsentPath) -and (Test-Path -LiteralPath $ExpectedAbsentPath)) {
        throw "Ctrl+Z precondition failed for $Context before pressing Ctrl+Z: expected path to be absent: $ExpectedAbsentPath"
    }

    $promptStart = Get-Date
    $foregroundBeforeCtrlZ = [SafeOpsOwnedInputNative]::GetForegroundWindow()
    Write-LiveLog "Sending Ctrl+Z for $Context with foreground window '$((Get-WindowText -Window $foregroundBeforeCtrlZ))'."
    [SafeOpsOwnedInputNative]::SendCtrlZ()
    $ctrlZDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z" -TimeoutSeconds ([Math]::Max(10, [Math]::Ceiling($MaxPromptSeconds)))
    $promptLatency = ((Get-Date) - $promptStart).TotalSeconds
    if ($ctrlZDialog -eq $null) {
        throw "Explorer Ctrl+Z did not show the Safe File Undo Ctrl+Z dialog after $Context."
    }

    Assert-CtrlZPromptLatency -Context $Context -PromptStart $promptStart -ObservedLatency $promptLatency -MaxPromptSeconds $MaxPromptSeconds

    if (-not (Test-Path -LiteralPath $ExpectedExistingPath)) {
        throw "Explorer native Ctrl+Z mutated files before Safe File Undo approval for $Context. Missing expected path: $ExpectedExistingPath"
    }

    if (-not [string]::IsNullOrWhiteSpace($ExpectedAbsentPath) -and (Test-Path -LiteralPath $ExpectedAbsentPath)) {
        throw "Explorer native Ctrl+Z mutated files before Safe File Undo approval for $Context. Unexpected path appeared: $ExpectedAbsentPath"
    }

    $ctrlZScreenshotPath = Join-Path $testRoot $ScreenshotName
    Save-ElementScreenshot -Element $ctrlZDialog -Path $ctrlZScreenshotPath
    Write-LiveLog "Captured Ctrl+Z prompt screenshot: $ctrlZScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $ctrlZDialog `
        -ExpectedTitle $ExpectedTitle `
        -ExpectedAction $ExpectedAction `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ForbiddenFullPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZReject -Dialog $ctrlZDialog
    Start-Sleep -Milliseconds 500

    if (-not (Test-Path -LiteralPath $ExpectedExistingPath)) {
        throw "Reject changed files after Safe File Undo Ctrl+Z prompt for $Context. Missing expected path: $ExpectedExistingPath"
    }

    if (-not [string]::IsNullOrWhiteSpace($ExpectedAbsentPath) -and (Test-Path -LiteralPath $ExpectedAbsentPath)) {
        throw "Reject changed files after Safe File Undo Ctrl+Z prompt for $Context. Unexpected path appeared: $ExpectedAbsentPath"
    }
}

function Assert-CtrlZRejectProofMulti {
    param(
        [string]$Context,
        [string]$FocusFolder,
        [string[]]$ExpectedExistingPaths = @(),
        [string[]]$ExpectedAbsentPaths = @(),
        [string]$ExpectedTitle,
        [string]$ExpectedAction,
        [string]$ExpectedItem,
        [string]$ForbiddenFullPath,
        [string]$ScreenshotName,
        [double]$MaxPromptSeconds = 5.0
    )

    Write-LiveLog "Proving Explorer Ctrl+Z prompt after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    foreach ($path in $ExpectedExistingPaths) {
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Ctrl+Z precondition failed for $Context before pressing Ctrl+Z: expected path to exist: $path"
        }
    }

    foreach ($path in $ExpectedAbsentPaths) {
        if (Test-Path -LiteralPath $path) {
            throw "Ctrl+Z precondition failed for $Context before pressing Ctrl+Z: expected path to be absent: $path"
        }
    }

    $promptStart = Get-Date
    $foregroundBeforeCtrlZ = [SafeOpsOwnedInputNative]::GetForegroundWindow()
    Write-LiveLog "Sending Ctrl+Z for $Context with foreground window '$((Get-WindowText -Window $foregroundBeforeCtrlZ))'."
    [SafeOpsOwnedInputNative]::SendCtrlZ()
    $ctrlZDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z" -TimeoutSeconds ([Math]::Max(10, [Math]::Ceiling($MaxPromptSeconds)))
    $promptLatency = ((Get-Date) - $promptStart).TotalSeconds
    if ($ctrlZDialog -eq $null) {
        throw "Explorer Ctrl+Z did not show the Safe File Undo Ctrl+Z dialog after $Context."
    }

    Assert-CtrlZPromptLatency -Context $Context -PromptStart $promptStart -ObservedLatency $promptLatency -MaxPromptSeconds $MaxPromptSeconds

    foreach ($path in $ExpectedExistingPaths) {
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Explorer native Ctrl+Z mutated files before Safe File Undo approval for $Context. Missing expected path: $path"
        }
    }

    foreach ($path in $ExpectedAbsentPaths) {
        if (Test-Path -LiteralPath $path) {
            throw "Explorer native Ctrl+Z mutated files before Safe File Undo approval for $Context. Unexpected path appeared: $path"
        }
    }

    $ctrlZScreenshotPath = Join-Path $testRoot $ScreenshotName
    Save-ElementScreenshot -Element $ctrlZDialog -Path $ctrlZScreenshotPath
    Write-LiveLog "Captured Ctrl+Z prompt screenshot: $ctrlZScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $ctrlZDialog `
        -ExpectedTitle $ExpectedTitle `
        -ExpectedAction $ExpectedAction `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ForbiddenFullPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZReject -Dialog $ctrlZDialog
    Start-Sleep -Milliseconds 500

    foreach ($path in $ExpectedExistingPaths) {
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Reject changed files after Safe File Undo Ctrl+Z prompt for $Context. Missing expected path: $path"
        }
    }

    foreach ($path in $ExpectedAbsentPaths) {
        if (Test-Path -LiteralPath $path) {
            throw "Reject changed files after Safe File Undo Ctrl+Z prompt for $Context. Unexpected path appeared: $path"
        }
    }
}

function Assert-CtrlZApproveProof {
    param(
        [string]$Context,
        [string]$FocusFolder,
        [string]$ExpectedExistingPath,
        [string]$ExpectedSourcePath,
        [string]$ExpectedTitle,
        [string]$ExpectedAction,
        [string]$ExpectedItem,
        [string]$ForbiddenFullPath,
        [string]$ScreenshotName
    )

    Write-LiveLog "Proving Explorer Ctrl+Z Approve after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    if (-not (Test-Path -LiteralPath $ExpectedExistingPath)) {
        throw "Ctrl+Z approve precondition failed for ${Context}: expected copied path to exist: $ExpectedExistingPath"
    }

    if (-not (Test-Path -LiteralPath $ExpectedSourcePath)) {
        throw "Ctrl+Z approve precondition failed for ${Context}: expected source path to exist: $ExpectedSourcePath"
    }

    [SafeOpsOwnedInputNative]::SendCtrlZ()
    $ctrlZDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z"
    if ($ctrlZDialog -eq $null) {
        throw "Explorer Ctrl+Z did not show the Safe File Undo Ctrl+Z dialog for Approve after $Context."
    }

    if (-not (Test-Path -LiteralPath $ExpectedExistingPath) -or -not (Test-Path -LiteralPath $ExpectedSourcePath)) {
        throw "Explorer native Ctrl+Z mutated files before Safe File Undo approval for $Context."
    }

    $ctrlZScreenshotPath = Join-Path $testRoot $ScreenshotName
    Save-ElementScreenshot -Element $ctrlZDialog -Path $ctrlZScreenshotPath
    Write-LiveLog "Captured Ctrl+Z approve prompt screenshot: $ctrlZScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $ctrlZDialog `
        -ExpectedTitle $ExpectedTitle `
        -ExpectedAction $ExpectedAction `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ForbiddenFullPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZApprove -Dialog $ctrlZDialog

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $ExpectedExistingPath)) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $ExpectedExistingPath) {
        throw "Approve did not run the exact Safe File Undo undo for $Context. Copied path still exists: $ExpectedExistingPath"
    }

    if (-not (Test-Path -LiteralPath $ExpectedSourcePath)) {
        throw "Approve removed the source path for $Context. Source must remain: $ExpectedSourcePath"
    }
}

function Assert-CtrlZApproveProofMultiCopy {
    param(
        [string]$Context,
        [string]$FocusFolder,
        [string[]]$ExpectedCopiedPaths,
        [string[]]$ExpectedPreservedPaths,
        [string]$ExpectedTitle,
        [string]$ExpectedAction,
        [string]$ExpectedItem,
        [string]$ForbiddenFullPath,
        [string]$ScreenshotName,
        [double]$MaxPromptSeconds = 5.0
    )

    Write-LiveLog "Proving Explorer Ctrl+Z Approve after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    foreach ($path in $ExpectedCopiedPaths) {
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Ctrl+Z approve precondition failed for ${Context}: expected copied path to exist: $path"
        }
    }

    foreach ($path in $ExpectedPreservedPaths) {
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Ctrl+Z approve precondition failed for ${Context}: expected preserved path to exist: $path"
        }
    }

    $promptStart = Get-Date
    $foregroundBeforeCtrlZ = [SafeOpsOwnedInputNative]::GetForegroundWindow()
    Write-LiveLog "Sending Ctrl+Z for $Context with foreground window '$((Get-WindowText -Window $foregroundBeforeCtrlZ))'."
    [SafeOpsOwnedInputNative]::SendCtrlZ()
    $ctrlZDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z" -TimeoutSeconds ([Math]::Max(10, [Math]::Ceiling($MaxPromptSeconds)))
    $promptLatency = ((Get-Date) - $promptStart).TotalSeconds
    if ($ctrlZDialog -eq $null) {
        throw "Explorer Ctrl+Z did not show the Safe File Undo Ctrl+Z dialog for Approve after $Context."
    }

    Assert-CtrlZPromptLatency -Context $Context -PromptStart $promptStart -ObservedLatency $promptLatency -MaxPromptSeconds $MaxPromptSeconds -PromptKind "approve prompt"
    foreach ($path in @($ExpectedCopiedPaths + $ExpectedPreservedPaths)) {
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Explorer native Ctrl+Z mutated files before Safe File Undo approval for $Context. Missing path: $path"
        }
    }

    $ctrlZScreenshotPath = Join-Path $testRoot $ScreenshotName
    Save-ElementScreenshot -Element $ctrlZDialog -Path $ctrlZScreenshotPath
    Write-LiveLog "Captured Ctrl+Z approve prompt screenshot: $ctrlZScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $ctrlZDialog `
        -ExpectedTitle $ExpectedTitle `
        -ExpectedAction $ExpectedAction `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ForbiddenFullPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZApprove -Dialog $ctrlZDialog

    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline -and (@($ExpectedCopiedPaths | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    $remainingCopies = @($ExpectedCopiedPaths | Where-Object { Test-Path -LiteralPath $_ })
    $missingPreserved = @($ExpectedPreservedPaths | Where-Object { -not (Test-Path -LiteralPath $_) })
    if ($remainingCopies.Count -gt 0 -or $missingPreserved.Count -gt 0) {
        throw "Approve did not run the exact Safe File Undo multi-copy undo for $Context. Remaining copies: $($remainingCopies -join ', ') Missing preserved paths: $($missingPreserved -join ', ')"
    }
}

function Assert-CtrlZApproveProofMultiMove {
    param(
        [string]$Context,
        [string]$FocusFolder,
        [string[]]$ExpectedDestinationPaths,
        [string[]]$ExpectedSourcePaths,
        [string]$ExpectedTitle,
        [string]$ExpectedAction,
        [string]$ExpectedItem,
        [string]$ForbiddenFullPath,
        [string]$ScreenshotName,
        [double]$MaxPromptSeconds = 5.0
    )

    Write-LiveLog "Proving Explorer Ctrl+Z Approve after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    foreach ($path in $ExpectedDestinationPaths) {
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Ctrl+Z approve precondition failed for ${Context}: expected destination path to exist: $path"
        }
    }

    foreach ($path in $ExpectedSourcePaths) {
        if (Test-Path -LiteralPath $path) {
            throw "Ctrl+Z approve precondition failed for ${Context}: expected source path to be absent before undo: $path"
        }
    }

    $promptStart = Get-Date
    $foregroundBeforeCtrlZ = [SafeOpsOwnedInputNative]::GetForegroundWindow()
    Write-LiveLog "Sending Ctrl+Z for $Context with foreground window '$((Get-WindowText -Window $foregroundBeforeCtrlZ))'."
    [SafeOpsOwnedInputNative]::SendCtrlZ()
    $ctrlZDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z" -TimeoutSeconds ([Math]::Max(10, [Math]::Ceiling($MaxPromptSeconds)))
    $promptLatency = ((Get-Date) - $promptStart).TotalSeconds
    if ($ctrlZDialog -eq $null) {
        throw "Explorer Ctrl+Z did not show the Safe File Undo Ctrl+Z dialog for Approve after $Context."
    }

    Assert-CtrlZPromptLatency -Context $Context -PromptStart $promptStart -ObservedLatency $promptLatency -MaxPromptSeconds $MaxPromptSeconds -PromptKind "approve prompt"
    $ctrlZScreenshotPath = Join-Path $testRoot $ScreenshotName
    Save-ElementScreenshot -Element $ctrlZDialog -Path $ctrlZScreenshotPath
    Write-LiveLog "Captured Ctrl+Z approve prompt screenshot: $ctrlZScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $ctrlZDialog `
        -ExpectedTitle $ExpectedTitle `
        -ExpectedAction $ExpectedAction `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ForbiddenFullPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZApprove -Dialog $ctrlZDialog

    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline -and (@($ExpectedSourcePaths | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    if (@($ExpectedSourcePaths | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0 -or
        @($ExpectedDestinationPaths | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
        $missingSources = @($ExpectedSourcePaths | Where-Object { -not (Test-Path -LiteralPath $_) })
        $remainingDestinations = @($ExpectedDestinationPaths | Where-Object { Test-Path -LiteralPath $_ })
        throw "Approve did not run the exact Safe File Undo multi-move undo for $Context. Missing sources: $($missingSources -join ', ') Remaining destinations: $($remainingDestinations -join ', ')"
    }
}

function Assert-CtrlShiftZRedoProofMultiMove {
    param(
        [string]$Context,
        [string]$FocusFolder,
        [string[]]$ExpectedDestinationPaths,
        [string[]]$ExpectedSourcePaths,
        [string]$ExpectedTitle,
        [string]$ExpectedAction,
        [string]$ExpectedItem,
        [string]$ForbiddenFullPath,
        [string]$ScreenshotName,
        [double]$MaxPromptSeconds = 5.0
    )

    Write-LiveLog "Proving Explorer Ctrl+Shift+Z Approve after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    foreach ($path in $ExpectedDestinationPaths) {
        if (Test-Path -LiteralPath $path) {
            throw "Ctrl+Shift+Z approve precondition failed for ${Context}: expected destination path to be absent before redo: $path"
        }
    }

    foreach ($path in $ExpectedSourcePaths) {
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Ctrl+Shift+Z approve precondition failed for ${Context}: expected source path to exist before redo: $path"
        }
    }

    $promptStart = Get-Date
    $foregroundBeforeCtrlShiftZ = [SafeOpsOwnedInputNative]::GetForegroundWindow()
    Write-LiveLog "Sending Ctrl+Shift+Z for $Context with foreground window '$((Get-WindowText -Window $foregroundBeforeCtrlShiftZ))'."
    [SafeOpsOwnedInputNative]::SendCtrlShiftZ()
    $redoDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z" -TimeoutSeconds ([Math]::Max(10, [Math]::Ceiling($MaxPromptSeconds)))
    $promptLatency = ((Get-Date) - $promptStart).TotalSeconds
    if ($redoDialog -eq $null) {
        throw "Explorer Ctrl+Shift+Z did not show the Safe File Undo redo dialog for Approve after $Context."
    }

    foreach ($path in $ExpectedDestinationPaths) {
        if (Test-Path -LiteralPath $path) {
            throw "Explorer native Ctrl+Shift+Z mutated destination before Safe File Undo approval for ${Context}: $path"
        }
    }

    foreach ($path in $ExpectedSourcePaths) {
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Explorer native Ctrl+Shift+Z removed source before Safe File Undo approval for ${Context}: $path"
        }
    }

    Assert-CtrlZPromptLatency -Context $Context -PromptStart $promptStart -ObservedLatency $promptLatency -MaxPromptSeconds $MaxPromptSeconds -PromptKind "redo approve prompt"
    $redoScreenshotPath = Join-Path $testRoot $ScreenshotName
    Save-ElementScreenshot -Element $redoDialog -Path $redoScreenshotPath
    Write-LiveLog "Captured Ctrl+Shift+Z approve prompt screenshot: $redoScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $redoDialog `
        -ExpectedTitle $ExpectedTitle `
        -ExpectedAction $ExpectedAction `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ForbiddenFullPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZApprove -Dialog $redoDialog

    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline -and (@($ExpectedDestinationPaths | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    if (@($ExpectedDestinationPaths | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0 -or
        @($ExpectedSourcePaths | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
        $missingDestinations = @($ExpectedDestinationPaths | Where-Object { -not (Test-Path -LiteralPath $_) })
        $remainingSources = @($ExpectedSourcePaths | Where-Object { Test-Path -LiteralPath $_ })
        throw "Approve did not run the exact Safe File Undo multi-move redo for $Context. Missing destinations: $($missingDestinations -join ', ') Remaining sources: $($remainingSources -join ', ')"
    }
}

function Assert-CtrlShiftZRedoProof {
    param(
        [string]$Context,
        [string]$FocusFolder,
        [string]$ExpectedRestoredPath,
        [string]$ExpectedSourcePath,
        [string]$ExpectedTitle,
        [string]$ExpectedAction,
        [string]$ExpectedItem,
        [string]$ForbiddenFullPath,
        [string]$RejectScreenshotName,
        [string]$ApproveScreenshotName
    )

    Write-LiveLog "Proving Explorer Ctrl+Shift+Z Reject after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    if (Test-Path -LiteralPath $ExpectedRestoredPath) {
        throw "Ctrl+Shift+Z redo precondition failed for ${Context}: expected redo target to be absent: $ExpectedRestoredPath"
    }

    if (-not (Test-Path -LiteralPath $ExpectedSourcePath)) {
        throw "Ctrl+Shift+Z redo precondition failed for ${Context}: expected source path to exist: $ExpectedSourcePath"
    }

    [SafeOpsOwnedInputNative]::SendCtrlShiftZ()
    $redoDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z"
    if ($redoDialog -eq $null) {
        throw "Explorer Ctrl+Shift+Z did not show the Safe File Undo redo dialog after $Context."
    }

    if (Test-Path -LiteralPath $ExpectedRestoredPath) {
        throw "Explorer native Ctrl+Shift+Z mutated files before Safe File Undo approval for $Context."
    }

    $rejectScreenshotPath = Join-Path $testRoot $RejectScreenshotName
    Save-ElementScreenshot -Element $redoDialog -Path $rejectScreenshotPath
    Write-LiveLog "Captured Ctrl+Shift+Z reject prompt screenshot: $rejectScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $redoDialog `
        -ExpectedTitle $ExpectedTitle `
        -ExpectedAction $ExpectedAction `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ForbiddenFullPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZReject -Dialog $redoDialog
    Start-Sleep -Milliseconds 500
    if (Test-Path -LiteralPath $ExpectedRestoredPath) {
        throw "Reject changed files after Safe File Undo Ctrl+Shift+Z prompt for $Context."
    }

    Write-LiveLog "Proving Explorer Ctrl+Shift+Z Approve after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    [SafeOpsOwnedInputNative]::SendCtrlShiftZ()
    $redoDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z"
    if ($redoDialog -eq $null) {
        throw "Explorer Ctrl+Shift+Z did not show the Safe File Undo redo dialog for Approve after $Context."
    }

    if (Test-Path -LiteralPath $ExpectedRestoredPath) {
        throw "Explorer native Ctrl+Shift+Z mutated files before Safe File Undo redo approval for $Context."
    }

    $approveScreenshotPath = Join-Path $testRoot $ApproveScreenshotName
    Save-ElementScreenshot -Element $redoDialog -Path $approveScreenshotPath
    Write-LiveLog "Captured Ctrl+Shift+Z approve prompt screenshot: $approveScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $redoDialog `
        -ExpectedTitle $ExpectedTitle `
        -ExpectedAction $ExpectedAction `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ForbiddenFullPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZApprove -Dialog $redoDialog

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $ExpectedRestoredPath)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $ExpectedRestoredPath)) {
        throw "Approve did not run the exact Safe File Undo redo for $Context. Redone path is missing: $ExpectedRestoredPath"
    }

    if (-not (Test-Path -LiteralPath $ExpectedSourcePath)) {
        throw "Redo removed the source path for $Context. Source must remain: $ExpectedSourcePath"
    }
}

function Assert-CtrlZApproveCreateProof {
    param(
        [string]$Context,
        [string]$FocusFolder,
        [string]$ExpectedCreatedPath,
        [string]$ExpectedItem,
        [string]$ScreenshotName
    )

    Write-LiveLog "Proving Explorer Ctrl+Z Approve after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    if (-not (Test-Path -LiteralPath $ExpectedCreatedPath)) {
        throw "Ctrl+Z create approve precondition failed for ${Context}: expected created path to exist: $ExpectedCreatedPath"
    }

    [SafeOpsOwnedInputNative]::SendCtrlZ()
    $ctrlZDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z"
    if ($ctrlZDialog -eq $null) {
        throw "Explorer Ctrl+Z did not show the Safe File Undo Ctrl+Z dialog for create Approve after $Context."
    }

    if (-not (Test-Path -LiteralPath $ExpectedCreatedPath)) {
        throw "Explorer native Ctrl+Z mutated created item before Safe File Undo approval for $Context."
    }

    $ctrlZScreenshotPath = Join-Path $testRoot $ScreenshotName
    Save-ElementScreenshot -Element $ctrlZDialog -Path $ctrlZScreenshotPath
    Write-LiveLog "Captured Ctrl+Z create approve prompt screenshot: $ctrlZScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $ctrlZDialog `
        -ExpectedTitle "Undo create?" `
        -ExpectedAction "Remove created item" `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ExpectedCreatedPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZApprove -Dialog $ctrlZDialog

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $ExpectedCreatedPath)) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $ExpectedCreatedPath) {
        throw "Approve did not run the exact Safe File Undo create undo for $Context. Created path still exists: $ExpectedCreatedPath"
    }
}

function Assert-CtrlShiftZRedoCreateProof {
    param(
        [string]$Context,
        [string]$FocusFolder,
        [string]$ExpectedCreatedPath,
        [string]$ExpectedItem,
        [string]$RejectScreenshotName,
        [string]$ApproveScreenshotName
    )

    Write-LiveLog "Proving Explorer Ctrl+Shift+Z Reject after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    if (Test-Path -LiteralPath $ExpectedCreatedPath) {
        throw "Ctrl+Shift+Z create redo precondition failed for ${Context}: expected created path to be absent: $ExpectedCreatedPath"
    }

    [SafeOpsOwnedInputNative]::SendCtrlShiftZ()
    $redoDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z"
    if ($redoDialog -eq $null) {
        throw "Explorer Ctrl+Shift+Z did not show the Safe File Undo create redo dialog after $Context."
    }

    $rejectScreenshotPath = Join-Path $testRoot $RejectScreenshotName
    Save-ElementScreenshot -Element $redoDialog -Path $rejectScreenshotPath
    Write-LiveLog "Captured Ctrl+Shift+Z create reject prompt screenshot: $rejectScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $redoDialog `
        -ExpectedTitle "Redo create?" `
        -ExpectedAction "Create again" `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ExpectedCreatedPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZReject -Dialog $redoDialog
    Start-Sleep -Milliseconds 500
    if (Test-Path -LiteralPath $ExpectedCreatedPath) {
        throw "Reject changed files after Safe File Undo Ctrl+Shift+Z create prompt for $Context."
    }

    Write-LiveLog "Proving Explorer Ctrl+Shift+Z Approve after $Context."
    $ownerWindow = Focus-ExplorerFolder -Folder $FocusFolder
    [SafeOpsOwnedInputNative]::SendCtrlShiftZ()
    $redoDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z"
    if ($redoDialog -eq $null) {
        throw "Explorer Ctrl+Shift+Z did not show the Safe File Undo create redo dialog for Approve after $Context."
    }

    $approveScreenshotPath = Join-Path $testRoot $ApproveScreenshotName
    Save-ElementScreenshot -Element $redoDialog -Path $approveScreenshotPath
    Write-LiveLog "Captured Ctrl+Shift+Z create approve prompt screenshot: $approveScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $redoDialog `
        -ExpectedTitle "Redo create?" `
        -ExpectedAction "Create again" `
        -ExpectedItem $ExpectedItem `
        -ForbiddenFullPath $ExpectedCreatedPath `
        -ExpectedOwnerWindow $ownerWindow

    Invoke-CtrlZApprove -Dialog $redoDialog

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $ExpectedCreatedPath)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $ExpectedCreatedPath)) {
        throw "Approve did not run the exact Safe File Undo create redo for $Context. Created path is missing: $ExpectedCreatedPath"
    }
}

function Click-ElementCenter {
    param(
        [System.Windows.Automation.AutomationElement]$Element,
        [switch]$RightClick
    )

    $rect = $Element.Current.BoundingRectangle
    if ($rect.IsEmpty) {
        throw "Automation element has an empty bounding rectangle: $($Element.Current.Name)"
    }

    $x = [int]($rect.Left + ($rect.Width / 2))
    $y = [int]($rect.Top + ($rect.Height / 2))
    if ($RightClick) {
        [SafeOpsOwnedInputNative]::RightClick($x, $y)
    }
    else {
        [SafeOpsOwnedInputNative]::LeftClick($x, $y)
    }
}

function Test-PointResolvesToCommandButton {
    param(
        [int]$X,
        [int]$Y,
        [string]$CommandName
    )

    $element = [System.Windows.Automation.AutomationElement]::FromPoint([System.Windows.Point]::new($X, $Y))
    for ($depth = 0; $element -ne $null -and $depth -lt 6; $depth++) {
        if ($element.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button -or
            $element.Current.ControlType -eq [System.Windows.Automation.ControlType]::SplitButton -or
            $element.Current.ControlType -eq [System.Windows.Automation.ControlType]::MenuItem) {
            $normalized = ($element.Current.Name -replace '&', '').Trim()
            if ($normalized -eq $CommandName) {
                return $true
            }

            if ($CommandName -eq "Delete" -and
                ($normalized.StartsWith("Delete", [System.StringComparison]::OrdinalIgnoreCase) -or
                    $normalized.IndexOf("Delete", [System.StringComparison]::OrdinalIgnoreCase) -ge 0)) {
                return $true
            }
        }

        $element = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($element)
    }

    return $false
}

function Click-ExplorerCommandButtonElement {
    param(
        [System.Windows.Automation.AutomationElement]$Button,
        [string]$CommandName
    )

    $rect = $Button.Current.BoundingRectangle
    if ($rect.IsEmpty -or $rect.Width -le 0 -or $rect.Height -le 0) {
        return $false
    }

    $points = @(
        @([int]($rect.Left + ($rect.Width / 2)), [int]($rect.Top + ($rect.Height / 2))),
        @([int]($rect.Left + [Math]::Min(24, [Math]::Max(4, $rect.Width / 2))), [int]($rect.Top + ($rect.Height / 2))),
        @([int]($rect.Right - [Math]::Min(24, [Math]::Max(4, $rect.Width / 2))), [int]($rect.Top + ($rect.Height / 2)))
    )

    foreach ($point in $points) {
        $x = $point[0]
        $y = $point[1]
        if (Test-PointResolvesToCommandButton -X $x -Y $y -CommandName $CommandName) {
            Write-LiveLog "Clicking Explorer command '$CommandName' at $x,$y rect='$rect'"
            [SafeOpsOwnedInputNative]::LeftClick($x, $y)
            return $true
        }
    }

    Write-LiveLog "Rejected Explorer command '$CommandName' click because points did not resolve to the button rect='$rect'"
    return $false
}

function Click-ElementFilenameLabel {
    param([System.Windows.Automation.AutomationElement]$Element)

    $target = Get-FilenameLabelElement -Element $Element
    $rect = $target.Current.BoundingRectangle
    if ($rect.IsEmpty) {
        throw "Cannot click an element with an empty rectangle."
    }

    $x = [int]($rect.Left + [Math]::Min([Math]::Max(8, $rect.Width / 2), 80))
    $y = [int]($rect.Top + ($rect.Height / 2))
    [SafeOpsOwnedInputNative]::LeftClick($x, $y)
}

function Get-FilenameLabelElement {
    param([System.Windows.Automation.AutomationElement]$Element)

    $itemName = $Element.Current.Name
    $names = @($itemName)
    $stem = [System.IO.Path]::GetFileNameWithoutExtension($itemName)
    if (-not [string]::IsNullOrWhiteSpace($stem) -and $stem -ne $itemName) {
        $names += $stem
    }

    $best = $null
    foreach ($name in $names) {
        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name)
        $matches = $Element.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
        foreach ($match in $matches) {
            if ($match.Current.IsOffscreen) {
                continue
            }

            $type = $match.Current.ControlType
            if ($type -ne [System.Windows.Automation.ControlType]::Text -and
                $type -ne [System.Windows.Automation.ControlType]::Edit) {
                continue
            }

            $rect = $match.Current.BoundingRectangle
            if ($rect.IsEmpty -or $rect.Width -le 0 -or $rect.Height -le 0) {
                continue
            }

            if ($best -eq $null -or $rect.Width -lt $best.Current.BoundingRectangle.Width) {
                $best = $match
            }
        }
    }

    if ($best -ne $null) {
        return $best
    }

    return $Element
}

function Drag-ElementCenterToElementCenter {
    param(
        [System.Windows.Automation.AutomationElement]$Source,
        [System.Windows.Automation.AutomationElement]$Destination
    )

    $sourceRect = $Source.Current.BoundingRectangle
    $destinationRect = $Destination.Current.BoundingRectangle
    if ($sourceRect.IsEmpty -or $destinationRect.IsEmpty) {
        throw "Cannot drag with an empty source or destination rectangle."
    }

    $startX = [int]($sourceRect.Left + ($sourceRect.Width / 2))
    $startY = [int]($sourceRect.Top + ($sourceRect.Height / 2))
    $endX = [int]($destinationRect.Left + ($destinationRect.Width / 2))
    $endY = [int]($destinationRect.Top + ($destinationRect.Height / 2))

    [SafeOpsOwnedInputNative]::LeftDown($startX, $startY)
    Start-Sleep -Milliseconds 250
    for ($i = 1; $i -le 8; $i++) {
        $x = [int]($startX + (($endX - $startX) * $i / 8))
        $y = [int]($startY + (($endY - $startY) * $i / 8))
        [SafeOpsOwnedInputNative]::MoveMouse($x, $y)
        Start-Sleep -Milliseconds 80
    }

    [SafeOpsOwnedInputNative]::LeftUp($endX, $endY)
}

function Find-DescendantByName {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$Name
    )

    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty,
        $Name)
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Wait-ForMenuItem {
    param(
        [string]$Name,
        [System.Windows.Automation.AutomationElement]$ExcludedRoot = $null,
        [int]$TimeoutSeconds = 10
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        $itemCondition = [System.Windows.Automation.OrCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::MenuItem),
            [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button))
        try {
            $items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition)
        }
        catch {
            Write-LiveLog "Waiting for Explorer menu item '$Name' skipped transient automation failure: $($_.Exception.Message)"
            Start-Sleep -Milliseconds 250
            continue
        }

        foreach ($item in $items) {
            $normalized = ($item.Current.Name -replace '&', '').Trim()
            if ($normalized -eq $Name -and -not (Test-IsAutomationDescendant -Element $item -Root $ExcludedRoot)) {
                return $item
            }
        }

        Start-Sleep -Milliseconds 250
    }

    return $null
}

function Test-IsAutomationDescendant {
    param(
        [System.Windows.Automation.AutomationElement]$Element,
        [System.Windows.Automation.AutomationElement]$Root
    )

    if ($Element -eq $null -or $Root -eq $null) {
        return $false
    }

    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $current = $Element
    for ($depth = 0; $current -ne $null -and $depth -lt 24; $depth++) {
        if ([System.Windows.Automation.Automation]::Compare($current, $Root)) {
            return $true
        }

        try {
            $current = $walker.GetParent($current)
        }
        catch {
            return $false
        }
    }

    return $false
}

function Invoke-ExplorerContextMenuCommand {
    param(
        [IntPtr]$ExplorerWindow,
        [string]$CommandName,
        [string]$ItemName
    )

    $windowElement = [System.Windows.Automation.AutomationElement]::FromHandle($ExplorerWindow)
    if ($windowElement -eq $null) {
        throw "Could not read Explorer automation window $ExplorerWindow"
    }

    if ([string]::IsNullOrWhiteSpace($ItemName)) {
        $target = $windowElement
    }
    else {
        $target = Find-DescendantByName -Root $windowElement -Name $ItemName
        if ($target -eq $null) {
            $nameWithoutExtension = [System.IO.Path]::GetFileNameWithoutExtension($ItemName)
            if (-not [string]::IsNullOrWhiteSpace($nameWithoutExtension) -and $nameWithoutExtension -ne $ItemName) {
                $target = Find-DescendantByName -Root $windowElement -Name $nameWithoutExtension
            }
        }

        if ($target -eq $null) {
            Write-LiveLog "Could not find Explorer item '$ItemName' by name for context menu command $CommandName; opening the selected item's context menu by keyboard."
        }
    }

    if ($target -eq $null) {
        [void][SafeOpsOwnedInputNative]::ForceForegroundWindow($ExplorerWindow)
        Start-Sleep -Milliseconds 250
        [System.Windows.Forms.SendKeys]::SendWait("+{F10}")
    }
    else {
        Click-ElementCenter -Element $target -RightClick
    }

    $menuItem = Wait-ForMenuItem -Name $CommandName -ExcludedRoot $windowElement
    if ($menuItem -eq $null) {
        Write-LiveLog "Could not find Explorer context menu item '$CommandName'; using keyboard context-menu accelerator fallback."
        [System.Windows.Forms.SendKeys]::SendWait((Get-ExplorerContextMenuAccelerator -CommandName $CommandName))
        return
    }

    Write-LiveLog "Clicking Explorer context menu '$CommandName' name='$($menuItem.Current.Name)' type='$($menuItem.Current.ControlType.ProgrammaticName)'"
    Click-ElementCenter -Element $menuItem
}

function Invoke-ExplorerCommandButton {
    param(
        [IntPtr]$ExplorerWindow,
        [string]$CommandName
    )

    $buttonCondition = [System.Windows.Automation.OrCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::SplitButton),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::MenuItem))
    $deadline = (Get-Date).AddSeconds(10)
    $lastVisibleNames = New-Object System.Collections.Generic.List[string]
    while ((Get-Date) -lt $deadline) {
        [void][SafeOpsOwnedInputNative]::ForceForegroundWindow($ExplorerWindow)
        Start-Sleep -Milliseconds 100
        $windowElement = [System.Windows.Automation.AutomationElement]::FromHandle($ExplorerWindow)
        if ($windowElement -eq $null) {
            Write-LiveLog "Waiting for Explorer command button '$CommandName' skipped missing automation root for $ExplorerWindow"
            Start-Sleep -Milliseconds 250
            continue
        }

        try {
            $buttons = $windowElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
        }
        catch {
            Write-LiveLog "Waiting for Explorer command button '$CommandName' skipped transient automation failure: $($_.Exception.Message)"
            Start-Sleep -Milliseconds 250
            continue
        }

        foreach ($button in $buttons) {
            $normalized = ($button.Current.Name -replace '&', '').Trim()
            if (-not $button.Current.IsOffscreen -and -not [string]::IsNullOrWhiteSpace($normalized) -and -not $lastVisibleNames.Contains($normalized)) {
                $lastVisibleNames.Add($normalized)
            }

            $isCommand = $normalized -eq $CommandName
            if (-not $isCommand -and $CommandName -eq "Delete") {
                $isCommand = $normalized.StartsWith("Delete", [System.StringComparison]::OrdinalIgnoreCase) -or
                    $normalized.IndexOf("Delete", [System.StringComparison]::OrdinalIgnoreCase) -ge 0
            }

            if ($isCommand -and -not $button.Current.IsOffscreen) {
                if (Click-ExplorerCommandButtonElement -Button $button -CommandName $CommandName) {
                    return
                }
            }
        }

        Start-Sleep -Milliseconds 250
    }

    throw "Could not find visible Explorer command button '$CommandName'. Visible command names: $($lastVisibleNames -join ' | ')"
}

function Invoke-ExplorerCommandButtonAndVerifyClipboard {
    param(
        [string]$Path,
        [string]$CommandName,
        [string]$ExpectedClipboardPath
    )

    $lastError = $null
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $window = Focus-ExplorerSelection -Path $Path
        Select-ExplorerItemInWindow -ExplorerWindow $window -ItemName (Split-Path -Leaf $Path)
        Invoke-ExplorerCommandButton -ExplorerWindow $window -CommandName $CommandName
        Start-Sleep -Milliseconds 500

        try {
            Assert-ClipboardContainsPath -ExpectedPath $ExpectedClipboardPath -Context "Explorer command-bar $CommandName"
            return
        }
        catch {
            $lastError = $_
            Write-LiveLog "Explorer command-bar $CommandName attempt $attempt did not update clipboard: $($_.Exception.Message)"
            Start-Sleep -Milliseconds 500
        }
    }

    throw $lastError
}

function Invoke-ExplorerCommandDeleteAndVerify {
    param(
        [string]$Path,
        [string]$Context
    )

    $itemName = Split-Path -Leaf $Path
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $window = Focus-ExplorerSelection -Path $Path
        Select-ExplorerItemInWindow -ExplorerWindow $window -ItemName $itemName
        Invoke-ExplorerCommandButton -ExplorerWindow $window -CommandName "Delete"
        Assert-NoAutomaticSafeOpsWindow -Context $Context

        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $Path)) {
            Start-Sleep -Milliseconds 250
        }

        if (-not (Test-Path -LiteralPath $Path)) {
            return
        }

        Write-LiveLog "$Context command-bar Delete attempt $attempt did not remove $Path."
    }

    throw "$Context did not remove $Path"
}

function Invoke-ExplorerCommandRenameAndVerifyStart {
    param(
        [string]$Path,
        [string]$Context
    )

    $itemName = Split-Path -Leaf $Path
    $lastError = $null
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            $window = Focus-ExplorerSelection -Path $Path
            Select-ExplorerItemInWindow -ExplorerWindow $window -ItemName $itemName
            Invoke-ExplorerCommandButton -ExplorerWindow $window -CommandName "Rename"
            Assert-NoAutomaticSafeOpsWindow -Context $Context

            $editElement = Wait-ForFocusedInlineRenameEdit -ExpectedCurrentName $itemName -TimeoutSeconds 4
            if ($editElement -ne $null) {
                Write-LiveLog "$Context opened inline rename edit on attempt $attempt."
                return
            }

            $lastError = "$Context did not open inline rename edit on attempt $attempt."
            Write-LiveLog $lastError
        }
        catch {
            $lastError = $_.Exception.Message
            Write-LiveLog "$Context attempt $attempt failed to start inline rename: $lastError"
        }

        Start-Sleep -Milliseconds 500
    }

    throw $lastError
}

function Assert-ForegroundExplorerWindow {
    param(
        [IntPtr]$Window,
        [string]$Context
    )

    $expectedRoot = Get-ExplorerRootWindow -Window $Window
    $deadline = (Get-Date).AddSeconds(5)
    while ((Get-Date) -lt $deadline) {
        $foreground = [SafeOpsOwnedInputNative]::GetForegroundWindow()
        if ($foreground -eq [IntPtr]::Zero) {
            [void][SafeOpsOwnedInputNative]::ForceForegroundWindow($expectedRoot)
            Start-Sleep -Milliseconds 250
            continue
        }

        $foregroundRoot = Get-ExplorerRootWindow -Window $foreground
        if ($foreground -eq $Window -or
            $foreground -eq $expectedRoot -or
            $foregroundRoot -eq $Window -or
            $foregroundRoot -eq $expectedRoot) {
            return
        }

        [void][SafeOpsOwnedInputNative]::ForceForegroundWindow($expectedRoot)
        Start-Sleep -Milliseconds 250
    }

    $actualForeground = [SafeOpsOwnedInputNative]::GetForegroundWindow()
    $actualRoot = Get-ExplorerRootWindow -Window $actualForeground
    throw "$Context did not make the intended Explorer window foreground. Expected=$Window ExpectedRoot=$expectedRoot Actual=$actualForeground ActualRoot=$actualRoot"
}

function Get-ExplorerFolderPathForWindow {
    param([IntPtr]$Window)

    try {
        $shell = New-Object -ComObject Shell.Application
        foreach ($shellWindow in @($shell.Windows())) {
            try {
                if ([int64]$shellWindow.HWND -eq $Window.ToInt64()) {
                    return [System.IO.Path]::GetFullPath([string]$shellWindow.Document.Folder.Self.Path).TrimEnd('\')
                }
            }
            catch {
            }
        }
    }
    catch {
    }

    return $null
}

function Assert-ExplorerWindowFolder {
    param(
        [IntPtr]$Window,
        [string]$Folder,
        [string]$Context
    )

    $expectedFolder = [System.IO.Path]::GetFullPath($Folder).TrimEnd('\')
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $actualFolder = Get-ExplorerFolderPathForWindow -Window $Window
        if (-not [string]::IsNullOrWhiteSpace($actualFolder) -and
            $actualFolder.Equals($expectedFolder, [System.StringComparison]::OrdinalIgnoreCase)) {
            return
        }

        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)

    throw "$Context focused Explorer window $Window but its folder is '$actualFolder', expected '$expectedFolder'. Open Explorer folders: $(Get-OpenExplorerFolderSummary)"
}

function Focus-ExplorerFilePane {
    param(
        [IntPtr]$Window,
        [string]$Context
    )

    $rect = $null
    $rootWindow = [IntPtr]::Zero
    for ($attempt = 1; $attempt -le 12; $attempt++) {
        $rootWindow = Get-ExplorerRootWindow -Window $Window
        foreach ($candidateWindow in @($rootWindow, $Window)) {
            if ($candidateWindow -eq [IntPtr]::Zero) {
                continue
            }

            $candidateRect = [SafeOpsOwnedInputNative+RECT]::new()
            if ([SafeOpsOwnedInputNative]::GetWindowRect($candidateWindow, [ref]$candidateRect)) {
                $candidateWidth = $candidateRect.Right - $candidateRect.Left
                $candidateHeight = $candidateRect.Bottom - $candidateRect.Top
                if ($candidateWidth -ge 320 -and $candidateHeight -ge 240) {
                    $rect = $candidateRect
                    break
                }
            }
        }

        if ($null -ne $rect) {
            break
        }

        Start-Sleep -Milliseconds 250
    }

    if ($null -eq $rect) {
        throw "$Context could not read Explorer window rectangle."
    }

    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -lt 320 -or $height -lt 240) {
        throw "$Context Explorer window is too small for reliable file-pane focus: ${width}x${height}."
    }

    $x = $rect.Left + [Math]::Min([Math]::Max([int]($width * 0.55), 220), $width - 80)
    $y = $rect.Top + [Math]::Min([Math]::Max([int]($height * 0.55), 180), $height - 60)
    [SafeOpsOwnedInputNative]::LeftClick($x, $y)
    Start-Sleep -Milliseconds 250
}

function Get-ExplorerRootWindow {
    param([IntPtr]$Window)

    if ($Window -eq [IntPtr]::Zero) {
        return [IntPtr]::Zero
    }

    $root = [SafeOpsOwnedInputNative]::GetAncestor($Window, 2)
    if ($root -ne [IntPtr]::Zero) {
        return $root
    }

    return $Window
}

function Focus-ExplorerSelection {
    param([string]$Path)

    $folder = Split-Path -Parent $Path
    $itemName = Split-Path -Leaf $Path
    $window = Focus-ExplorerFolder -Folder $folder
    if ($window -eq [IntPtr]::Zero) {
        throw "Could not find live File Explorer window for $folder"
    }

    if (-not (Select-ExplorerItemByShellView -ExplorerWindow $window -Path $Path)) {
        try {
            Select-ExplorerItemInWindow -ExplorerWindow $window -ItemName $itemName
        }
        catch {
            Write-LiveLog "Explorer UI selection for '$itemName' fell back to keyboard type-select: $($_.Exception.Message)"
            [void][SafeOpsOwnedInputNative]::ForceForegroundWindow((Get-ExplorerRootWindow -Window $window))
            Start-Sleep -Milliseconds 250
            try {
                Focus-ExplorerFilePane -Window $window -Context "Focus selection $Path"
            }
            catch {
                Write-LiveLog "Focus file pane before keyboard type-select failed; continuing with foreground Explorer handle: $($_.Exception.Message)"
            }

            [System.Windows.Forms.SendKeys]::SendWait($itemName)
            Start-Sleep -Milliseconds 500
        }
    }

    try {
        Assert-ForegroundExplorerWindow -Window $window -Context "Focus selection $Path"
    }
    catch {
        Write-LiveLog "Focus selection foreground verification continued after transient mismatch for '$Path': $($_.Exception.Message)"
    }

    return $window
}

function Select-ExplorerItemByShellView {
    param(
        [IntPtr]$ExplorerWindow,
        [string]$Path
    )

    $expectedPath = [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
    $itemName = Split-Path -Leaf $Path
    try {
        $shell = New-Object -ComObject Shell.Application
        foreach ($window in @($shell.Windows())) {
            try {
                if ([int64]$window.HWND -ne $ExplorerWindow.ToInt64()) {
                    continue
                }

                $folderItem = $window.Document.Folder.ParseName($itemName)
                if ($folderItem -eq $null) {
                    Write-LiveLog "ShellFolderView could not parse item '$itemName' in Explorer window $ExplorerWindow."
                    return $false
                }

                $window.Document.SelectItem($folderItem, 1 -bor 4 -bor 8 -bor 16)
                Start-Sleep -Milliseconds 300
                foreach ($selected in @($window.Document.SelectedItems())) {
                    $selectedPath = [System.IO.Path]::GetFullPath([string]$selected.Path).TrimEnd('\')
                    if ($selectedPath.Equals($expectedPath, [System.StringComparison]::OrdinalIgnoreCase)) {
                        Write-LiveLog "Selected Explorer item '$itemName' through ShellFolderView.SelectItem."
                        return $true
                    }
                }

                Write-LiveLog "ShellFolderView.SelectItem did not make '$itemName' selected in Explorer window $ExplorerWindow."
                return $false
            }
            catch {
                Write-LiveLog "ShellFolderView.SelectItem failed for '$itemName': $($_.Exception.Message)"
                return $false
            }
        }
    }
    catch {
        Write-LiveLog "ShellFolderView selection unavailable for '$itemName': $($_.Exception.Message)"
    }

    return $false
}

function Select-ExplorerItemsByShellView {
    param(
        [IntPtr]$ExplorerWindow,
        [string[]]$Paths
    )

    if ($Paths.Count -eq 0) {
        throw "No Explorer items were provided for multi-select."
    }

    $expectedPaths = @($Paths | ForEach-Object { [System.IO.Path]::GetFullPath($_).TrimEnd('\') })
    try {
        $shell = New-Object -ComObject Shell.Application
        foreach ($window in @($shell.Windows())) {
            try {
                if ([int64]$window.HWND -ne $ExplorerWindow.ToInt64()) {
                    continue
                }

                for ($index = 0; $index -lt $expectedPaths.Count; $index++) {
                    $itemName = Split-Path -Leaf $expectedPaths[$index]
                    $folderItem = $window.Document.Folder.ParseName($itemName)
                    if ($folderItem -eq $null) {
                        throw "ShellFolderView could not parse item '$itemName' in Explorer window $ExplorerWindow."
                    }

                    $flags = 1 -bor 8
                    if ($index -eq 0) {
                        $flags = $flags -bor 4 -bor 16
                    }

                    $window.Document.SelectItem($folderItem, $flags)
                }

                Start-Sleep -Milliseconds 500
                $selectedPaths = @($window.Document.SelectedItems() | ForEach-Object {
                    [System.IO.Path]::GetFullPath([string]$_.Path).TrimEnd('\')
                })
                $missing = @($expectedPaths | Where-Object {
                    $expected = $_
                    -not ($selectedPaths | Where-Object { $_.Equals($expected, [System.StringComparison]::OrdinalIgnoreCase) })
                })
                if ($missing.Count -gt 0 -or $selectedPaths.Count -lt $expectedPaths.Count) {
                    throw "Explorer multi-select did not select all expected items. Missing: $($missing -join ', ') Selected: $($selectedPaths -join ', ')"
                }

                Write-LiveLog "Selected $($expectedPaths.Count) Explorer items through ShellFolderView.SelectItem."
                return
            }
            catch {
                throw "ShellFolderView multi-select failed: $($_.Exception.Message)"
            }
        }
    }
    catch {
        throw "Explorer multi-select unavailable: $($_.Exception.Message)"
    }

    throw "Could not find Explorer shell window $ExplorerWindow for multi-select."
}

function Wait-ExplorerWindowSelectedPath {
    param(
        [IntPtr]$ExplorerWindow,
        [string]$Path,
        [int]$TimeoutSeconds = 5
    )

    $expectedPath = [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $shell = New-Object -ComObject Shell.Application
            foreach ($window in @($shell.Windows())) {
                try {
                    if ([int64]$window.HWND -ne $ExplorerWindow.ToInt64()) {
                        continue
                    }

                    foreach ($item in @($window.Document.SelectedItems())) {
                        $selectedPath = [System.IO.Path]::GetFullPath([string]$item.Path).TrimEnd('\')
                        if ($selectedPath.Equals($expectedPath, [System.StringComparison]::OrdinalIgnoreCase)) {
                            return $true
                        }
                    }
                }
                catch {
                }
            }
        }
        catch {
        }

        Start-Sleep -Milliseconds 250
    }

    return $false
}

function Select-ExplorerItemInWindow {
    param(
        [IntPtr]$ExplorerWindow,
        [string]$ItemName
    )

    $windowElement = [System.Windows.Automation.AutomationElement]::FromHandle($ExplorerWindow)
    if ($windowElement -eq $null) {
        throw "Could not read Explorer automation window $ExplorerWindow"
    }

    if (Test-ExplorerWindowHasSelectedItem -ExplorerWindow $ExplorerWindow -ItemName $ItemName) {
        Write-LiveLog "Explorer item '$ItemName' is already selected in window $ExplorerWindow."
        return
    }

    $target = Find-DescendantByName -Root $windowElement -Name $ItemName
    if ($target -eq $null) {
        $nameWithoutExtension = [System.IO.Path]::GetFileNameWithoutExtension($ItemName)
        if (-not [string]::IsNullOrWhiteSpace($nameWithoutExtension) -and $nameWithoutExtension -ne $ItemName) {
            $target = Find-DescendantByName -Root $windowElement -Name $nameWithoutExtension
        }
    }

    if ($target -eq $null) {
        throw "Could not find Explorer item '$ItemName' in focused window $ExplorerWindow."
    }

    Click-ElementCenter -Element $target
    Start-Sleep -Milliseconds 250
    Write-LiveLog "Selected Explorer item '$ItemName' for keyboard action."
}

function Test-ExplorerWindowHasSelectedItem {
    param(
        [IntPtr]$ExplorerWindow,
        [string]$ItemName
    )

    try {
        $shell = New-Object -ComObject Shell.Application
        foreach ($window in @($shell.Windows())) {
            try {
                if ([int64]$window.HWND -ne $ExplorerWindow.ToInt64()) {
                    continue
                }

                foreach ($item in @($window.Document.SelectedItems())) {
                    $selectedName = Split-Path -Leaf ([string]$item.Path)
                    if ($selectedName.Equals($ItemName, [System.StringComparison]::OrdinalIgnoreCase)) {
                        return $true
                    }
                }
            }
            catch {
            }
        }
    }
    catch {
    }

    return $false
}

function Invoke-ExplorerKeyboardDeleteAndVerify {
    param(
        [string]$Path,
        [string]$Context
    )

    $lastWindow = [IntPtr]::Zero
    $itemName = Split-Path -Leaf $Path
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $lastWindow = Focus-ExplorerSelection -Path $Path
        Assert-ForegroundExplorerWindow -Window $lastWindow -Context "$Context attempt $attempt"
        Write-LiveLog "$Context sending Delete attempt $attempt."
        if ($attempt -eq 1) {
            [SafeOpsOwnedInputNative]::SendDelete()
        }
        else {
            [System.Windows.Forms.SendKeys]::SendWait("{DEL}")
        }

        Assert-NoAutomaticSafeOpsWindow -Context $Context
        $deadline = (Get-Date).AddSeconds(5)
        while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $Path)) {
            Start-Sleep -Milliseconds 250
        }

        if (-not (Test-Path -LiteralPath $Path)) {
            return
        }
    }

    throw "$Context did not remove $Path"
}

function Focus-ExplorerFolder {
    param(
        [string]$Folder,
        [int]$MaxSeconds = 15,
        [switch]$NoReuse
    )

    $stepStart = Get-Date
    $stepDeadline = $stepStart.AddSeconds($MaxSeconds)
    $fullFolder = [System.IO.Path]::GetFullPath($Folder)
    if (-not (Test-Path -LiteralPath $fullFolder -PathType Container)) {
        throw "Cannot focus missing Explorer folder: $fullFolder"
    }

    $window = Wait-ForExplorerWindow -Folder $fullFolder -TimeoutSeconds ([Math]::Min(2, (Get-RemainingStepSeconds -Deadline $stepDeadline)))
    if ($window -eq [IntPtr]::Zero) {
        $reusableWindow = if ($NoReuse) { $null } else { Get-TestExplorerWindowForReuse -Root $testRoot }
        if ($null -ne $reusableWindow -and (Get-Date) -lt $stepDeadline) {
            try {
                Write-LiveLog "Navigating reusable Explorer window to '$fullFolder'."
                $reusableWindow.Navigate($fullFolder)
                $window = Wait-ForExplorerWindow -Folder $fullFolder -TimeoutSeconds (Get-RemainingStepSeconds -Deadline $stepDeadline)
            }
            catch {
                Write-LiveLog "Reusable Explorer navigation failed for '$fullFolder': $($_.Exception.Message)"
            }
        }
    }

    if ($window -eq [IntPtr]::Zero -and (Get-Date) -lt $stepDeadline) {
        Write-LiveLog "Opening Explorer folder '$fullFolder' with direct folder launch."
        Start-Process explorer.exe -ArgumentList "`"$fullFolder`""
        $window = Wait-ForExplorerWindow -Folder $fullFolder -TimeoutSeconds (Get-RemainingStepSeconds -Deadline $stepDeadline)
    }

    if ($window -eq [IntPtr]::Zero -and (Get-Date) -lt $stepDeadline) {
        try {
            Write-LiveLog "Opening Explorer folder '$fullFolder' with Shell.Application.Open fallback."
            $shell = New-Object -ComObject Shell.Application
            $shell.Open($fullFolder)
            $window = Wait-ForExplorerWindow -Folder $fullFolder -TimeoutSeconds (Get-RemainingStepSeconds -Deadline $stepDeadline)
        }
        catch {
            Write-LiveLog "Shell.Application.Open fallback failed for '$fullFolder': $($_.Exception.Message)"
        }
    }

    if ($window -eq [IntPtr]::Zero -and (Get-Date) -lt $stepDeadline) {
        try {
            Write-LiveLog "Opening Explorer folder '$fullFolder' with shell execute fallback."
            Start-Process -FilePath $fullFolder
            $window = Wait-ForExplorerWindow -Folder $fullFolder -TimeoutSeconds (Get-RemainingStepSeconds -Deadline $stepDeadline)
        }
        catch {
            Write-LiveLog "Shell execute fallback failed for '$fullFolder': $($_.Exception.Message)"
        }
    }

    if ($window -eq [IntPtr]::Zero) {
        $elapsed = [Math]::Round(((Get-Date) - $stepStart).TotalSeconds, 2)
        throw "Could not find live File Explorer window for $fullFolder within ${MaxSeconds}s; elapsed ${elapsed}s. Open Explorer folders: $(Get-OpenExplorerFolderSummary)"
    }

    $lastFocusError = $null
    for ($focusAttempt = 1; $focusAttempt -le 4; $focusAttempt++) {
        if ($focusAttempt -gt 1) {
            Write-LiveLog "Re-resolving Explorer window for '$fullFolder' after focus attempt $($focusAttempt - 1) failed: $lastFocusError"
            if ((Get-Date) -ge $stepDeadline) {
                break
            }

            $window = Wait-ForExplorerWindow -Folder $fullFolder -TimeoutSeconds ([Math]::Min(3, (Get-RemainingStepSeconds -Deadline $stepDeadline)))
            if ($window -eq [IntPtr]::Zero -and (Get-Date) -lt $stepDeadline) {
                $reusableWindow = if ($NoReuse) { $null } else { Get-TestExplorerWindowForReuse -Root $testRoot }
                if ($null -ne $reusableWindow) {
                    try {
                        $reusableWindow.Navigate($fullFolder)
                    }
                    catch {
                    }
                }

                $window = Wait-ForExplorerWindow -Folder $fullFolder -TimeoutSeconds (Get-RemainingStepSeconds -Deadline $stepDeadline)
            }
        }

        if ($window -eq [IntPtr]::Zero) {
            $lastFocusError = "no live Explorer window handle"
            continue
        }

        try {
            $focused = $false
            for ($i = 0; $i -lt 8 -and -not $focused; $i++) {
                $focused = [SafeOpsOwnedInputNative]::ForceForegroundWindow($window)
                if (-not $focused) {
                    Start-Sleep -Milliseconds 250
                }
            }

            if (-not $focused) {
                throw "Could not focus Explorer window $window"
            }

            Assert-ForegroundExplorerWindow -Window $window -Context "Focus folder $fullFolder"
            Assert-ExplorerWindowFolder -Window $window -Folder $fullFolder -Context "Focus folder $fullFolder"
            [void][SafeOpsOwnedInputNative]::MoveWindow($window, 40, 40, 1400, 900, $true)
            Start-Sleep -Milliseconds 250
            Focus-ExplorerFilePane -Window $window -Context "Focus folder $fullFolder"
            Start-Sleep -Milliseconds 500
            return $window
        }
        catch {
            $lastFocusError = $_.Exception.Message
            Start-Sleep -Milliseconds 500
        }
    }

    $elapsed = [Math]::Round(((Get-Date) - $stepStart).TotalSeconds, 2)
    throw "Could not focus Explorer window for $fullFolder within ${MaxSeconds}s; elapsed ${elapsed}s. Last error: $lastFocusError. Open Explorer folders: $(Get-OpenExplorerFolderSummary)"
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
    if (-not [string]::IsNullOrWhiteSpace($AppDataRoot)) {
        $start.Environment["SAFEOPS_APPDATA_ROOT"] = $AppDataRoot
    }

    if (-not [string]::IsNullOrWhiteSpace($InstanceSuffix)) {
        $start.Environment["SAFEOPS_INSTANCE_SUFFIX"] = $InstanceSuffix
    }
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

        throw "Safe File Undo history command timed out."
    }

    if ($process.ExitCode -ne 0) {
        throw "Safe File Undo history failed: $errorText"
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

function Wait-ForExplorerOperationTracking {
    param(
        [string]$TracePath,
        [string]$CtrlZTracePath,
        [int]$TimeoutSeconds = 20
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ((Test-Path -LiteralPath $TracePath) -and
            ((Get-Content -LiteralPath $TracePath -ErrorAction SilentlyContinue) -match "registered|native watcher root=")) {
            return
        }

        if ((Test-Path -LiteralPath $CtrlZTracePath) -and
            ((Get-Content -LiteralPath $CtrlZTracePath -ErrorAction SilentlyContinue) -match "registered")) {
            return
        }

        Start-Sleep -Milliseconds 250
    }

    throw "Safe File Undo Explorer operation tracking did not start before live Explorer validation."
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

function Close-TestExplorerWindows {
    param([string]$Root)

    try {
        $rootFullPath = [System.IO.Path]::GetFullPath($Root).TrimEnd('\')
        $shell = New-Object -ComObject Shell.Application
        foreach ($window in @($shell.Windows())) {
            try {
                $folder = [System.IO.Path]::GetFullPath([string]$window.Document.Folder.Self.Path).TrimEnd('\')
                if ($folder.Equals($rootFullPath, [System.StringComparison]::OrdinalIgnoreCase) -or
                    $folder.StartsWith($rootFullPath + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
                    $window.Quit()
                }
            }
            catch {
            }
        }
    }
    catch {
    }

    [void][SafeOpsOwnedInputNative]::EnumWindows([SafeOpsOwnedInputNative+EnumWindowsProc]{
        param([IntPtr]$hWnd, [IntPtr]$lParam)

        if ([SafeOpsOwnedInputNative]::IsWindowVisible($hWnd) -and ((Get-WindowText -Window $hWnd) -eq "Item Not Found" -or (Get-WindowText -Window $hWnd) -eq "Replace or Skip Files")) {
            [void][SafeOpsOwnedInputNative]::PostMessage($hWnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
        }

        return $true
    }, [IntPtr]::Zero)
}

if ([string]::IsNullOrWhiteSpace($TestRootParent)) {
    $testRootParent = Join-Path ([Environment]::GetFolderPath("CommonDocuments")) "SafeOpsLiveOwnedInput"
}
else {
    $testRootParent = [System.IO.Path]::GetFullPath($TestRootParent)
}
$testRoot = Join-Path $testRootParent ([guid]::NewGuid().ToString("N"))
$appDataRoot = if ($UseDefaultAppData) { $null } else { Join-Path $testRoot "AppData" }
$sourceRoot = Join-Path $testRoot "Source"
$destinationRoot = Join-Path $testRoot "Destination"
$contextDestinationRoot = Join-Path $testRoot "ContextDestination"
$dragSourceRoot = Join-Path $testRoot "DragSource"
$dragDestinationRoot = Join-Path $testRoot "DragDestination"
$copySource = Join-Path $sourceRoot "copy-source.txt"
$copyDestination = Join-Path $destinationRoot "copy-source.txt"
$copyCollisionDestination = Join-Path $destinationRoot "copy-source - Copy.txt"
$createRoot = Join-Path $testRoot "Create"
$createdFolder = Join-Path $createRoot "New folder"
$multiCopySourceRoot = Join-Path $testRoot "MultiCopySource"
$multiCopyDestinationRoot = Join-Path $testRoot "MultiCopyDestination"
$multiCopySourceA = Join-Path $multiCopySourceRoot "multi-copy-a.txt"
$multiCopySourceB = Join-Path $multiCopySourceRoot "multi-copy-b.txt"
$multiCopyDestinationA = Join-Path $multiCopyDestinationRoot "multi-copy-a.txt"
$multiCopyDestinationB = Join-Path $multiCopyDestinationRoot "multi-copy-b.txt"
$multiGeneratedCopySourceRoot = Join-Path $testRoot "MultiGeneratedCopySource"
$multiGeneratedCopyDestinationRoot = Join-Path $testRoot "MultiGeneratedCopyDestination"
$multiGeneratedCopySourceA = Join-Path $multiGeneratedCopySourceRoot "multi-generated-a.txt"
$multiGeneratedCopySourceB = Join-Path $multiGeneratedCopySourceRoot "multi-generated-b.txt"
$multiGeneratedCopyExistingA = Join-Path $multiGeneratedCopyDestinationRoot "multi-generated-a.txt"
$multiGeneratedCopyExistingB = Join-Path $multiGeneratedCopyDestinationRoot "multi-generated-b.txt"
$multiMoveSourceRoot = Join-Path $testRoot "MultiMoveSource"
$multiMoveDestinationRoot = Join-Path $testRoot "MultiMoveDestination"
$multiMoveSourceA = Join-Path $multiMoveSourceRoot "multi-move-a.txt"
$multiMoveSourceB = Join-Path $multiMoveSourceRoot "multi-move-b.txt"
$multiMoveDestinationA = Join-Path $multiMoveDestinationRoot "multi-move-a.txt"
$multiMoveDestinationB = Join-Path $multiMoveDestinationRoot "multi-move-b.txt"
$multiDeleteRoot = Join-Path $testRoot "MultiDelete"
$multiDeleteSourceA = Join-Path $multiDeleteRoot "multi-delete-a.txt"
$multiDeleteSourceB = Join-Path $multiDeleteRoot "multi-delete-b.txt"
$multiRenameRoot = Join-Path $testRoot "MultiRename"
$multiRenameSourceA = Join-Path $multiRenameRoot "multi-rename-a.txt"
$multiRenameSourceB = Join-Path $multiRenameRoot "multi-rename-b.txt"
$multiRenameDestinationA = Join-Path $multiRenameRoot "multi-renamed (1).txt"
$multiRenameDestinationB = Join-Path $multiRenameRoot "multi-renamed (2).txt"
$stressRenameRoot = Join-Path $testRoot "StressRename"
$stressMoveSourceRootA = Join-Path $testRoot "StressMoveSourceA"
$stressMoveDestinationRootA = Join-Path $testRoot "StressMoveDestinationA"
$stressMoveSourceRootB = Join-Path $testRoot "StressMoveSourceB"
$stressMoveDestinationRootB = Join-Path $testRoot "StressMoveDestinationB"
$stressMoveSourceRootThirty = Join-Path $testRoot "StressMoveSourceThirty"
$stressMoveDestinationRootThirty = Join-Path $testRoot "StressMoveDestinationThirty"
$stressMoveSourceRootMixedThreeHundred = Join-Path $testRoot "StressMoveSourceMixedThreeHundred"
$stressMoveDestinationRootMixedThreeHundred = Join-Path $testRoot "StressMoveDestinationMixedThreeHundred"
$stressCopySourceRoot = Join-Path $testRoot "StressCopySource"
$stressCopyDestinationRoot = Join-Path $testRoot "StressCopyDestination"
$stressDeleteRoot = Join-Path $testRoot "StressDelete"
$smallDeleteTenRoot = Join-Path $testRoot "SmallDeleteTen"
$largeRecycleDeleteRoot = Join-Path $testRoot "LargeRecycleDelete"
$largeVideoSourceRoot = Join-Path $testRoot "LargeVideoSource"
$largeVideoDestinationRoot = Join-Path $testRoot "LargeVideoDestination"
$largeDeleteRoot = Join-Path $testRoot "LargeDelete"
$approveStressRoot = Join-Path $testRoot "ApproveStress"
$alternatingStressRoot = Join-Path $testRoot "AlternatingStress"
$largeVideoSource = Join-Path $largeVideoSourceRoot "four-gib-video.mp4"
$largeVideoDestination = Join-Path $largeVideoDestinationRoot "four-gib-video.mp4"
$largeRecycleDeleteSource = Join-Path $largeRecycleDeleteRoot "large-recycle-delete.flac"
$largeDeleteSource = Join-Path $largeDeleteRoot "four-gib-delete.mp4"
$approveCopySource = Join-Path $sourceRoot "approve-copy-source.txt"
$approveCopyDestination = Join-Path $destinationRoot "approve-copy-source.txt"
$overwriteSource = Join-Path $sourceRoot "overwrite-source.txt"
$overwriteDestination = Join-Path $destinationRoot "overwrite-source.txt"
$contextSource = Join-Path $sourceRoot "context-copy-source.txt"
$contextDestination = Join-Path $contextDestinationRoot "context-copy-source.txt"
$contextCutSource = Join-Path $sourceRoot "context-cut-source.txt"
$contextCutDestination = Join-Path $contextDestinationRoot "context-cut-source.txt"
$contextDeleteSource = Join-Path $sourceRoot "context-delete-source.txt"
$contextRenameSource = Join-Path $sourceRoot "context-rename-source.txt"
$contextRenameDestination = Join-Path $sourceRoot "context-renamed-by-safeops.txt"
$commandCopySource = Join-Path $sourceRoot "command-copy-source.txt"
$commandCopyDestination = Join-Path $destinationRoot "command-copy-source.txt"
$commandCutSource = Join-Path $sourceRoot "command-cut-source.txt"
$commandCutDestination = Join-Path $destinationRoot "command-cut-source.txt"
$commandDeleteSource = Join-Path $sourceRoot "command-delete-source.txt"
$commandRenameSource = Join-Path $sourceRoot "command-rename-source.txt"
$commandRenameDestination = Join-Path $sourceRoot "command-renamed-by-safeops.txt"
$dragSource = Join-Path $dragSourceRoot "drag-source.txt"
$dragDestination = Join-Path $dragDestinationRoot "drag-source.txt"
$moveSource = Join-Path $sourceRoot "move-source.txt"
$moveDestination = Join-Path $destinationRoot "move-source.txt"
$deleteSource = Join-Path $sourceRoot "delete-source.txt"
$renameSource = Join-Path $sourceRoot "rename-source.txt"
$renameDestination = Join-Path $sourceRoot "renamed-by-safeops.txt"
$inlineRenameSource = Join-Path $sourceRoot "inline-rename-source.txt"
$inlineRenameDestination = Join-Path $sourceRoot "inline-renamed-by-safeops.txt"
$folderCopySource = Join-Path $sourceRoot "folder-copy-source"
$folderCopyDestination = Join-Path $destinationRoot "folder-copy-source"
$folderMoveSource = Join-Path $sourceRoot "folder-move-source"
$folderMoveDestination = Join-Path $destinationRoot "folder-move-source"
$crossVolumeFolderSourceRoot = Join-Path $testRoot "CrossVolumeFolderSource"
$crossVolumeFolderSource = Join-Path $crossVolumeFolderSourceRoot "cross-volume-folder"
$folderDeleteSource = Join-Path $sourceRoot "folder-delete-source"
$folderRenameSource = Join-Path $sourceRoot "folder-rename-source"
$folderRenameDestination = Join-Path $sourceRoot "folder-renamed-by-safeops"
$instanceSuffix = if ($UseDefaultAppData) { $null } else { ".LiveOwnedInput." + [guid]::NewGuid().ToString("N") }
$logPath = Join-Path $testRoot "live-owned-input.log"
$externalLogRoot = $env:SAFEOPS_LIVE_OWNED_INPUT_LOG_ROOT
$tracePath = Join-Path $testRoot "owned-input-trace.log"
$ctrlZTracePath = Join-Path $testRoot "ctrlz-trace.log"
$tray = $null
$passed = $false

function Write-LiveLog {
    param([string]$Message)
    $line = "$(Get-Date -Format o) $Message"
    Write-Host $line
    Add-Content -LiteralPath $logPath -Value $line
}

try {
    $directories = @(
        $sourceRoot,
        $destinationRoot,
        $contextDestinationRoot,
        $dragSourceRoot,
        $dragDestinationRoot,
        $crossVolumeFolderSourceRoot,
        $createRoot,
        $multiCopySourceRoot,
        $multiCopyDestinationRoot,
        $multiGeneratedCopySourceRoot,
        $multiGeneratedCopyDestinationRoot,
        $multiMoveSourceRoot,
        $multiMoveDestinationRoot,
        $multiDeleteRoot,
        $multiRenameRoot,
        $stressRenameRoot,
        $stressMoveSourceRootA,
        $stressMoveDestinationRootA,
        $stressMoveSourceRootB,
        $stressMoveDestinationRootB,
        $stressMoveSourceRootThirty,
        $stressMoveDestinationRootThirty,
        $stressMoveSourceRootMixedThreeHundred,
        $stressMoveDestinationRootMixedThreeHundred,
        $stressCopySourceRoot,
        $stressCopyDestinationRoot,
        $stressDeleteRoot,
        $smallDeleteTenRoot,
        $largeRecycleDeleteRoot,
        $largeVideoSourceRoot,
        $largeVideoDestinationRoot,
        $largeDeleteRoot,
        $approveStressRoot,
        $alternatingStressRoot)
    if (-not [string]::IsNullOrWhiteSpace($appDataRoot)) {
        $directories += $appDataRoot
    }

    New-Item -ItemType Directory -Path $directories | Out-Null
    Write-LiveLog "Preparing live owned-input test under $testRoot"
    Set-Content -LiteralPath $copySource -Value "Safe File Undo live owned input copy validation"
    Set-Content -LiteralPath $multiCopySourceA -Value "Safe File Undo live owned input multi copy validation A"
    Set-Content -LiteralPath $multiCopySourceB -Value "Safe File Undo live owned input multi copy validation B"
    Set-Content -LiteralPath $multiGeneratedCopySourceA -Value "Safe File Undo live owned input multi generated copy validation A"
    Set-Content -LiteralPath $multiGeneratedCopySourceB -Value "Safe File Undo live owned input multi generated copy validation B"
    Set-Content -LiteralPath $multiGeneratedCopyExistingA -Value "pre-existing multi generated destination A"
    Set-Content -LiteralPath $multiGeneratedCopyExistingB -Value "pre-existing multi generated destination B"
    Set-Content -LiteralPath $multiMoveSourceA -Value "Safe File Undo live owned input multi move validation A"
    Set-Content -LiteralPath $multiMoveSourceB -Value "Safe File Undo live owned input multi move validation B"
    Set-Content -LiteralPath $multiDeleteSourceA -Value "Safe File Undo live owned input multi delete validation A"
    Set-Content -LiteralPath $multiDeleteSourceB -Value "Safe File Undo live owned input multi delete validation B"
    Set-Content -LiteralPath $multiRenameSourceA -Value "Safe File Undo live owned input multi rename validation A"
    Set-Content -LiteralPath $multiRenameSourceB -Value "Safe File Undo live owned input multi rename validation B"
    $stressRenameSources = @()
    $stressRenameDestinations = @()
    for ($stressRenameIndex = 1; $stressRenameIndex -le 30; $stressRenameIndex++) {
        $stressRenameSource = Join-Path $stressRenameRoot ("stress-rename-source-{0:D2}.txt" -f $stressRenameIndex)
        Set-Content -LiteralPath $stressRenameSource -Value ("Safe File Undo live owned input stress rename validation {0:D2}" -f $stressRenameIndex)
        $stressRenameSources += $stressRenameSource
        $stressRenameDestinations += (Join-Path $stressRenameRoot ("stress-renamed ({0}).txt" -f $stressRenameIndex))
    }
    $stressMoveSourcesA = New-LargeBinaryFiles -Folder $stressMoveSourceRootA -Prefix "stress-move-a" -Count 8 -MegabytesPerFile 4
    $stressMoveDestinationsA = Join-LeafPaths -Folder $stressMoveDestinationRootA -SourcePaths $stressMoveSourcesA
    $stressMoveSourcesB = New-LargeBinaryFiles -Folder $stressMoveSourceRootB -Prefix "stress-move-b" -Count 8 -MegabytesPerFile 4
    $stressMoveDestinationsB = Join-LeafPaths -Folder $stressMoveDestinationRootB -SourcePaths $stressMoveSourcesB
    $stressMoveSourcesThirty = New-LargeBinaryFiles -Folder $stressMoveSourceRootThirty -Prefix "stress-move-thirty" -Count 30 -MegabytesPerFile 1
    $stressMoveDestinationsThirty = Join-LeafPaths -Folder $stressMoveDestinationRootThirty -SourcePaths $stressMoveSourcesThirty
    $stressMoveSourcesMixedThreeHundred = New-MixedBinaryFiles -Folder $stressMoveSourceRootMixedThreeHundred -Prefix "stress-move-mixed" -Count 299 -MegabytesPerFile 1 -Extensions @(".wav", ".txt", ".dll", ".bin", ".mp4", ".dat")
    $sixGiBMixedMoveSource = Join-Path $stressMoveSourceRootMixedThreeHundred "stress-move-mixed-six-gib.mp4"
    New-SparseLargeFile -Path $sixGiBMixedMoveSource -Bytes (6L * 1024 * 1024 * 1024)
    $stressMoveSourcesMixedThreeHundred = @($stressMoveSourcesMixedThreeHundred + $sixGiBMixedMoveSource)
    $stressMoveDestinationsMixedThreeHundred = Join-LeafPaths -Folder $stressMoveDestinationRootMixedThreeHundred -SourcePaths $stressMoveSourcesMixedThreeHundred
    $stressCopySources = New-LargeBinaryFiles -Folder $stressCopySourceRoot -Prefix "stress-copy" -Count 29 -MegabytesPerFile 1
    $stressCopyDestinations = Join-LeafPaths -Folder $stressCopyDestinationRoot -SourcePaths $stressCopySources
    $stressDeleteSources = New-LargeBinaryFiles -Folder $stressDeleteRoot -Prefix "stress-delete" -Count 8 -MegabytesPerFile 4
    $smallDeleteTenSources = New-LargeBinaryFiles -Folder $smallDeleteTenRoot -Prefix "small-delete" -Count 10 -MegabytesPerFile 1
    $largeRecycleDeleteSources = @(New-LargeBinaryFiles -Folder $largeRecycleDeleteRoot -Prefix "large-recycle-delete" -Count 1 -MegabytesPerFile 64)
    $largeRecycleDeleteSource = $largeRecycleDeleteSources[0]
    New-SparseLargeFile -Path $largeVideoSource -Bytes (4L * 1024 * 1024 * 1024)
    New-SparseLargeFile -Path $largeDeleteSource -Bytes (4L * 1024 * 1024 * 1024)
    $approveStressTransactions = New-Object System.Collections.Generic.List[object]
    $approveStressCounts = @(1, 2, 3, 5, 8, 13, 21, 30, 4, 9, 16, 24, 6, 11, 19, 27, 7, 14, 22, 29, 10, 17, 25, 12, 18, 26, 15, 20, 28, 30)
    $approveStressExtensions = @(
        @(".txt", ".bin", ".wav"),
        @(".dll", ".dat", ".mp4", ".txt"),
        @(".flac", ".tmp", ".json", ".bin"),
        @(".py", ".ps1", ".md", ".wav", ".dat")
    )
    for ($stressIndex = 0; $stressIndex -lt 30; $stressIndex++) {
        $sourceFolder = Join-Path $approveStressRoot ("Source{0:D2}" -f $stressIndex)
        $destinationFolder = Join-Path $approveStressRoot ("Destination{0:D2}" -f $stressIndex)
        New-Item -ItemType Directory -Path @($sourceFolder, $destinationFolder) -Force | Out-Null
        $count = $approveStressCounts[$stressIndex]
        $extensions = $approveStressExtensions[$stressIndex % $approveStressExtensions.Count]
        $sources = @(New-MixedBinaryFiles -Folder $sourceFolder -Prefix ("approve-move-{0:D2}-{1:D2}" -f $stressIndex, $count) -Count $count -MegabytesPerFile 1 -Extensions $extensions)
        $destinations = @(Join-LeafPaths -Folder $destinationFolder -SourcePaths $sources)
        $approveStressTransactions.Add([pscustomobject]@{
            SourceFolder = $sourceFolder
            DestinationFolder = $destinationFolder
            Sources = $sources
            Destinations = $destinations
            ExpectedAction = if ($count -eq 1) { "Move back" } else { "Move $count items back" }
            ExpectedItem = if ($count -eq 1) { Split-Path -Leaf $destinations[0] } else { "$count files" }
        })
    }

    $alternatingStressTransactions = New-Object System.Collections.Generic.List[object]
    $alternatingStressCounts = @(1, 2, 1, 3, 1, 5, 2, 1, 4, 1, 6, 3, 1, 7, 2, 1, 8, 4, 1, 9, 3, 1, 10, 5, 1, 11, 2, 1, 12, 6)
    for ($stressIndex = 0; $stressIndex -lt 30; $stressIndex++) {
        $sourceFolder = Join-Path $alternatingStressRoot ("Source{0:D2}" -f $stressIndex)
        $destinationFolder = Join-Path $alternatingStressRoot ("Destination{0:D2}" -f $stressIndex)
        New-Item -ItemType Directory -Path @($sourceFolder, $destinationFolder) -Force | Out-Null
        $count = $alternatingStressCounts[$stressIndex]
        $sources = @(New-MixedBinaryFiles -Folder $sourceFolder -Prefix ("alternating-move-{0:D2}-{1:D2}" -f $stressIndex, $count) -Count $count -MegabytesPerFile 1 -Extensions @(".txt", ".bin", ".wav", ".dat", ".dll"))
        $destinations = @(Join-LeafPaths -Folder $destinationFolder -SourcePaths $sources)
        $alternatingStressTransactions.Add([pscustomobject]@{
            SourceFolder = $sourceFolder
            DestinationFolder = $destinationFolder
            Sources = $sources
            Destinations = $destinations
            ExpectedAction = if ($count -eq 1) { "Move back" } else { "Move $count items back" }
            ExpectedItem = if ($count -eq 1) { Split-Path -Leaf $destinations[0] } else { "$count files" }
        })
    }
    Set-Content -LiteralPath $approveCopySource -Value "Safe File Undo live owned input approve copy validation"
    Set-Content -LiteralPath $overwriteSource -Value "Safe File Undo live owned input overwrite replacement"
    Set-Content -LiteralPath $overwriteDestination -Value "pre-existing destination content"
    Set-Content -LiteralPath $contextSource -Value "Safe File Undo live owned context menu copy validation"
    Set-Content -LiteralPath $contextCutSource -Value "Safe File Undo live owned context menu cut validation"
    Set-Content -LiteralPath $contextDeleteSource -Value "Safe File Undo live owned context menu delete validation"
    Set-Content -LiteralPath $contextRenameSource -Value "Safe File Undo live owned context menu rename validation"
    Set-Content -LiteralPath $commandCopySource -Value "Safe File Undo live owned command bar copy validation"
    Set-Content -LiteralPath $commandCutSource -Value "Safe File Undo live owned command bar cut validation"
    Set-Content -LiteralPath $commandDeleteSource -Value "Safe File Undo live owned command bar delete validation"
    Set-Content -LiteralPath $commandRenameSource -Value "Safe File Undo live owned command bar rename validation"
    Set-Content -LiteralPath $dragSource -Value "Safe File Undo live owned drag drop validation"
    Set-Content -LiteralPath $moveSource -Value "Safe File Undo live owned input move validation"
    Set-Content -LiteralPath $deleteSource -Value "Safe File Undo live owned input delete validation"
    Set-Content -LiteralPath $renameSource -Value "Safe File Undo live owned input rename validation"
    Set-Content -LiteralPath $inlineRenameSource -Value "Safe File Undo live owned inline rename validation"
    New-Item -ItemType Directory -Path @($folderCopySource, $folderMoveSource, $folderDeleteSource, $folderRenameSource) | Out-Null
    New-Item -ItemType Directory -Path $crossVolumeFolderSource | Out-Null
    Set-Content -LiteralPath (Join-Path $folderCopySource "payload.txt") -Value "Safe File Undo live owned folder copy validation"
    Set-Content -LiteralPath (Join-Path $folderMoveSource "payload.txt") -Value "Safe File Undo live owned folder move validation"
    Set-Content -LiteralPath (Join-Path $crossVolumeFolderSource "payload.txt") -Value "Safe File Undo live owned VHD cross-volume folder move validation"
    Set-Content -LiteralPath (Join-Path $crossVolumeFolderSource "nested.bin") -Value "Safe File Undo cross-volume nested payload"
    Set-Content -LiteralPath (Join-Path $folderDeleteSource "payload.txt") -Value "Safe File Undo live owned folder delete validation"
    Set-Content -LiteralPath (Join-Path $folderRenameSource "payload.txt") -Value "Safe File Undo live owned folder rename validation"

    Write-LiveLog "Starting Safe File Undo owned-input tray."
    $tray = Start-SafeOpsTray -Exe $safeOpsDesktopExe -AppDataRoot $appDataRoot -InstanceSuffix $instanceSuffix -TraceRoot $testRoot
    Start-Sleep -Seconds 2
    if ($tray.HasExited) {
        throw "Safe File Undo owned-input tray exited early with code $($tray.ExitCode)."
    }
    Wait-ForExplorerOperationTracking -TracePath $tracePath -CtrlZTracePath $ctrlZTracePath

    Write-LiveLog "Proving Explorer Ctrl+C then Ctrl+V copy ownership."
    Invoke-ExplorerKeyboardClipboardCommandAndVerify -Path $copySource -CommandName "Copy"
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer Ctrl+V copy"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $copyDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $copyDestination)) {
        throw "Safe File Undo-owned Explorer Ctrl+V did not create copied file: $copyDestination"
    }

    Assert-CtrlZRejectProof `
        -Context "real Explorer Ctrl+C/Ctrl+V copy" `
        -FocusFolder $destinationRoot `
        -ExpectedExistingPath $copyDestination `
        -ExpectedTitle "Undo copy?" `
        -ExpectedAction "Remove copied file" `
        -ExpectedItem (Split-Path -Leaf $copyDestination) `
        -ForbiddenFullPath $copyDestination `
        -ScreenshotName "ctrl-z-dialog-copy.png"

    Write-LiveLog "Proving Explorer Ctrl+C then Ctrl+V generated copy-name ownership."
    Invoke-ExplorerKeyboardClipboardCommandAndVerify -Path $copyDestination -CommandName "Copy"
    Start-Sleep -Milliseconds 750

    $copyCollisionBefore = @{}
    foreach ($existingCopy in Get-ChildItem -LiteralPath $destinationRoot -Filter "copy-source*.txt" -File -ErrorAction SilentlyContinue) {
        $copyCollisionBefore[$existingCopy.FullName] = $true
    }

    $copyCollisionPath = $null
    for ($pasteAttempt = 1; $pasteAttempt -le 3 -and -not $copyCollisionPath; $pasteAttempt++) {
        Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
        Assert-NoNativeExplorerInterruptedAction -Context "Before Explorer Ctrl+V generated copy-name copy"
        Write-LiveLog "Sending Ctrl+V generated copy-name paste attempt $pasteAttempt."
        [SafeOpsOwnedInputNative]::SendCtrlV()
        Assert-NoAutomaticSafeOpsWindow -Context "Explorer Ctrl+V generated copy-name copy"
        Assert-NoNativeExplorerInterruptedAction -Context "Explorer Ctrl+V generated copy-name copy"

        $deadline = (Get-Date).AddSeconds(10)
        while ((Get-Date) -lt $deadline -and -not $copyCollisionPath) {
            Assert-NoNativeExplorerInterruptedAction -Context "Explorer Ctrl+V generated copy-name copy"
            foreach ($createdCopy in Get-ChildItem -LiteralPath $destinationRoot -Filter "copy-source*.txt" -File -ErrorAction SilentlyContinue) {
                if (-not $copyCollisionBefore.ContainsKey($createdCopy.FullName)) {
                    $copyCollisionPath = $createdCopy.FullName
                    break
                }
            }

            if (-not $copyCollisionPath) {
                Start-Sleep -Milliseconds 250
            }
        }
    }

    if (-not $copyCollisionPath) {
        $presentCopies = @(
            Get-ChildItem -LiteralPath $destinationRoot -Filter "copy-source*.txt" -File -ErrorAction SilentlyContinue |
                Select-Object -ExpandProperty FullName
        )
        throw "Safe File Undo-owned Explorer generated copy-name paste did not create a new copied file. Expected a new copy-source*.txt file under $destinationRoot. Present: $($presentCopies -join '; ')"
    }

    Write-LiveLog "Explorer generated copy-name destination: $copyCollisionPath"

    Assert-CtrlZRejectProof `
        -Context "real Explorer Ctrl+C/Ctrl+V generated copy-name copy" `
        -FocusFolder $destinationRoot `
        -ExpectedExistingPath $copyCollisionPath `
        -ExpectedTitle "Undo copy?" `
        -ExpectedAction "Remove copied file" `
        -ExpectedItem (Split-Path -Leaf $copyCollisionPath) `
        -ForbiddenFullPath $copyCollisionPath `
        -ScreenshotName "ctrl-z-dialog-copy-generated-name.png"

    Write-LiveLog "Proving Explorer multi-file Ctrl+C then Ctrl+V generated copy-name ownership with Approve."
    Invoke-ExplorerKeyboardCopyAllInFolderAndVerify -Folder $multiGeneratedCopySourceRoot -ExpectedClipboardPaths @($multiGeneratedCopySourceA, $multiGeneratedCopySourceB)
    Start-Sleep -Milliseconds 750

    $multiGeneratedBefore = @{}
    foreach ($existingGeneratedCopy in Get-ChildItem -LiteralPath $multiGeneratedCopySourceRoot -Filter "multi-generated*.txt" -File -ErrorAction SilentlyContinue) {
        $multiGeneratedBefore[$existingGeneratedCopy.FullName] = $true
    }

    Focus-ExplorerFolder -Folder $multiGeneratedCopySourceRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer multi-file Ctrl+V generated copy-name copy"
    Assert-NoNativeExplorerInterruptedAction -Context "Explorer multi-file Ctrl+V generated copy-name copy"

    $multiGeneratedCreated = @()
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline -and $multiGeneratedCreated.Count -lt 2) {
        Assert-NoNativeExplorerInterruptedAction -Context "Explorer multi-file Ctrl+V generated copy-name copy"
        $multiGeneratedCreated = @(
            Get-ChildItem -LiteralPath $multiGeneratedCopySourceRoot -Filter "multi-generated*.txt" -File -ErrorAction SilentlyContinue |
                Where-Object { -not $multiGeneratedBefore.ContainsKey($_.FullName) } |
                Select-Object -ExpandProperty FullName
        )

        if ($multiGeneratedCreated.Count -lt 2) {
            Start-Sleep -Milliseconds 250
        }
    }

    if ($multiGeneratedCreated.Count -ne 2) {
        $presentGeneratedCopies = @(
            Get-ChildItem -LiteralPath $multiGeneratedCopySourceRoot -Filter "multi-generated*.txt" -File -ErrorAction SilentlyContinue |
                Select-Object -ExpandProperty FullName
        )
        throw "Safe File Undo-owned Explorer same-folder multi generated copy-name paste did not create exactly 2 new copied files. Created: $($multiGeneratedCreated -join '; ') Present: $($presentGeneratedCopies -join '; ')"
    }

    Assert-CtrlZApproveProofMultiCopy `
        -Context "real Explorer multi-file Ctrl+C/Ctrl+V generated copy-name copy" `
        -FocusFolder $multiGeneratedCopySourceRoot `
        -ExpectedCopiedPaths $multiGeneratedCreated `
        -ExpectedPreservedPaths @($multiGeneratedCopySourceA, $multiGeneratedCopySourceB) `
        -ExpectedTitle "Undo copy?" `
        -ExpectedAction "Remove copied items" `
        -ExpectedItem "2 files" `
        -ForbiddenFullPath $multiGeneratedCopySourceRoot `
        -ScreenshotName "ctrl-z-dialog-copy-generated-name-multi-approve.png"

    Write-LiveLog "Proving Explorer Ctrl+Shift+N create ownership."
    Focus-ExplorerFolder -Folder $createRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlShiftN()
    Start-Sleep -Milliseconds 750
    [SafeOpsOwnedInputNative]::SendEnter()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer Ctrl+Shift+N create"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $createdFolder)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $createdFolder)) {
        throw "Safe File Undo-owned Explorer Ctrl+Shift+N did not create folder: $createdFolder"
    }

    Assert-CtrlZApproveCreateProof `
        -Context "real Explorer Ctrl+Shift+N create" `
        -FocusFolder $createRoot `
        -ExpectedCreatedPath $createdFolder `
        -ExpectedItem (Split-Path -Leaf $createdFolder) `
        -ScreenshotName "ctrl-z-dialog-create-approve.png"

    Assert-CtrlShiftZRedoCreateProof `
        -Context "real Explorer Ctrl+Shift+N create undo" `
        -FocusFolder $createRoot `
        -ExpectedCreatedPath $createdFolder `
        -ExpectedItem (Split-Path -Leaf $createdFolder) `
        -RejectScreenshotName "ctrl-shift-z-dialog-create-reject.png" `
        -ApproveScreenshotName "ctrl-shift-z-dialog-create-approve.png"

    Write-LiveLog "Proving Explorer multi-file Ctrl+C then Ctrl+V copy ownership."
    Invoke-ExplorerKeyboardCopyAllInFolderAndVerify -Folder $multiCopySourceRoot -ExpectedClipboardPaths @($multiCopySourceA, $multiCopySourceB)
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $multiCopyDestinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer multi-file Ctrl+V copy"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (-not (Test-Path -LiteralPath $multiCopyDestinationA) -or -not (Test-Path -LiteralPath $multiCopyDestinationB))) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $multiCopyDestinationA) -or -not (Test-Path -LiteralPath $multiCopyDestinationB)) {
        throw "Safe File Undo-owned Explorer multi-file Ctrl+V did not create copied files: $multiCopyDestinationA, $multiCopyDestinationB"
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer multi-file Ctrl+C/Ctrl+V copy" `
        -FocusFolder $multiCopyDestinationRoot `
        -ExpectedExistingPaths @($multiCopyDestinationA, $multiCopyDestinationB) `
        -ExpectedTitle "Undo copy?" `
        -ExpectedAction "Remove copied items" `
        -ExpectedItem "2 files" `
        -ForbiddenFullPath $multiCopyDestinationRoot `
        -ScreenshotName "ctrl-z-dialog-multi-copy.png"

    if (-not (Test-Path -LiteralPath $multiCopyDestinationA) -or -not (Test-Path -LiteralPath $multiCopyDestinationB)) {
        throw "Safe File Undo multi-file Ctrl+Z Reject removed one or more copied files."
    }

    if ($InitialCopyOnly) {
        Stop-LiveTray -Process $tray
        $passed = $true
        Write-LiveLog "Safe File Undo initial live Explorer copy/Ctrl+Z validation passed."
        return
    }

    Write-LiveLog "Proving Explorer multi-file Ctrl+X then Ctrl+V move ownership."
    Invoke-ExplorerKeyboardCutAllInFolderAndVerify -Folder $multiMoveSourceRoot -ExpectedClipboardPaths @($multiMoveSourceA, $multiMoveSourceB)
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $multiMoveDestinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer multi-file Ctrl+X then Ctrl+V"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (-not (Test-Path -LiteralPath $multiMoveDestinationA) -or -not (Test-Path -LiteralPath $multiMoveDestinationB))) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $multiMoveDestinationA) -or -not (Test-Path -LiteralPath $multiMoveDestinationB) -or (Test-Path -LiteralPath $multiMoveSourceA) -or (Test-Path -LiteralPath $multiMoveSourceB)) {
        throw "Safe File Undo-owned Explorer multi-file move did not move exactly from $multiMoveSourceRoot to $multiMoveDestinationRoot"
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer multi-file Ctrl+X/Ctrl+V move" `
        -FocusFolder $multiMoveDestinationRoot `
        -ExpectedExistingPaths @($multiMoveDestinationA, $multiMoveDestinationB) `
        -ExpectedAbsentPaths @($multiMoveSourceA, $multiMoveSourceB) `
        -ExpectedTitle "Undo move?" `
        -ExpectedAction "Move 2 items back" `
        -ExpectedItem "2 files" `
        -ForbiddenFullPath $multiMoveDestinationRoot `
        -ScreenshotName "ctrl-z-dialog-multi-move.png"

    Write-LiveLog "Proving Explorer multi-file Delete ownership."
    $multiDeleteWindow = Focus-ExplorerFolder -Folder $multiDeleteRoot
    Assert-ForegroundExplorerWindow -Window $multiDeleteWindow -Context "Explorer multi-file Delete"
    [System.Windows.Forms.SendKeys]::SendWait("^a")
    Start-Sleep -Milliseconds 500
    [SafeOpsOwnedInputNative]::SendDelete()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer multi-file Delete"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and ((Test-Path -LiteralPath $multiDeleteSourceA) -or (Test-Path -LiteralPath $multiDeleteSourceB))) {
        Start-Sleep -Milliseconds 250
    }

    if ((Test-Path -LiteralPath $multiDeleteSourceA) -or (Test-Path -LiteralPath $multiDeleteSourceB)) {
        throw "Safe File Undo-owned Explorer multi-file Delete did not remove both files."
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer multi-file Delete" `
        -FocusFolder $multiDeleteRoot `
        -ExpectedAbsentPaths @($multiDeleteSourceA, $multiDeleteSourceB) `
        -ExpectedTitle "Undo delete?" `
        -ExpectedAction "Restore deleted items" `
        -ExpectedItem "2 files" `
        -ForbiddenFullPath $multiDeleteRoot `
        -ScreenshotName "ctrl-z-dialog-multi-delete.png"

    Write-LiveLog "Proving Explorer multi-file F2 rename ownership."
    $multiRenameWindow = Focus-ExplorerFolder -Folder $multiRenameRoot
    Assert-ForegroundExplorerWindow -Window $multiRenameWindow -Context "Explorer multi-file F2 rename"
    [System.Windows.Forms.SendKeys]::SendWait("^a")
    Start-Sleep -Milliseconds 500
    [SafeOpsOwnedInputNative]::SendF2()
    Rename-ExplorerInlineSelection -NewName "multi-renamed.txt"
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer multi-file F2 rename commit"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (-not (Test-Path -LiteralPath $multiRenameDestinationA) -or -not (Test-Path -LiteralPath $multiRenameDestinationB))) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $multiRenameDestinationA) -or -not (Test-Path -LiteralPath $multiRenameDestinationB) -or (Test-Path -LiteralPath $multiRenameSourceA) -or (Test-Path -LiteralPath $multiRenameSourceB)) {
        throw "Safe File Undo-owned Explorer multi-file rename did not rename exactly to $multiRenameDestinationA and $multiRenameDestinationB"
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer multi-file F2 rename" `
        -FocusFolder $multiRenameRoot `
        -ExpectedExistingPaths @($multiRenameDestinationA, $multiRenameDestinationB) `
        -ExpectedAbsentPaths @($multiRenameSourceA, $multiRenameSourceB) `
        -ExpectedTitle "Undo rename?" `
        -ExpectedAction "Rename 2 items back" `
        -ExpectedItem "2 files" `
        -ForbiddenFullPath $multiRenameRoot `
        -ScreenshotName "ctrl-z-dialog-multi-rename.png"

    Write-LiveLog "Proving Explorer 30-file bulk F2 rename ownership."
    $stressRenameWindow = Focus-ExplorerFolder -Folder $stressRenameRoot
    Assert-ForegroundExplorerWindow -Window $stressRenameWindow -Context "Explorer 30-file bulk F2 rename"
    Select-ExplorerItemsByShellView -ExplorerWindow $stressRenameWindow -Paths $stressRenameSources
    [SafeOpsOwnedInputNative]::SendF2()
    Rename-ExplorerInlineSelection -NewName "stress-renamed.txt"
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer 30-file bulk F2 rename commit"

    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline -and (@($stressRenameDestinations | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    if (@($stressRenameDestinations | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0 -or
        @($stressRenameSources | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
        throw "Safe File Undo-owned Explorer 30-file bulk rename did not rename exactly under $stressRenameRoot"
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer 30-file bulk F2 rename" `
        -FocusFolder $stressRenameRoot `
        -ExpectedExistingPaths $stressRenameDestinations `
        -ExpectedAbsentPaths $stressRenameSources `
        -ExpectedTitle "Undo rename?" `
        -ExpectedAction "Rename 30 items back" `
        -ExpectedItem "30 files" `
        -ForbiddenFullPath $stressRenameRoot `
        -ScreenshotName "ctrl-z-dialog-stress-rename-30.png" `
        -MaxPromptSeconds 5.0

    Write-LiveLog "Proving repeated Explorer 8-file large Ctrl+X then Ctrl+V move ownership."
    Invoke-ExplorerKeyboardCutAllInFolderAndVerify -Folder $stressMoveSourceRootA -ExpectedClipboardPaths $stressMoveSourcesA
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $stressMoveDestinationRootA | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer first 8-file large Ctrl+X then Ctrl+V"

    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline -and (@($stressMoveDestinationsA | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    if (@($stressMoveDestinationsA | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0 -or
        @($stressMoveSourcesA | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
        throw "Safe File Undo-owned Explorer first 8-file large move did not move exactly from $stressMoveSourceRootA to $stressMoveDestinationRootA"
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer first 8-file large Ctrl+X/Ctrl+V move" `
        -FocusFolder $stressMoveDestinationRootA `
        -ExpectedExistingPaths $stressMoveDestinationsA `
        -ExpectedAbsentPaths $stressMoveSourcesA `
        -ExpectedTitle "Undo move?" `
        -ExpectedAction "Move 8 items back" `
        -ExpectedItem "8 files" `
        -ForbiddenFullPath $stressMoveDestinationRootA `
        -ScreenshotName "ctrl-z-dialog-stress-move-8-a.png"

    Write-LiveLog "Proving second repeated Explorer 8-file large Ctrl+X then Ctrl+V move ownership."
    Invoke-ExplorerKeyboardCutAllInFolderAndVerify -Folder $stressMoveSourceRootB -ExpectedClipboardPaths $stressMoveSourcesB
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $stressMoveDestinationRootB | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer second 8-file large Ctrl+X then Ctrl+V"

    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline -and (@($stressMoveDestinationsB | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    if (@($stressMoveDestinationsB | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0 -or
        @($stressMoveSourcesB | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
        throw "Safe File Undo-owned Explorer second 8-file large move did not move exactly from $stressMoveSourceRootB to $stressMoveDestinationRootB"
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer second 8-file large Ctrl+X/Ctrl+V move" `
        -FocusFolder $stressMoveDestinationRootB `
        -ExpectedExistingPaths $stressMoveDestinationsB `
        -ExpectedAbsentPaths $stressMoveSourcesB `
        -ExpectedTitle "Undo move?" `
        -ExpectedAction "Move 8 items back" `
        -ExpectedItem "8 files" `
        -ForbiddenFullPath $stressMoveDestinationRootB `
        -ScreenshotName "ctrl-z-dialog-stress-move-8-b.png"

    Write-LiveLog "Proving Explorer 30-file FLAC Ctrl+X then Ctrl+V move ownership."
    Invoke-ExplorerKeyboardCutAllInFolderAndVerify -Folder $stressMoveSourceRootThirty -ExpectedClipboardPaths $stressMoveSourcesThirty
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $stressMoveDestinationRootThirty | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer 30-file FLAC Ctrl+X then Ctrl+V"

    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline -and (@($stressMoveDestinationsThirty | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    if (@($stressMoveDestinationsThirty | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0 -or
        @($stressMoveSourcesThirty | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
        throw "Safe File Undo-owned Explorer 30-file FLAC move did not move exactly from $stressMoveSourceRootThirty to $stressMoveDestinationRootThirty"
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer 30-file FLAC Ctrl+X/Ctrl+V move" `
        -FocusFolder $stressMoveDestinationRootThirty `
        -ExpectedExistingPaths $stressMoveDestinationsThirty `
        -ExpectedAbsentPaths $stressMoveSourcesThirty `
        -ExpectedTitle "Undo move?" `
        -ExpectedAction "Move 30 items back" `
        -ExpectedItem "30 files" `
        -ForbiddenFullPath $stressMoveDestinationRootThirty `
        -ScreenshotName "ctrl-z-dialog-stress-move-30.png"

    Write-LiveLog "Proving Explorer 300-file mixed-type Ctrl+X then Ctrl+V move ownership without compounding latency."
    Invoke-ExplorerKeyboardCutAllInFolderAndVerify -Folder $stressMoveSourceRootMixedThreeHundred -ExpectedClipboardPaths $stressMoveSourcesMixedThreeHundred
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $stressMoveDestinationRootMixedThreeHundred | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer 300-file mixed-type Ctrl+X then Ctrl+V"

    $deadline = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $deadline -and (@($stressMoveDestinationsMixedThreeHundred | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    if (@($stressMoveDestinationsMixedThreeHundred | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0 -or
        @($stressMoveSourcesMixedThreeHundred | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
        throw "Safe File Undo-owned Explorer 300-file mixed-type move did not move exactly from $stressMoveSourceRootMixedThreeHundred to $stressMoveDestinationRootMixedThreeHundred"
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer 300-file mixed-type Ctrl+X/Ctrl+V move" `
        -FocusFolder $stressMoveDestinationRootMixedThreeHundred `
        -ExpectedExistingPaths $stressMoveDestinationsMixedThreeHundred `
        -ExpectedAbsentPaths $stressMoveSourcesMixedThreeHundred `
        -ExpectedTitle "Undo move?" `
        -ExpectedAction "Move 300 items back" `
        -ExpectedItem "300 files" `
        -ForbiddenFullPath $stressMoveDestinationRootMixedThreeHundred `
        -ScreenshotName "ctrl-z-dialog-stress-move-300-mixed-reject.png" `
        -MaxPromptSeconds 5.0

    Write-LiveLog "Proving 300-file mixed-type Ctrl+Z/Ctrl+Shift+Z ping-pong stress without stale/no-op/latency."
    for ($pingPongIndex = 0; $pingPongIndex -lt 10; $pingPongIndex++) {
        Assert-CtrlZApproveProofMultiMove `
            -Context ("300-file mixed ping-pong undo {0:D2}" -f $pingPongIndex) `
            -FocusFolder $stressMoveDestinationRootMixedThreeHundred `
            -ExpectedDestinationPaths $stressMoveDestinationsMixedThreeHundred `
            -ExpectedSourcePaths $stressMoveSourcesMixedThreeHundred `
            -ExpectedTitle "Undo move?" `
            -ExpectedAction "Move 300 items back" `
            -ExpectedItem "300 files" `
            -ForbiddenFullPath $stressMoveDestinationRootMixedThreeHundred `
            -ScreenshotName ("ctrl-z-dialog-stress-move-300-mixed-undo-{0:D2}.png" -f $pingPongIndex) `
            -MaxPromptSeconds 5.0

        Assert-CtrlShiftZRedoProofMultiMove `
            -Context ("300-file mixed ping-pong redo {0:D2}" -f $pingPongIndex) `
            -FocusFolder $stressMoveSourceRootMixedThreeHundred `
            -ExpectedDestinationPaths $stressMoveDestinationsMixedThreeHundred `
            -ExpectedSourcePaths $stressMoveSourcesMixedThreeHundred `
            -ExpectedTitle "Redo move?" `
            -ExpectedAction "Move again 300 items" `
            -ExpectedItem "300 files" `
            -ForbiddenFullPath $stressMoveDestinationRootMixedThreeHundred `
            -ScreenshotName ("ctrl-shift-z-dialog-stress-move-300-mixed-redo-{0:D2}.png" -f $pingPongIndex) `
            -MaxPromptSeconds 5.0
    }

    Close-TestExplorerWindows -Root $testRoot
    Start-Sleep -Milliseconds 1000

    if (-not $ManualFailureStressOnly) {
        Write-LiveLog "Proving 30 queued Explorer move histories followed by 30 consecutive Ctrl+Z Approve operations do not stale/no-op."
        $approveStressSetupIndex = 0
        foreach ($transaction in $approveStressTransactions) {
            $stressSetupStart = Get-Date
            Write-LiveLog ("Preparing consecutive approve stress move {0:D2}: source -> destination." -f $approveStressSetupIndex)
            Invoke-ExplorerKeyboardCutAllInFolderAndVerify -Folder $transaction.SourceFolder -ExpectedClipboardPaths $transaction.Sources
            Start-Sleep -Milliseconds 500
            Focus-ExplorerFolder -Folder $transaction.DestinationFolder -MaxSeconds 10 | Out-Null
            [SafeOpsOwnedInputNative]::SendCtrlV()
            Assert-NoAutomaticSafeOpsWindow -Context "Explorer consecutive approve stress Ctrl+X then Ctrl+V"

            $deadline = (Get-Date).AddSeconds(20)
            while ((Get-Date) -lt $deadline -and (@($transaction.Destinations | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0)) {
                Start-Sleep -Milliseconds 250
            }

            if (@($transaction.Destinations | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0 -or
                @($transaction.Sources | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
                throw "Safe File Undo-owned Explorer approve stress move did not move exactly from $($transaction.SourceFolder) to $($transaction.DestinationFolder)"
            }

            $stressSetupElapsed = [Math]::Round(((Get-Date) - $stressSetupStart).TotalSeconds, 2)
            if ($stressSetupElapsed -gt 15) {
                throw ("Consecutive approve stress setup move {0:D2} exceeded per-step budget: {1}s." -f $approveStressSetupIndex, $stressSetupElapsed)
            }

            Write-LiveLog ("Prepared consecutive approve stress move {0:D2} in {1}s." -f $approveStressSetupIndex, $stressSetupElapsed)
            $approveStressSetupIndex++
        }

        $approveStressIndex = 0
        for ($transactionIndex = $approveStressTransactions.Count - 1; $transactionIndex -ge 0; $transactionIndex--) {
            $transaction = $approveStressTransactions[$transactionIndex]
            Assert-CtrlZApproveProofMultiMove `
                -Context "consecutive approve stress item $approveStressIndex" `
                -FocusFolder $transaction.DestinationFolder `
                -ExpectedDestinationPaths $transaction.Destinations `
                -ExpectedSourcePaths $transaction.Sources `
                -ExpectedTitle "Undo move?" `
                -ExpectedAction $transaction.ExpectedAction `
                -ExpectedItem $transaction.ExpectedItem `
                -ForbiddenFullPath $transaction.DestinationFolder `
                -ScreenshotName ("ctrl-z-dialog-approve-stress-{0:D2}.png" -f $approveStressIndex)
            $approveStressIndex++
        }

        Write-LiveLog "Proving 30 alternating Explorer move then Ctrl+Z Approve cycles do not degrade or lose tracking."
        $alternatingStressIndex = 0
        foreach ($transaction in $alternatingStressTransactions) {
            $cycleStart = Get-Date
            Write-LiveLog ("Preparing alternating move/undo stress cycle {0:D2}." -f $alternatingStressIndex)
            if ($transaction.Sources.Count -eq 1) {
                Invoke-ExplorerKeyboardClipboardCommandAndVerify -Path $transaction.Sources[0] -CommandName "Cut"
            }
            else {
                Invoke-ExplorerKeyboardCutAllInFolderAndVerify -Folder $transaction.SourceFolder -ExpectedClipboardPaths $transaction.Sources
            }
            Start-Sleep -Milliseconds 500
            Focus-ExplorerFolder -Folder $transaction.DestinationFolder -MaxSeconds 10 | Out-Null
            [SafeOpsOwnedInputNative]::SendCtrlV()
            Assert-NoAutomaticSafeOpsWindow -Context "Explorer alternating move/undo Ctrl+X then Ctrl+V"

            $deadline = (Get-Date).AddSeconds(15)
            while ((Get-Date) -lt $deadline -and (@($transaction.Destinations | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0)) {
                Start-Sleep -Milliseconds 250
            }

            if (@($transaction.Destinations | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0 -or
                @($transaction.Sources | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
                throw "Safe File Undo-owned Explorer alternating stress move did not move exactly from $($transaction.SourceFolder) to $($transaction.DestinationFolder)"
            }

            Assert-CtrlZApproveProofMultiMove `
                -Context ("alternating move/undo stress cycle {0:D2}" -f $alternatingStressIndex) `
                -FocusFolder $transaction.DestinationFolder `
                -ExpectedDestinationPaths $transaction.Destinations `
                -ExpectedSourcePaths $transaction.Sources `
                -ExpectedTitle "Undo move?" `
                -ExpectedAction $transaction.ExpectedAction `
                -ExpectedItem $transaction.ExpectedItem `
                -ForbiddenFullPath $transaction.DestinationFolder `
                -ScreenshotName ("ctrl-z-dialog-alternating-stress-{0:D2}.png" -f $alternatingStressIndex)

            $cycleElapsed = [Math]::Round(((Get-Date) - $cycleStart).TotalSeconds, 2)
            if ($cycleElapsed -gt 20) {
                throw ("Alternating move/undo stress cycle {0:D2} exceeded per-cycle budget: {1}s." -f $alternatingStressIndex, $cycleElapsed)
            }

            Write-LiveLog ("Completed alternating move/undo stress cycle {0:D2} in {1}s." -f $alternatingStressIndex, $cycleElapsed)
            $alternatingStressIndex++
        }
    }

    Close-TestExplorerWindows -Root $testRoot
    Start-Sleep -Milliseconds 1000

    Write-LiveLog "Proving Explorer 29-file Ctrl+C then Ctrl+V copy ownership."
    Invoke-ExplorerKeyboardCopyAllInFolderAndVerify -Folder $stressCopySourceRoot -ExpectedClipboardPaths $stressCopySources
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $stressCopyDestinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer 29-file Ctrl+V copy"

    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline -and (@($stressCopyDestinations | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    if (@($stressCopyDestinations | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0) {
        throw "Safe File Undo-owned Explorer 29-file Ctrl+V did not create all copied files under $stressCopyDestinationRoot"
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer 29-file Ctrl+C/Ctrl+V copy" `
        -FocusFolder $stressCopyDestinationRoot `
        -ExpectedExistingPaths $stressCopyDestinations `
        -ExpectedTitle "Undo copy?" `
        -ExpectedAction "Remove copied items" `
        -ExpectedItem "29 files" `
        -ForbiddenFullPath $stressCopyDestinationRoot `
        -ScreenshotName "ctrl-z-dialog-stress-copy-29.png"

    Write-LiveLog "Proving Explorer 8-file large Delete ownership after repeated stress operations."
    $stressDeleteWindow = Focus-ExplorerFolder -Folder $stressDeleteRoot
    Assert-ForegroundExplorerWindow -Window $stressDeleteWindow -Context "Explorer 8-file large Delete"
    Select-ExplorerItemsByShellView -ExplorerWindow $stressDeleteWindow -Paths $stressDeleteSources
    [SafeOpsOwnedInputNative]::SendDelete()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer 8-file large Delete"

    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline -and (@($stressDeleteSources | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    if (@($stressDeleteSources | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
        throw "Safe File Undo-owned Explorer 8-file large Delete did not remove all files."
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer 8-file large Delete" `
        -FocusFolder $stressDeleteRoot `
        -ExpectedAbsentPaths $stressDeleteSources `
        -ExpectedTitle "Undo delete?" `
        -ExpectedAction "Restore deleted items" `
        -ExpectedItem "8 files" `
        -ForbiddenFullPath $stressDeleteRoot `
        -ScreenshotName "ctrl-z-dialog-stress-delete-8.png"

    Write-LiveLog "Proving Explorer 10-file small Delete ownership."
    $smallDeleteTenWindow = Focus-ExplorerFolder -Folder $smallDeleteTenRoot
    Assert-ForegroundExplorerWindow -Window $smallDeleteTenWindow -Context "Explorer 10-file small Delete"
    Select-ExplorerItemsByShellView -ExplorerWindow $smallDeleteTenWindow -Paths $smallDeleteTenSources
    [SafeOpsOwnedInputNative]::SendDelete()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer 10-file small Delete"

    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline -and (@($smallDeleteTenSources | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0)) {
        Start-Sleep -Milliseconds 250
    }

    if (@($smallDeleteTenSources | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
        throw "Safe File Undo-owned Explorer 10-file small Delete did not remove all files."
    }

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer 10-file small Delete" `
        -FocusFolder $smallDeleteTenRoot `
        -ExpectedAbsentPaths $smallDeleteTenSources `
        -ExpectedTitle "Undo delete?" `
        -ExpectedAction "Restore deleted items" `
        -ExpectedItem "10 files" `
        -ForbiddenFullPath $smallDeleteTenRoot `
        -ScreenshotName "ctrl-z-dialog-delete-10-small.png"

    Write-LiveLog "Proving Explorer large recycle-eligible Delete ownership."
    Invoke-ExplorerKeyboardDeleteAndVerify -Path $largeRecycleDeleteSource -Context "Explorer large recycle-eligible Delete"

    Assert-CtrlZRejectProofMulti `
        -Context "real Explorer large recycle-eligible Delete" `
        -FocusFolder $largeRecycleDeleteRoot `
        -ExpectedAbsentPaths @($largeRecycleDeleteSource) `
        -ExpectedTitle "Undo delete?" `
        -ExpectedAction "Restore deleted item" `
        -ExpectedItem (Split-Path -Leaf $largeRecycleDeleteSource) `
        -ForbiddenFullPath $largeRecycleDeleteSource `
        -ScreenshotName "ctrl-z-dialog-large-recycle-delete.png"

    Write-LiveLog "Proving Explorer sparse 4 GiB video Ctrl+X then Ctrl+V move ownership."
    Invoke-ExplorerKeyboardClipboardCommandAndVerify -Path $largeVideoSource -CommandName "Cut"
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $largeVideoDestinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer sparse 4 GiB video move"

    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $largeVideoDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $largeVideoDestination) -or (Test-Path -LiteralPath $largeVideoSource)) {
        throw "Safe File Undo-owned Explorer sparse 4 GiB video move did not move exactly from $largeVideoSource to $largeVideoDestination"
    }

    if ((Get-Item -LiteralPath $largeVideoDestination).Length -ne (4L * 1024 * 1024 * 1024)) {
        throw "Sparse 4 GiB video destination does not report the expected size."
    }

    Assert-CtrlZRejectProof `
        -Context "real Explorer sparse 4 GiB video Ctrl+X/Ctrl+V move" `
        -FocusFolder $largeVideoDestinationRoot `
        -ExpectedExistingPath $largeVideoDestination `
        -ExpectedAbsentPath $largeVideoSource `
        -ExpectedTitle "Undo move?" `
        -ExpectedAction "Move back" `
        -ExpectedItem (Split-Path -Leaf $largeVideoDestination) `
        -ForbiddenFullPath $largeVideoDestination `
        -ScreenshotName "ctrl-z-dialog-large-video-move.png"

    Write-LiveLog "Proving sandbox drive-letter whole-folder Ctrl+X then Ctrl+V move ownership with Approve."
    $crossVolumeDestinationRoot = New-TestVhdDriveRoot -Root $testRoot
    $crossVolumeFolderDestination = Join-Path $crossVolumeDestinationRoot (Split-Path -Leaf $crossVolumeFolderSource)
    Invoke-ExplorerKeyboardClipboardCommandAndVerify -Path $crossVolumeFolderSource -CommandName "Cut"
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $crossVolumeDestinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer sandbox drive-letter whole-folder Ctrl+X then Ctrl+V move"
    Assert-NoNativeExplorerInterruptedAction -Context "Explorer sandbox drive-letter whole-folder Ctrl+X then Ctrl+V move"

    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $crossVolumeFolderDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $crossVolumeFolderDestination) -or (Test-Path -LiteralPath $crossVolumeFolderSource)) {
        throw "Safe File Undo-owned Explorer sandbox drive-letter whole-folder move did not move exactly from $crossVolumeFolderSource to $crossVolumeFolderDestination"
    }

    Assert-CtrlZApproveProofMultiMove `
        -Context "real Explorer sandbox drive-letter whole-folder Ctrl+X/Ctrl+V move" `
        -FocusFolder $crossVolumeDestinationRoot `
        -ExpectedDestinationPaths @($crossVolumeFolderDestination) `
        -ExpectedSourcePaths @($crossVolumeFolderSource) `
        -ExpectedTitle "Undo move?" `
        -ExpectedAction "Move back" `
        -ExpectedItem (Split-Path -Leaf $crossVolumeFolderDestination) `
        -ForbiddenFullPath $crossVolumeFolderDestination `
        -ScreenshotName "ctrl-z-dialog-drive-letter-folder-move-approve.png"

    if ($ManualFailureStressOnly) {
        Stop-LiveTray -Process $tray
        $passed = $true
        Write-LiveLog "Safe File Undo manual-failure stress validation passed."
        return
    }

    Write-LiveLog "Proving Explorer sparse 4 GiB video permanent-delete prompt is handled without hanging."
    $largeDeleteWindow = Focus-ExplorerSelection -Path $largeDeleteSource
    Assert-ForegroundExplorerWindow -Window $largeDeleteWindow -Context "Explorer sparse 4 GiB video permanent-delete prompt"
    [SafeOpsOwnedInputNative]::SendDelete()
    if (-not (Invoke-NativeExplorerTooBigDeleteIfPrompted -Context "Explorer sparse 4 GiB video Delete" -Choice "Yes")) {
        throw "Explorer sparse 4 GiB video Delete did not show the expected native too-big-to-recycle prompt."
    }

    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $largeDeleteSource)) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $largeDeleteSource) {
        throw "Approving native permanent-delete prompt did not remove the sparse 4 GiB video: $largeDeleteSource"
    }

    Write-LiveLog "Proving Explorer Ctrl+C then Ctrl+V copy ownership for Approve."
    Invoke-ExplorerKeyboardClipboardCommandAndVerify -Path $approveCopySource -CommandName "Copy"
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer Ctrl+V approve copy"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $approveCopyDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $approveCopyDestination)) {
        throw "Safe File Undo-owned Explorer Ctrl+V did not create approve copied file: $approveCopyDestination"
    }

    Assert-CtrlZApproveProof `
        -Context "real Explorer Ctrl+C/Ctrl+V copy" `
        -FocusFolder $destinationRoot `
        -ExpectedExistingPath $approveCopyDestination `
        -ExpectedSourcePath $approveCopySource `
        -ExpectedTitle "Undo copy?" `
        -ExpectedAction "Remove copied file" `
        -ExpectedItem (Split-Path -Leaf $approveCopyDestination) `
        -ForbiddenFullPath $approveCopyDestination `
        -ScreenshotName "ctrl-z-dialog-copy-approve.png"

    Assert-CtrlShiftZRedoProof `
        -Context "real Explorer Ctrl+C/Ctrl+V copy undo" `
        -FocusFolder $destinationRoot `
        -ExpectedRestoredPath $approveCopyDestination `
        -ExpectedSourcePath $approveCopySource `
        -ExpectedTitle "Redo copy?" `
        -ExpectedAction "Copy again" `
        -ExpectedItem (Split-Path -Leaf $approveCopyDestination) `
        -ForbiddenFullPath $approveCopyDestination `
        -RejectScreenshotName "ctrl-shift-z-dialog-copy-reject.png" `
        -ApproveScreenshotName "ctrl-shift-z-dialog-copy-approve.png"

    Write-LiveLog "Proving Explorer Ctrl+C then Ctrl+V overwrite ownership."
    Invoke-ExplorerKeyboardClipboardCommandAndVerify -Path $overwriteSource -CommandName "Copy"
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer Ctrl+V overwrite"
    [void](Invoke-NativeExplorerReplaceIfPrompted -Context "Explorer Ctrl+V overwrite")

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and ((Get-Content -LiteralPath $overwriteDestination -ErrorAction SilentlyContinue) -ne "Safe File Undo live owned input overwrite replacement")) {
        Start-Sleep -Milliseconds 250
    }

    if ((Get-Content -LiteralPath $overwriteDestination -ErrorAction SilentlyContinue) -ne "Safe File Undo live owned input overwrite replacement") {
        throw "Safe File Undo-owned Explorer overwrite did not replace destination content: $overwriteDestination"
    }

    Write-LiveLog "Proving Explorer context-menu Copy then Paste ownership."
    $contextSourceWindow = Focus-ExplorerSelection -Path $contextSource
    Invoke-ExplorerContextMenuCommandAndVerifyClipboard -ExplorerWindow $contextSourceWindow -CommandName "Copy" -ItemName (Split-Path -Leaf $contextSource) -ExpectedClipboardPath $contextSource
    Start-Sleep -Milliseconds 750

    $contextDestinationWindow = Focus-ExplorerFolder -Folder $contextDestinationRoot
    Assert-ForegroundExplorerWindow -Window $contextDestinationWindow -Context "Explorer context-menu copy paste destination"
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer context-menu paste"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $contextDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $contextDestination)) {
        throw "Safe File Undo-owned Explorer context-menu copy/paste did not create $contextDestination"
    }

    Write-LiveLog "Proving Explorer context-menu Cut then Paste ownership."
    $contextCutSourceWindow = Focus-ExplorerSelection -Path $contextCutSource
    Invoke-ExplorerContextMenuCommandAndVerifyClipboard -ExplorerWindow $contextCutSourceWindow -CommandName "Cut" -ItemName (Split-Path -Leaf $contextCutSource) -ExpectedClipboardPath $contextCutSource
    Start-Sleep -Milliseconds 750

    $contextDestinationWindow = Focus-ExplorerFolder -Folder $contextDestinationRoot
    Assert-ForegroundExplorerWindow -Window $contextDestinationWindow -Context "Explorer context-menu cut paste destination"
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer context-menu cut paste"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $contextCutDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $contextCutDestination) -or (Test-Path -LiteralPath $contextCutSource)) {
        throw "Safe File Undo-owned Explorer context-menu cut/paste did not move exactly from $contextCutSource to $contextCutDestination"
    }

    Write-LiveLog "Proving Explorer context-menu Delete ownership."
    $contextDeleteWindow = Focus-ExplorerSelection -Path $contextDeleteSource
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextDeleteWindow -CommandName "Delete" -ItemName (Split-Path -Leaf $contextDeleteSource)
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer context-menu delete"

    $deadline = (Get-Date).AddSeconds(6)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $contextDeleteSource)) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $contextDeleteSource) {
        Write-LiveLog "Explorer context-menu Delete did not remove the selected item; falling back to selected-item Delete key path."
        $contextDeleteWindow = Focus-ExplorerSelection -Path $contextDeleteSource
        Assert-ForegroundExplorerWindow -Window $contextDeleteWindow -Context "Explorer context-menu delete fallback"
        [SafeOpsOwnedInputNative]::SendDelete()
        Assert-NoAutomaticSafeOpsWindow -Context "Explorer context-menu delete fallback"
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $contextDeleteSource)) {
            Start-Sleep -Milliseconds 250
        }
    }

    if (Test-Path -LiteralPath $contextDeleteSource) {
        throw "Safe File Undo-owned Explorer context-menu Delete did not remove $contextDeleteSource"
    }

    Write-LiveLog "Proving Explorer context-menu Rename ownership."
    $contextRenameWindow = Focus-ExplorerSelection -Path $contextRenameSource
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextRenameWindow -CommandName "Rename" -ItemName (Split-Path -Leaf $contextRenameSource)
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer context-menu rename start"
    try {
        Rename-ExplorerInlineSelection -NewName (Split-Path -Leaf $contextRenameDestination) -ExpectedCurrentName (Split-Path -Leaf $contextRenameSource)
    }
    catch {
        Write-LiveLog "Explorer context-menu Rename mouse path did not focus inline edit: $($_.Exception.Message)"
        Start-Sleep -Milliseconds 250
        $contextRenameWindow = Focus-ExplorerSelection -Path $contextRenameSource
        Invoke-ExplorerContextMenuKeyboardCommand -ExplorerWindow $contextRenameWindow -CommandName "Rename"
        Assert-NoAutomaticSafeOpsWindow -Context "Explorer keyboard context-menu rename start"
        Rename-ExplorerInlineSelection -NewName (Split-Path -Leaf $contextRenameDestination) -ExpectedCurrentName (Split-Path -Leaf $contextRenameSource)
    }
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer context-menu rename commit"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $contextRenameDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $contextRenameDestination) -or (Test-Path -LiteralPath $contextRenameSource)) {
        throw "Safe File Undo-owned Explorer context-menu Rename did not rename exactly from $contextRenameSource to $contextRenameDestination"
    }

    Close-TestExplorerWindows -Root $testRoot
    Start-Sleep -Milliseconds 1000

    Write-LiveLog "Proving Explorer command-bar Copy then Paste ownership."
    Invoke-ExplorerCommandButtonAndVerifyClipboard -Path $commandCopySource -CommandName "Copy" -ExpectedClipboardPath $commandCopySource
    Start-Sleep -Milliseconds 750

    $commandDestinationWindow = Focus-ExplorerFolder -Folder $destinationRoot
    Invoke-ExplorerCommandButton -ExplorerWindow $commandDestinationWindow -CommandName "Paste"
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer command-bar paste"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $commandCopyDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $commandCopyDestination)) {
        throw "Safe File Undo-owned Explorer command-bar Copy/Paste did not create $commandCopyDestination"
    }

    Close-TestExplorerWindows -Root $testRoot
    Start-Sleep -Milliseconds 1000

    Write-LiveLog "Proving Explorer command-bar Cut then Paste ownership."
    Invoke-ExplorerCommandButtonAndVerifyClipboard -Path $commandCutSource -CommandName "Cut" -ExpectedClipboardPath $commandCutSource
    Start-Sleep -Milliseconds 750

    $commandDestinationWindow = Focus-ExplorerFolder -Folder $destinationRoot
    Invoke-ExplorerCommandButton -ExplorerWindow $commandDestinationWindow -CommandName "Paste"
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer command-bar cut paste"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $commandCutDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $commandCutDestination) -or (Test-Path -LiteralPath $commandCutSource)) {
        throw "Safe File Undo-owned Explorer command-bar Cut/Paste did not move exactly from $commandCutSource to $commandCutDestination"
    }

    Close-TestExplorerWindows -Root $testRoot
    Start-Sleep -Milliseconds 1000

    Write-LiveLog "Proving Explorer command-bar Delete ownership."
    Invoke-ExplorerCommandDeleteAndVerify -Path $commandDeleteSource -Context "Explorer command-bar Delete"

    Close-TestExplorerWindows -Root $testRoot
    Start-Sleep -Milliseconds 1000

    Write-LiveLog "Proving Explorer command-bar Rename ownership."
    Invoke-ExplorerCommandRenameAndVerifyStart -Path $commandRenameSource -Context "Explorer command-bar rename start"
    Rename-ExplorerInlineSelection -NewName (Split-Path -Leaf $commandRenameDestination)
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer command-bar rename commit"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $commandRenameDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $commandRenameDestination) -or (Test-Path -LiteralPath $commandRenameSource)) {
        throw "Safe File Undo-owned Explorer command-bar Rename did not rename exactly from $commandRenameSource to $commandRenameDestination"
    }

    Close-TestExplorerWindows -Root $testRoot
    Start-Sleep -Milliseconds 1000

    Write-LiveLog "Proving Explorer drag/drop ownership."
    $dragSourceWindow = Focus-ExplorerSelection -Path $dragSource
    Set-WindowRectangle -Window $dragSourceWindow -X 30 -Y 90 -Width 580 -Height 560
    Set-WindowsByTitleRectangle -Title "DragSource - File Explorer" -X 30 -Y 90 -Width 580 -Height 560

    $dragDestinationWindow = Focus-ExplorerFolder -Folder $dragDestinationRoot -NoReuse
    Set-WindowRectangle -Window $dragDestinationWindow -X 650 -Y 90 -Width 430 -Height 560
    Set-WindowsByTitleRectangle -Title "DragDestination - File Explorer" -X 650 -Y 90 -Width 430 -Height 560

    [void][SafeOpsOwnedInputNative]::ForceForegroundWindow($dragSourceWindow)
    Start-Sleep -Milliseconds 500
    Set-WindowsByTitleRectangle -Title "DragSource - File Explorer" -X 30 -Y 90 -Width 580 -Height 560

    $dragSourceRootElement = Get-AutomationElementFromHandleWithRetry -Window $dragSourceWindow -Context "Explorer drag source"
    $dragSourceElement = Find-DescendantByName -Root $dragSourceRootElement -Name (Split-Path -Leaf $dragSource)
    if ($dragSourceElement -eq $null) {
        $dragSourceRootElement = Get-AutomationElementFromHandleWithRetry -Window $dragSourceWindow -Context "Explorer drag source retry"
        $dragSourceElement = Find-DescendantByName -Root $dragSourceRootElement -Name ([System.IO.Path]::GetFileNameWithoutExtension($dragSource))
    }

    if ($dragSourceElement -eq $null) {
        throw "Could not find Explorer drag source element for $dragSource"
    }

    $dragDestinationElement = Get-AutomationElementFromHandleWithRetry -Window $dragDestinationWindow -Context "Explorer drag destination"
    Write-LiveLog "Drag source rectangle: $($dragSourceElement.Current.BoundingRectangle)"
    Write-LiveLog "Drag destination rectangle: $($dragDestinationElement.Current.BoundingRectangle)"
    Drag-ElementCenterToElementCenter -Source $dragSourceElement -Destination $dragDestinationElement
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer drag/drop"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $dragDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $dragDestination) -or (Test-Path -LiteralPath $dragSource)) {
        throw "Safe File Undo-owned Explorer drag/drop did not move exactly from $dragSource to $dragDestination"
    }

    Write-LiveLog "Proving Explorer Ctrl+X then Ctrl+V move ownership."
    Invoke-ExplorerKeyboardClipboardCommandAndVerify -Path $moveSource -CommandName "Cut"
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer Ctrl+X then Ctrl+V"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $moveDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $moveDestination) -or (Test-Path -LiteralPath $moveSource)) {
        throw "Safe File Undo-owned Explorer move did not move exactly from $moveSource to $moveDestination"
    }

    Write-LiveLog "Proving Explorer Delete ownership."
    Invoke-ExplorerKeyboardDeleteAndVerify -Path $deleteSource -Context "Explorer Delete"

    Write-LiveLog "Proving Explorer F2 rename ownership."
    Start-ExplorerF2RenameAndVerify -Path $renameSource -Context "Explorer F2 rename start"
    Rename-ExplorerInlineSelection -NewName (Split-Path -Leaf $renameDestination) -ExpectedCurrentName (Split-Path -Leaf $renameSource)
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer F2 rename commit"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $renameDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $renameDestination) -or (Test-Path -LiteralPath $renameSource)) {
        throw "Safe File Undo-owned Explorer rename did not rename exactly from $renameSource to $renameDestination"
    }

    Write-LiveLog "Proving Explorer slow-click inline rename ownership."
    $inlineRenameWindow = Focus-ExplorerSelection -Path $inlineRenameSource
    $inlineRenameElement = Find-DescendantByName -Root ([System.Windows.Automation.AutomationElement]::FromHandle($inlineRenameWindow)) -Name (Split-Path -Leaf $inlineRenameSource)
    if ($inlineRenameElement -eq $null) {
        $inlineRenameElement = Find-DescendantByName -Root ([System.Windows.Automation.AutomationElement]::FromHandle($inlineRenameWindow)) -Name ([System.IO.Path]::GetFileNameWithoutExtension($inlineRenameSource))
    }

    if ($inlineRenameElement -eq $null) {
        throw "Could not find Explorer inline rename source element for $inlineRenameSource"
    }

    Click-ElementFilenameLabel -Element $inlineRenameElement
    Start-Sleep -Milliseconds 1400
    Click-ElementFilenameLabel -Element $inlineRenameElement

    Assert-NoAutomaticSafeOpsWindow -Context "Explorer slow-click rename start"
    Rename-ExplorerInlineSelection -NewName (Split-Path -Leaf $inlineRenameDestination) -ExpectedCurrentName (Split-Path -Leaf $inlineRenameSource)
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer slow-click rename commit"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $inlineRenameDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $inlineRenameDestination) -or (Test-Path -LiteralPath $inlineRenameSource)) {
        throw "Safe File Undo-owned Explorer inline rename did not rename exactly from $inlineRenameSource to $inlineRenameDestination"
    }

    Write-LiveLog "Proving Explorer folder Copy ownership."
    Invoke-ExplorerKeyboardClipboardCommandAndVerify -Path $folderCopySource -CommandName "Copy"
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer folder copy"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath (Join-Path $folderCopyDestination "payload.txt"))) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath (Join-Path $folderCopyDestination "payload.txt"))) {
        throw "Safe File Undo-owned Explorer folder copy did not copy exactly from $folderCopySource to $folderCopyDestination"
    }

    Write-LiveLog "Proving Explorer folder Move ownership."
    Invoke-ExplorerKeyboardClipboardCommandAndVerify -Path $folderMoveSource -CommandName "Cut"
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer folder move"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath (Join-Path $folderMoveDestination "payload.txt"))) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath (Join-Path $folderMoveDestination "payload.txt")) -or (Test-Path -LiteralPath $folderMoveSource)) {
        throw "Safe File Undo-owned Explorer folder move did not move exactly from $folderMoveSource to $folderMoveDestination"
    }

    Write-LiveLog "Proving Explorer folder Delete ownership."
    Invoke-ExplorerKeyboardDeleteAndVerify -Path $folderDeleteSource -Context "Explorer folder Delete"

    Write-LiveLog "Proving Explorer folder F2 rename ownership."
    Start-ExplorerF2RenameAndVerify -Path $folderRenameSource -Context "Explorer folder F2 rename start"
    Rename-ExplorerInlineSelection -NewName (Split-Path -Leaf $folderRenameDestination) -ExpectedCurrentName (Split-Path -Leaf $folderRenameSource)
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer folder F2 rename commit"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath (Join-Path $folderRenameDestination "payload.txt"))) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath (Join-Path $folderRenameDestination "payload.txt")) -or (Test-Path -LiteralPath $folderRenameSource)) {
        throw "Safe File Undo-owned Explorer folder rename did not rename exactly from $folderRenameSource to $folderRenameDestination"
    }

    Assert-CtrlZRejectProof `
        -Context "normal owned Explorer operations" `
        -FocusFolder $sourceRoot `
        -ExpectedExistingPath $folderRenameDestination `
        -ExpectedAbsentPath $folderRenameSource `
        -ExpectedTitle "Undo rename?" `
        -ExpectedAction "Rename back" `
        -ExpectedItem (Split-Path -Leaf $folderRenameDestination) `
        -ForbiddenFullPath $folderRenameDestination `
        -ScreenshotName "ctrl-z-dialog.png"

    Stop-LiveTray -Process $tray

    Write-LiveLog "Checking Safe File Undo history."
    $history = Invoke-SafeOpsHistoryWithRetry -Exe $safeOpsExe -AppDataRoot $appDataRoot -InstanceSuffix $instanceSuffix
    foreach ($operation in @("Copy", "Move", "Delete", "Rename")) {
        if ($history -notmatch $operation) {
            throw "Safe File Undo history did not show $operation. History: $history"
        }
    }

    $historyEntryCount = ([regex]::Matches($history, "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\s*\|", [System.Text.RegularExpressions.RegexOptions]::Multiline)).Count
    if ($historyEntryCount -gt 25) {
        throw "Safe File Undo history exceeded the 25-entry rolling cap. Count=$historyEntryCount History: $history"
    }

    if ($history -notmatch [regex]::Escape((Split-Path -Leaf $folderRenameDestination))) {
        throw "Safe File Undo history did not show the latest folder rename target. History: $history"
    }

    $undoAvailableCount = ([regex]::Matches($history, "Undo:\s*Available")).Count
    if ($undoAvailableCount -lt 10) {
        throw "Safe File Undo history did not show undo available for all ten operations. History: $history"
    }

    $passed = $true
    Write-LiveLog "Safe File Undo live Explorer owned-input validation passed."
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
    Close-TestExplorerWindows -Root $testRoot
    Start-Sleep -Milliseconds 500

    if (-not [string]::IsNullOrWhiteSpace($externalLogRoot)) {
        try {
            New-Item -ItemType Directory -Path $externalLogRoot -Force | Out-Null
            if (Test-Path -LiteralPath $logPath) {
                Copy-Item -LiteralPath $logPath -Destination (Join-Path $externalLogRoot "live-owned-input.log") -Force -ErrorAction SilentlyContinue
            }
            if (Test-Path -LiteralPath $tracePath) {
                Copy-Item -LiteralPath $tracePath -Destination (Join-Path $externalLogRoot "owned-input-trace.log") -Force -ErrorAction SilentlyContinue
            }
            if (Test-Path -LiteralPath $ctrlZTracePath) {
                Copy-Item -LiteralPath $ctrlZTracePath -Destination (Join-Path $externalLogRoot "ctrlz-trace.log") -Force -ErrorAction SilentlyContinue
            }
            foreach ($ctrlZScreenshot in Get-ChildItem -LiteralPath $testRoot -Filter "*ctrl*z-dialog*.png" -File -ErrorAction SilentlyContinue) {
                Copy-Item -LiteralPath $ctrlZScreenshot.FullName -Destination (Join-Path $externalLogRoot $ctrlZScreenshot.Name) -Force -ErrorAction SilentlyContinue
            }
            if ($passed) {
                Set-Content -LiteralPath (Join-Path $externalLogRoot "owned-input-live.pass") -Value ([DateTimeOffset]::Now.ToString("O"))
            }
        }
        catch {
        }
    }

    if ($passed -and (Test-Path -LiteralPath $testRoot)) {
        $removed = $false
        for ($attempt = 0; $attempt -lt 8 -and -not $removed; $attempt++) {
            try {
                Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction Stop
                $removed = $true
            }
            catch {
                Start-Sleep -Milliseconds 500
            }
        }

        if (-not $removed) {
            Write-Warning "Live owned-input validation passed, but cleanup could not remove test root: $testRoot"
        }
    }
    elseif (-not $passed) {
        Write-Warning "Preserving failed live owned-input test root: $testRoot"
    }
}
