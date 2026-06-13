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

    public static void SendCtrlZ()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x5A, 0, 0, UIntPtr.Zero);
        keybd_event(0x5A, 0, 0x0002, UIntPtr.Zero);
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

function Start-SafeOpsTray {
    param(
        [string]$Exe,
        [string]$AppDataRoot,
        [string]$InstanceSuffix
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new($Exe)
    $start.Arguments = "--tray-ui"
    $start.UseShellExecute = $false
    $start.Environment["SAFEOPS_APPDATA_ROOT"] = $AppDataRoot
    $start.Environment["SAFEOPS_INSTANCE_SUFFIX"] = $InstanceSuffix
    $start.Environment["SAFEOPS_OWNED_INPUT_TRACE"] = (Join-Path (Split-Path -Parent $AppDataRoot) "owned-input-trace.log")
    $start.Environment["SAFEOPS_CTRLZ_TRACE"] = (Join-Path (Split-Path -Parent $AppDataRoot) "ctrlz-trace.log")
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

function Wait-ForSafeOpsPrompt {
    param([int]$TimeoutSeconds = 15)

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            "SafeOps")
        $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if ($window -ne $null -and (Test-SafeOpsPromptWindow -Dialog $window)) {
            return $window
        }

        Start-Sleep -Milliseconds 250
    }

    return $null
}

function Test-SafeOpsPromptWindow {
    param([System.Windows.Automation.AutomationElement]$Dialog)

    $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $buttons = $Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
    foreach ($button in $buttons) {
        if ($button.Current.AutomationId -in @("1", "6") -or $button.Current.Name -in @("OK", "Yes")) {
            return $true
        }
    }

    return $false
}

function Invoke-DialogOk {
    param([System.Windows.Automation.AutomationElement]$Dialog)

    $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $buttons = $Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
    $buttonNames = @()
    foreach ($button in $buttons) {
        $buttonNames += "$($button.Current.Name)/$($button.Current.AutomationId)"
    }

    Write-LiveLog "SafeOps prompt buttons: $($buttonNames -join ', ')"
    foreach ($button in $buttons) {
        if ($button.Current.AutomationId -in @("1", "6")) {
            Write-LiveLog "Invoking SafeOps prompt button by id: $($button.Current.Name)/$($button.Current.AutomationId)"
            $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            return
        }
    }

    foreach ($button in $buttons) {
        if ($button.Current.Name -in @("OK", "Yes", "Delete", "Move", "Copy", "Rename")) {
            Write-LiveLog "Invoking SafeOps prompt button by name: $($button.Current.Name)/$($button.Current.AutomationId)"
            $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            return
        }
    }

    foreach ($button in $buttons) {
        if ($button.Current.Name -notin @("Cancel", "No")) {
            Write-LiveLog "Invoking SafeOps prompt fallback button: $($button.Current.Name)/$($button.Current.AutomationId)"
            $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            return
        }
    }

    throw "SafeOps prompt did not contain an affirmative button. Buttons: $($buttonNames -join ', ')"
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

function Invoke-CtrlZReject {
    param([System.Windows.Automation.AutomationElement]$Dialog)

    $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $buttons = $Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
    foreach ($button in $buttons) {
        if ($button.Current.Name -eq "Reject SafeOps Ctrl+Z undo" -or $button.Current.Name -eq "Reject") {
            $pattern = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            return
        }
    }

    throw "SafeOps Ctrl+Z dialog did not contain a Reject button."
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

function Click-ElementFilenameLabel {
    param([System.Windows.Automation.AutomationElement]$Element)

    $rect = $Element.Current.BoundingRectangle
    if ($rect.IsEmpty) {
        throw "Cannot click an element with an empty rectangle."
    }

    $x = [int]($rect.Left + [Math]::Min(70, [Math]::Max(20, $rect.Width / 4)))
    $y = [int]($rect.Top + ($rect.Height / 2))
    [SafeOpsOwnedInputNative]::LeftClick($x, $y)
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
        $items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition)
        foreach ($item in $items) {
            $normalized = ($item.Current.Name -replace '&', '').Trim()
            if ($normalized -eq $Name) {
                return $item
            }
        }

        Start-Sleep -Milliseconds 250
    }

    return $null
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
            throw "Could not find Explorer item '$ItemName' for context menu command $CommandName."
        }
    }

    Click-ElementCenter -Element $target -RightClick
    $menuItem = Wait-ForMenuItem -Name $CommandName
    if ($menuItem -eq $null) {
        throw "Could not find Explorer context menu item '$CommandName'."
    }

    Click-ElementCenter -Element $menuItem
}

