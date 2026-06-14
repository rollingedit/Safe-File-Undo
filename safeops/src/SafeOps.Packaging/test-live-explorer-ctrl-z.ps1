[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\Safe File Undo-win-x64"
)

$ErrorActionPreference = "Stop"

Write-Warning "This test validates only the Ctrl+Z prompt for a pre-existing Safe File Undo-owned transaction. It does not prove ownership of ordinary File Explorer copy/move/rename/delete/replace operations."

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$packageRootPath = if ([System.IO.Path]::IsPathRooted($PackageRoot)) {
    Resolve-Path $PackageRoot
}
else {
    Resolve-Path (Join-Path $repoRoot $PackageRoot)
}

$safeOpsExe = Join-Path $packageRootPath "Safe File Undo.exe"
if (-not (Test-Path -LiteralPath $safeOpsExe)) {
    throw "Safe File Undo.exe was not found: $safeOpsExe"
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class SafeOpsLiveCtrlZNative
{
    private const int InputKeyboard = 1;
    private const ushort VirtualKeyControl = 0x11;
    private const ushort VirtualKeyZ = 0x5A;
    private const uint KeyEventFKeyUp = 0x0002;

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public static int SendCtrlZ()
    {
        keybd_event((byte)VirtualKeyControl, 0, 0, UIntPtr.Zero);
        keybd_event((byte)VirtualKeyZ, 0, 0, UIntPtr.Zero);
        keybd_event((byte)VirtualKeyZ, 0, KeyEventFKeyUp, UIntPtr.Zero);
        keybd_event((byte)VirtualKeyControl, 0, KeyEventFKeyUp, UIntPtr.Zero);
        return 4;
    }

    public static bool ForceForegroundWindow(IntPtr hWnd)
    {
        IntPtr foreground = GetForegroundWindow();
        uint foregroundProcessId;
        uint targetProcessId;
        uint foregroundThread = GetWindowThreadProcessId(foreground, out foregroundProcessId);
        uint targetThread = GetWindowThreadProcessId(hWnd, out targetProcessId);
        uint currentThread = GetCurrentThreadId();
        bool attachedForeground = false;
        bool attachedTarget = false;
        try
        {
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attachedForeground = AttachThreadInput(currentThread, foregroundThread, true);
            }

            if (targetThread != 0 && targetThread != currentThread)
            {
                attachedTarget = AttachThreadInput(currentThread, targetThread, true);
            }

            ShowWindow(hWnd, 9);
            BringWindowToTop(hWnd);
            SetForegroundWindow(hWnd);
            SetFocus(hWnd);
            return IsWindowOrRootForeground(hWnd);
        }
        finally
        {
            if (attachedTarget)
            {
                AttachThreadInput(currentThread, targetThread, false);
            }

            if (attachedForeground)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    public static bool IsWindowOrRootForeground(IntPtr hWnd)
    {
        IntPtr foreground = GetForegroundWindow();
        return foreground == hWnd || GetAncestor(foreground, 2) == hWnd;
    }

    private static INPUT KeyboardInput(ushort virtualKey, uint flags)
    {
        return new INPUT
        {
            type = InputKeyboard,
            u = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = virtualKey,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero
                }
            }
        };
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUT
    {
        [FieldOffset(0)]
        public int type;

        [FieldOffset(8)]
        public INPUTUNION u;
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
}
"@

function Invoke-SafeOpsWithEnvironment {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments,

        [Parameter(Mandatory)]
        [string]$AppDataRoot
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new($safeOpsExe)
    $start.WorkingDirectory = Split-Path -Parent $safeOpsExe
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.CreateNoWindow = $true
    $start.EnvironmentVariables["SAFEOPS_APPDATA_ROOT"] = $AppDataRoot
    $start.Arguments = Join-Arguments $Arguments

    $process = [System.Diagnostics.Process]::Start($start)
    $output = $process.StandardOutput.ReadToEnd()
    $errorText = $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) {
        throw "Safe File Undo command failed with exit code $($process.ExitCode): $($Arguments -join ' ')`n$output`n$errorText"
    }

    return $output
}

function Start-SafeOpsTray {
    param(
        [Parameter(Mandatory)]
        [string]$AppDataRoot,

        [Parameter(Mandatory)]
        [string]$TracePath
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new($safeOpsExe)
    $start.WorkingDirectory = Split-Path -Parent $safeOpsExe
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.EnvironmentVariables["SAFEOPS_APPDATA_ROOT"] = $AppDataRoot
    $start.EnvironmentVariables["SAFEOPS_CTRLZ_TRACE"] = $TracePath
    $start.Arguments = Join-Arguments @("--ui", "--tray-ui")
    return [System.Diagnostics.Process]::Start($start)
}

function Wait-ForSafeOpsDesktopProcess {
    param([int]$TimeoutSeconds = 15)

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $process = Get-Process "Safe File Undo.Desktop",SafeOps.Desktop -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($null -ne $process) {
            return $process
        }

        Start-Sleep -Milliseconds 250
    }

    return $null
}

function Join-Arguments {
    param([string[]]$Arguments)

    $quoted = foreach ($argument in $Arguments) {
        if ($argument.IndexOfAny([char[]]" `t`r`n`"") -lt 0) {
            $argument
        }
        else {
            '"' + $argument.Replace('\', '\\').Replace('"', '\"') + '"'
        }
    }

    return ($quoted -join " ")
}

function Get-WindowText {
    param([IntPtr]$Window)

    $builder = [System.Text.StringBuilder]::new(512)
    [void][SafeOpsLiveCtrlZNative]::GetWindowText($Window, $builder, $builder.Capacity)
    return $builder.ToString()
}

function Get-WindowClass {
    param([IntPtr]$Window)

    $builder = [System.Text.StringBuilder]::new(256)
    [void][SafeOpsLiveCtrlZNative]::GetClassName($Window, $builder, $builder.Capacity)
    return $builder.ToString()
}

function Find-TopLevelWindow {
    param(
        [Parameter(Mandatory)]
        [scriptblock]$Predicate
    )

    $script:safeOpsLiveCtrlZFoundWindow = [IntPtr]::Zero
    $callback = [SafeOpsLiveCtrlZNative+EnumWindowsProc]{
        param([IntPtr]$hWnd, [IntPtr]$lParam)

        if (-not [SafeOpsLiveCtrlZNative]::IsWindowVisible($hWnd)) {
            return $true
        }

        if (& $Predicate $hWnd) {
            $script:safeOpsLiveCtrlZFoundWindow = $hWnd
            return $false
        }

        return $true
    }

    [void][SafeOpsLiveCtrlZNative]::EnumWindows($callback, [IntPtr]::Zero)
    return $script:safeOpsLiveCtrlZFoundWindow
}

function Wait-ForWindow {
    param(
        [Parameter(Mandatory)]
        [scriptblock]$Predicate,

        [int]$TimeoutSeconds = 15
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $window = Find-TopLevelWindow -Predicate $Predicate
        if ($window -ne [IntPtr]::Zero) {
            return $window
        }

        Start-Sleep -Milliseconds 250
    }

    return [IntPtr]::Zero
}

function Wait-ForExplorerFolderWindow {
    param(
        [Parameter(Mandatory)]
        [string]$FolderPath,

        [int]$TimeoutSeconds = 20
    )

    $targetPath = [System.IO.Path]::GetFullPath($FolderPath).TrimEnd('\')
    $shell = New-Object -ComObject Shell.Application
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($window in @($shell.Windows())) {
            try {
                $path = $window.Document.Folder.Self.Path
                if ([string]::IsNullOrWhiteSpace($path)) {
                    continue
                }

                $windowPath = [System.IO.Path]::GetFullPath($path).TrimEnd('\')
                if ([string]::Equals($windowPath, $targetPath, [StringComparison]::OrdinalIgnoreCase)) {
                    return [IntPtr]$window.HWND
                }
            }
            catch {
            }
        }

        Start-Sleep -Milliseconds 250
    }

    return [IntPtr]::Zero
}

function Close-ExplorerFolderWindowsUnder {
    param(
        [Parameter(Mandatory)]
        [string]$RootPath
    )

    $targetRoot = [System.IO.Path]::GetFullPath($RootPath).TrimEnd('\')
    $shell = New-Object -ComObject Shell.Application
    foreach ($window in @($shell.Windows())) {
        try {
            $path = $window.Document.Folder.Self.Path
            if ([string]::IsNullOrWhiteSpace($path)) {
                continue
            }

            $windowPath = [System.IO.Path]::GetFullPath($path).TrimEnd('\')
            if ($windowPath.StartsWith($targetRoot, [StringComparison]::OrdinalIgnoreCase)) {
                $window.Quit()
            }
        }
        catch {
        }
    }
}

function Get-AutomationText {
    param([IntPtr]$Window)

    $element = [System.Windows.Automation.AutomationElement]::FromHandle($Window)
    if ($null -eq $element) {
        return ""
    }

    return Get-AutomationElementText -Element $element
}

function Get-AutomationElementText {
    param([System.Windows.Automation.AutomationElement]$Element)

    $condition = [System.Windows.Automation.Condition]::TrueCondition
    $children = $Element.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    $texts = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($Element.Current.Name)) {
        $texts.Add($Element.Current.Name)
    }

    foreach ($child in $children) {
        $name = $child.Current.Name
        if (-not [string]::IsNullOrWhiteSpace($name)) {
            $texts.Add($name)
        }
    }

    return ($texts -join [Environment]::NewLine)
}

function Wait-ForAutomationWindow {
    param(
        [Parameter(Mandatory)]
        [string]$Name,

        [int]$TimeoutSeconds = 20
    )

    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty,
        $Name)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if ($null -ne $window) {
            return $window
        }

        Start-Sleep -Milliseconds 250
    }

    return $null
}

function Wait-ForSafeOpsCtrlZDialog {
    param([int]$TimeoutSeconds = 20)

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $automationWindow = Wait-ForAutomationWindow -Name "Safe File Undo Ctrl+Z" -TimeoutSeconds 1
        if ($null -ne $automationWindow) {
            return $automationWindow
        }

        $win32Window = Find-TopLevelWindow -Predicate {
            param([IntPtr]$window)
            return (Get-WindowText $window) -eq "Safe File Undo Ctrl+Z"
        }
        if ($win32Window -ne [IntPtr]::Zero) {
            $element = [System.Windows.Automation.AutomationElement]::FromHandle($win32Window)
            if ($null -ne $element) {
                return $element
            }
        }

        Start-Sleep -Milliseconds 250
    }

    return $null
}

function Get-VisibleWindowDump {
    $lines = New-Object System.Collections.Generic.List[string]
    [void][SafeOpsLiveCtrlZNative]::EnumWindows([SafeOpsLiveCtrlZNative+EnumWindowsProc]{
        param([IntPtr]$hWnd, [IntPtr]$lParam)

        if ([SafeOpsLiveCtrlZNative]::IsWindowVisible($hWnd)) {
            $title = Get-WindowText $hWnd
            $className = Get-WindowClass $hWnd
            if (-not [string]::IsNullOrWhiteSpace($title) -or $className -like "*WClass*" -or $className -like "*Window*") {
                $lines.Add("$hWnd | $className | $title")
            }
        }

        return $true
    }, [IntPtr]::Zero)

    return ($lines -join [Environment]::NewLine)
}

function Invoke-AutomationButton {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window,

        [Parameter(Mandatory)]
        [string]$Name
    )

    try {
        $Window.SetFocus()
    }
    catch {
    }

    [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
}

function Close-Window {
    param([IntPtr]$Window)

    if ($Window -ne [IntPtr]::Zero) {
        [void][SafeOpsLiveCtrlZNative]::PostMessage($Window, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    }
}

function Set-ForegroundExplorerWindow {
    param([IntPtr]$Window)

    $element = [System.Windows.Automation.AutomationElement]::FromHandle($Window)
    if ($null -ne $element) {
        try {
            $element.SetFocus()
        }
        catch {
        }
    }

    $shell = New-Object -ComObject WScript.Shell
    [void]$shell.AppActivate([int]$Window)

    $deadline = (Get-Date).AddSeconds(5)
    while ((Get-Date) -lt $deadline) {
        if ([SafeOpsLiveCtrlZNative]::ForceForegroundWindow($Window)) {
            return
        }

        Start-Sleep -Milliseconds 100
    }

    $foreground = [SafeOpsLiveCtrlZNative]::GetForegroundWindow()
    throw "Could not focus the live File Explorer window before sending Ctrl+Z. Foreground: $foreground Explorer: $Window"
}

function Send-CtrlZInput {
    [System.Windows.Forms.SendKeys]::SendWait("^z")
}

$staleExplorerRoot = Join-Path $env:TEMP "SafeOpsLiveCtrlZ-"
Close-ExplorerFolderWindowsUnder -RootPath $staleExplorerRoot
$beforePids = @(Get-Process "Safe File Undo","Safe File Undo.App","Safe File Undo.Desktop",SafeOps,SafeOps.App,SafeOps.Desktop -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
$testRoot = Join-Path $env:TEMP ("SafeOpsLiveCtrlZ-" + [guid]::NewGuid().ToString("N"))
$dataRoot = Join-Path $testRoot "Data"
$source = Join-Path $dataRoot "source-live-ctrl-z.txt"
$destination = Join-Path $dataRoot "destination-live-ctrl-z.txt"
$tracePath = Join-Path $testRoot "ctrl-z-trace.log"
$trayProcess = $null
$explorerWindow = [IntPtr]::Zero
$dialogWindow = [IntPtr]::Zero
$dialogElement = $null

try {
    New-Item -ItemType Directory -Path $dataRoot -Force | Out-Null
    Set-Content -Path $source -Value "Safe File Undo live Explorer Ctrl+Z validation"

    Invoke-SafeOpsWithEnvironment -Arguments @("--safe-copy", $source, $destination) -AppDataRoot $testRoot | Out-Null
    if (-not (Test-Path -LiteralPath $destination)) {
        throw "Safe File Undo setup transaction did not create destination: $destination"
    }

    $trayProcess = Start-SafeOpsTray -AppDataRoot $testRoot -TracePath $tracePath
    $desktopProcess = Wait-ForSafeOpsDesktopProcess -TimeoutSeconds 15
    if ($null -eq $desktopProcess) {
        throw "Safe File Undo tray UI did not start Safe File Undo.Desktop.exe."
    }

    Start-Process explorer.exe -ArgumentList "`"$dataRoot`""
    $explorerWindow = Wait-ForExplorerFolderWindow -FolderPath $dataRoot -TimeoutSeconds 20
    if ($explorerWindow -eq [IntPtr]::Zero) {
        throw "Could not find the live File Explorer window for $dataRoot"
    }

    Set-ForegroundExplorerWindow -Window $explorerWindow
    Start-Sleep -Milliseconds 500
    Send-CtrlZInput

    $dialogElement = Wait-ForSafeOpsCtrlZDialog -TimeoutSeconds 20
    if ($null -eq $dialogElement) {
        $traceText = if (Test-Path -LiteralPath $tracePath) { Get-Content -Raw -LiteralPath $tracePath } else { "<no ctrl-z trace>" }
        Write-Host $traceText
        Write-Host (Get-VisibleWindowDump)
        throw "Actual Explorer Ctrl+Z did not show the Safe File Undo Ctrl+Z confirmation dialog."
    }

    $dialogWindow = [IntPtr]$dialogElement.Current.NativeWindowHandle
    $dialogText = Get-AutomationElementText -Element $dialogElement
    $destinationName = Split-Path -Leaf $destination
    foreach ($expected in @(
        "Undo Safe Copy",
        "remove copied",
        $destinationName
    )) {
        if ($dialogText.IndexOf($expected, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
            throw "Safe File Undo Ctrl+Z dialog did not include expected text '$expected'. Dialog text: $dialogText"
        }
    }

    Invoke-AutomationButton -Window $dialogElement -Name "Cancel"
    $dialogElement = $null
    $dialogWindow = [IntPtr]::Zero
    Start-Sleep -Milliseconds 500
    if (-not (Test-Path -LiteralPath $destination)) {
        throw "Safe File Undo Ctrl+Z validation dialog should have been cancelled, but destination was removed: $destination"
    }

    Write-Host "Safe File Undo live Explorer Ctrl+Z validation passed."
}
finally {
    if ($dialogWindow -ne [IntPtr]::Zero) {
        Close-Window -Window $dialogWindow
    }

    if ($explorerWindow -ne [IntPtr]::Zero) {
        Close-ExplorerFolderWindowsUnder -RootPath $dataRoot
        Close-Window -Window $explorerWindow
    }

    $afterProcesses = @(Get-Process "Safe File Undo","Safe File Undo.App","Safe File Undo.Desktop",SafeOps,SafeOps.App,SafeOps.Desktop -ErrorAction SilentlyContinue)
    foreach ($process in $afterProcesses) {
        if ($beforePids -notcontains $process.Id) {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        }
    }

    foreach ($process in $afterProcesses) {
        if ($beforePids -notcontains $process.Id) {
            try {
                $process.WaitForExit(5000)
            }
            catch {
            }
        }
    }

    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
}