function Invoke-ExplorerCommandButton {
    param(
        [IntPtr]$ExplorerWindow,
        [string]$CommandName
    )

    $windowElement = [System.Windows.Automation.AutomationElement]::FromHandle($ExplorerWindow)
    if ($windowElement -eq $null) {
        throw "Could not read Explorer automation window $ExplorerWindow"
    }

    $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Date) -lt $deadline) {
        $buttons = $windowElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
        foreach ($button in $buttons) {
            $normalized = ($button.Current.Name -replace '&', '').Trim()
            if ($normalized -eq $CommandName -and -not $button.Current.IsOffscreen) {
                Click-ElementCenter -Element $button
                return
            }
        }

        Start-Sleep -Milliseconds 250
    }

    throw "Could not find visible Explorer command button '$CommandName'."
}

function Focus-ExplorerSelection {
    param([string]$Path)

    $folder = Split-Path -Parent $Path
    Start-Process explorer.exe -ArgumentList "/select,`"$Path`""
    $window = Wait-ForExplorerSelection -Path $Path
    if ($window -eq [IntPtr]::Zero) {
        throw "Could not find live File Explorer window with selected path $Path"
    }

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
$contextDestinationRoot = Join-Path $testRoot "ContextDestination"
$dragSourceRoot = Join-Path $testRoot "DragSource"
$dragDestinationRoot = Join-Path $testRoot "DragDestination"
$copySource = Join-Path $sourceRoot "copy-source.txt"
$copyDestination = Join-Path $destinationRoot "copy-source.txt"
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
$instanceSuffix = ".LiveOwnedInput." + [guid]::NewGuid().ToString("N")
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
    New-Item -ItemType Directory -Path $appDataRoot, $sourceRoot, $destinationRoot, $contextDestinationRoot, $dragSourceRoot, $dragDestinationRoot | Out-Null
    Write-LiveLog "Preparing live owned-input test under $testRoot"
    Set-Content -LiteralPath $copySource -Value "SafeOps live owned input copy validation"
    Set-Content -LiteralPath $overwriteSource -Value "SafeOps live owned input overwrite replacement"
    Set-Content -LiteralPath $overwriteDestination -Value "pre-existing destination content"
    Set-Content -LiteralPath $contextSource -Value "SafeOps live owned context menu copy validation"
    Set-Content -LiteralPath $contextCutSource -Value "SafeOps live owned context menu cut validation"
    Set-Content -LiteralPath $contextDeleteSource -Value "SafeOps live owned context menu delete validation"
    Set-Content -LiteralPath $contextRenameSource -Value "SafeOps live owned context menu rename validation"
    Set-Content -LiteralPath $commandCopySource -Value "SafeOps live owned command bar copy validation"
    Set-Content -LiteralPath $commandCutSource -Value "SafeOps live owned command bar cut validation"
    Set-Content -LiteralPath $commandDeleteSource -Value "SafeOps live owned command bar delete validation"
    Set-Content -LiteralPath $commandRenameSource -Value "SafeOps live owned command bar rename validation"
    Set-Content -LiteralPath $dragSource -Value "SafeOps live owned drag drop validation"
    Set-Content -LiteralPath $moveSource -Value "SafeOps live owned input move validation"
    Set-Content -LiteralPath $deleteSource -Value "SafeOps live owned input delete validation"
    Set-Content -LiteralPath $renameSource -Value "SafeOps live owned input rename validation"
    Set-Content -LiteralPath $inlineRenameSource -Value "SafeOps live owned inline rename validation"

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

    Write-LiveLog "Proving Explorer Ctrl+C then Ctrl+V overwrite ownership."
    Focus-ExplorerSelection -Path $overwriteSource | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlC()
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer Ctrl+V overwrite did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and ((Get-Content -LiteralPath $overwriteDestination -ErrorAction SilentlyContinue) -ne "SafeOps live owned input overwrite replacement")) {
        Start-Sleep -Milliseconds 250
    }

    if ((Get-Content -LiteralPath $overwriteDestination -ErrorAction SilentlyContinue) -ne "SafeOps live owned input overwrite replacement") {
        throw "SafeOps-owned Explorer overwrite did not replace destination content: $overwriteDestination"
    }

    Write-LiveLog "Proving Explorer context-menu Copy then Paste ownership."
    $contextSourceWindow = Focus-ExplorerSelection -Path $contextSource
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextSourceWindow -CommandName "Copy" -ItemName (Split-Path -Leaf $contextSource)
    Start-Sleep -Milliseconds 750

    $contextDestinationWindow = Focus-ExplorerFolder -Folder $contextDestinationRoot
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextDestinationWindow -CommandName "Paste" -ItemName ""
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer context-menu Paste did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $contextDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $contextDestination)) {
        throw "SafeOps-owned Explorer context-menu copy/paste did not create $contextDestination"
    }

    Write-LiveLog "Proving Explorer context-menu Cut then Paste ownership."
    $contextCutSourceWindow = Focus-ExplorerSelection -Path $contextCutSource
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextCutSourceWindow -CommandName "Cut" -ItemName (Split-Path -Leaf $contextCutSource)
    Start-Sleep -Milliseconds 750

    $contextDestinationWindow = Focus-ExplorerFolder -Folder $contextDestinationRoot
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextDestinationWindow -CommandName "Paste" -ItemName ""
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer context-menu Paste after Cut did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $contextCutDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $contextCutDestination) -or (Test-Path -LiteralPath $contextCutSource)) {
        throw "SafeOps-owned Explorer context-menu cut/paste did not move exactly from $contextCutSource to $contextCutDestination"
    }

    Write-LiveLog "Proving Explorer context-menu Delete ownership."
    $contextDeleteWindow = Focus-ExplorerSelection -Path $contextDeleteSource
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextDeleteWindow -CommandName "Delete" -ItemName (Split-Path -Leaf $contextDeleteSource)
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer context-menu Delete did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $contextDeleteSource)) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $contextDeleteSource) {
        throw "SafeOps-owned Explorer context-menu Delete did not remove $contextDeleteSource"
    }

    Write-LiveLog "Proving Explorer context-menu Rename ownership."
    $contextRenameWindow = Focus-ExplorerSelection -Path $contextRenameSource
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextRenameWindow -CommandName "Rename" -ItemName (Split-Path -Leaf $contextRenameSource)
    $renameDialog = Wait-ForNamedWindow -Name "SafeOps Rename"
    if ($renameDialog -eq $null) {
        throw "Explorer context-menu Rename did not show the SafeOps rename dialog."
    }

    Invoke-RenameDialog -Dialog $renameDialog -NewName (Split-Path -Leaf $contextRenameDestination)

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $contextRenameDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $contextRenameDestination) -or (Test-Path -LiteralPath $contextRenameSource)) {
        throw "SafeOps-owned Explorer context-menu Rename did not rename exactly from $contextRenameSource to $contextRenameDestination"
    }

    Write-LiveLog "Proving Explorer command-bar Copy then Paste ownership."
    $commandCopyWindow = Focus-ExplorerSelection -Path $commandCopySource
    Invoke-ExplorerCommandButton -ExplorerWindow $commandCopyWindow -CommandName "Copy"
    Start-Sleep -Milliseconds 750

    $commandDestinationWindow = Focus-ExplorerFolder -Folder $destinationRoot
    Invoke-ExplorerCommandButton -ExplorerWindow $commandDestinationWindow -CommandName "Paste"
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer command-bar Paste did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $commandCopyDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $commandCopyDestination)) {
        throw "SafeOps-owned Explorer command-bar Copy/Paste did not create $commandCopyDestination"
    }

    Write-LiveLog "Proving Explorer command-bar Cut then Paste ownership."
    $commandCutWindow = Focus-ExplorerSelection -Path $commandCutSource
    Invoke-ExplorerCommandButton -ExplorerWindow $commandCutWindow -CommandName "Cut"
    Start-Sleep -Milliseconds 750

    $commandDestinationWindow = Focus-ExplorerFolder -Folder $destinationRoot
    Invoke-ExplorerCommandButton -ExplorerWindow $commandDestinationWindow -CommandName "Paste"
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer command-bar Paste after Cut did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $commandCutDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $commandCutDestination) -or (Test-Path -LiteralPath $commandCutSource)) {
        throw "SafeOps-owned Explorer command-bar Cut/Paste did not move exactly from $commandCutSource to $commandCutDestination"
    }

    Write-LiveLog "Proving Explorer command-bar Delete ownership."
    $commandDeleteWindow = Focus-ExplorerSelection -Path $commandDeleteSource
    Invoke-ExplorerCommandButton -ExplorerWindow $commandDeleteWindow -CommandName "Delete"
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer command-bar Delete did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $commandDeleteSource)) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $commandDeleteSource) {
        throw "SafeOps-owned Explorer command-bar Delete did not remove $commandDeleteSource"
    }

    Write-LiveLog "Proving Explorer command-bar Rename ownership."
    $commandRenameWindow = Focus-ExplorerSelection -Path $commandRenameSource
    Invoke-ExplorerCommandButton -ExplorerWindow $commandRenameWindow -CommandName "Rename"
    $renameDialog = Wait-ForNamedWindow -Name "SafeOps Rename"
    if ($renameDialog -eq $null) {
        throw "Explorer command-bar Rename did not show the SafeOps rename dialog."
    }

    Invoke-RenameDialog -Dialog $renameDialog -NewName (Split-Path -Leaf $commandRenameDestination)

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $commandRenameDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $commandRenameDestination) -or (Test-Path -LiteralPath $commandRenameSource)) {
        throw "SafeOps-owned Explorer command-bar Rename did not rename exactly from $commandRenameSource to $commandRenameDestination"
    }

    Write-LiveLog "Proving Explorer drag/drop ownership."
    $dragSourceWindow = Focus-ExplorerSelection -Path $dragSource
    Set-WindowRectangle -Window $dragSourceWindow -X 30 -Y 90 -Width 580 -Height 560
    Set-WindowsByTitleRectangle -Title "DragSource - File Explorer" -X 30 -Y 90 -Width 580 -Height 560

    $dragDestinationWindow = Focus-ExplorerFolder -Folder $dragDestinationRoot
    Set-WindowRectangle -Window $dragDestinationWindow -X 650 -Y 90 -Width 430 -Height 560
    Set-WindowsByTitleRectangle -Title "DragDestination - File Explorer" -X 650 -Y 90 -Width 430 -Height 560

    [void][SafeOpsOwnedInputNative]::ForceForegroundWindow($dragSourceWindow)
    Start-Sleep -Milliseconds 500
    Set-WindowsByTitleRectangle -Title "DragSource - File Explorer" -X 30 -Y 90 -Width 580 -Height 560

    $dragSourceElement = Find-DescendantByName -Root ([System.Windows.Automation.AutomationElement]::FromHandle($dragSourceWindow)) -Name (Split-Path -Leaf $dragSource)
    if ($dragSourceElement -eq $null) {
        $dragSourceElement = Find-DescendantByName -Root ([System.Windows.Automation.AutomationElement]::FromHandle($dragSourceWindow)) -Name ([System.IO.Path]::GetFileNameWithoutExtension($dragSource))
    }

    if ($dragSourceElement -eq $null) {
        throw "Could not find Explorer drag source element for $dragSource"
    }

    $dragDestinationElement = [System.Windows.Automation.AutomationElement]::FromHandle($dragDestinationWindow)
    Write-LiveLog "Drag source rectangle: $($dragSourceElement.Current.BoundingRectangle)"
    Write-LiveLog "Drag destination rectangle: $($dragDestinationElement.Current.BoundingRectangle)"
    Drag-ElementCenterToElementCenter -Source $dragSourceElement -Destination $dragDestinationElement
    $prompt = Wait-ForSafeOpsPrompt
    if ($prompt -eq $null) {
        throw "Explorer drag/drop did not show a SafeOps ownership prompt."
    }

    Invoke-DialogOk -Dialog $prompt

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $dragDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $dragDestination) -or (Test-Path -LiteralPath $dragSource)) {
        throw "SafeOps-owned Explorer drag/drop did not move exactly from $dragSource to $dragDestination"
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

    $inlineRenameDialog = Wait-ForNamedWindow -Name "SafeOps Rename"
    if ($inlineRenameDialog -eq $null) {
        throw "Explorer slow-click did not show the SafeOps rename dialog."
    }

    Invoke-RenameDialog -Dialog $inlineRenameDialog -NewName (Split-Path -Leaf $inlineRenameDestination)

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $inlineRenameDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $inlineRenameDestination) -or (Test-Path -LiteralPath $inlineRenameSource)) {
        throw "SafeOps-owned Explorer inline rename did not rename exactly from $inlineRenameSource to $inlineRenameDestination"
    }

    Write-LiveLog "Proving Explorer Ctrl+Z prompt after normal owned Explorer operations."
    Focus-ExplorerFolder -Folder $sourceRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlZ()
    $ctrlZDialog = Wait-ForNamedWindow -Name "SafeOps Ctrl+Z"
    if ($ctrlZDialog -eq $null) {
        throw "Explorer Ctrl+Z did not show the SafeOps Ctrl+Z dialog after owned Explorer operations."
    }

    $ctrlZText = Get-DialogText -Dialog $ctrlZDialog
    if ($ctrlZText -notmatch "Rename" -or $ctrlZText -notmatch [regex]::Escape((Split-Path -Leaf $inlineRenameDestination))) {
        throw "SafeOps Ctrl+Z dialog did not identify the latest owned inline rename. Dialog text: $ctrlZText"
    }

    Invoke-CtrlZReject -Dialog $ctrlZDialog

    Stop-LiveTray -Process $tray

    Write-LiveLog "Checking SafeOps history."
    $history = Invoke-SafeOpsHistoryWithRetry -Exe $safeOpsExe -AppDataRoot $appDataRoot -InstanceSuffix $instanceSuffix
    foreach ($operation in @("Copy", "Move", "Delete", "Rename")) {
        if ($history -notmatch $operation) {
            throw "SafeOps history did not show $operation. History: $history"
        }
    }

    if ($history -notmatch [regex]::Escape((Split-Path -Leaf $overwriteDestination))) {
        throw "SafeOps history did not show the overwrite target. History: $history"
    }

    $undoAvailableCount = ([regex]::Matches($history, "Undo:\s*Available")).Count
    if ($undoAvailableCount -lt 10) {
        throw "SafeOps history did not show undo available for all ten operations. History: $history"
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
                if (Test-Path -LiteralPath $ctrlZTracePath) {
                    Copy-Item -LiteralPath $ctrlZTracePath -Destination (Join-Path $externalLogRoot "ctrlz-trace.log") -Force -ErrorAction SilentlyContinue
                }
            }
            catch {
            }
        }

        Write-Warning "Preserving failed live owned-input test root: $testRoot"
    }
}
