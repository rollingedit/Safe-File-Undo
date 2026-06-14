[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\Safe File Undo-win-x64",
    [switch]$AllowForegroundAutomation,
    [switch]$UseDefaultAppData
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

$safeOpsExe = Join-Path $resolvedPackageRoot "Safe File Undo.exe"
if (-not (Test-Path -LiteralPath $safeOpsExe)) {
    throw "Safe File Undo.exe was not found: $safeOpsExe"
}

$safeOpsDesktopExe = Join-Path $resolvedPackageRoot "Safe File Undo.Desktop.exe"
if (-not (Test-Path -LiteralPath $safeOpsDesktopExe)) {
    throw "Safe File Undo.Desktop.exe was not found: $safeOpsDesktopExe"
}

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

        $folderTitle = (Split-Path -Leaf $Folder) + " - File Explorer"
        $titleWindow = Find-TopLevelWindowByTitle -Title $folderTitle
        if ($titleWindow -ne [IntPtr]::Zero) {
            return $titleWindow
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

        $folderTitle = (Split-Path -Leaf $folder) + " - File Explorer"
        $titleWindow = Find-TopLevelWindowByTitle -Title $folderTitle
        if ($titleWindow -ne [IntPtr]::Zero) {
            return $titleWindow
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

function Rename-ExplorerInlineSelection {
    param(
        [string]$NewName,
        [string]$ExpectedCurrentName = ""
    )

    $deadline = (Get-Date).AddSeconds(8)
    $editElement = $null
    while ((Get-Date) -lt $deadline) {
        $editCandidates = [System.Collections.Generic.List[System.Windows.Automation.AutomationElement]]::new()
        $focused = [System.Windows.Automation.AutomationElement]::FocusedElement
        if ($focused -ne $null -and
            $focused.Current.ControlType -eq [System.Windows.Automation.ControlType]::Edit) {
            $editCandidates.Add($focused)
        }

        $foreground = [SafeOpsOwnedInputNative]::GetForegroundWindow()
        if ($foreground -ne [IntPtr]::Zero) {
            $foregroundElement = [System.Windows.Automation.AutomationElement]::FromHandle($foreground)
            if ($foregroundElement -ne $null) {
                $condition = [System.Windows.Automation.PropertyCondition]::new(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                    [System.Windows.Automation.ControlType]::Edit)
                $foundEdits = $foregroundElement.FindAll(
                    [System.Windows.Automation.TreeScope]::Descendants,
                    $condition)
                foreach ($editCandidate in $foundEdits) {
                    $editCandidates.Add($editCandidate)
                }
            }
        }

        foreach ($candidate in $editCandidates) {
            $candidateText = ""
            $candidatePatternObject = $null
            if ($candidate.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$candidatePatternObject)) {
                $candidatePattern = [System.Windows.Automation.ValuePattern]$candidatePatternObject
                $candidateText = $candidatePattern.Current.Value
            }
            if ([string]::IsNullOrWhiteSpace($candidateText)) {
                $candidateText = $candidate.Current.Name
            }

            Write-LiveLog "Inline rename candidate type='$($candidate.Current.ControlType.ProgrammaticName)' name='$($candidate.Current.Name)' value='$candidateText' rect='$($candidate.Current.BoundingRectangle)' offscreen='$($candidate.Current.IsOffscreen)'"

            if ([string]::IsNullOrWhiteSpace($ExpectedCurrentName) -or
                $candidateText -eq $ExpectedCurrentName -or
                $candidateText -eq [System.IO.Path]::GetFileNameWithoutExtension($ExpectedCurrentName)) {
                $editElement = $candidate
                break
            }

            if ($editElement -eq $null -and
                -not [string]::IsNullOrWhiteSpace($candidateText) -and
                $candidateText -ne "Name") {
                $editElement = $candidate
            }
        }

        if ($editElement -ne $null) {
            break
        }

        Start-Sleep -Milliseconds 100
    }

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

    $setByAutomation = $false
    $valuePatternObject = $null
    if ($editElement.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$valuePatternObject)) {
        $valuePattern = [System.Windows.Automation.ValuePattern]$valuePatternObject
        Write-LiveLog "Inline rename selected edit value-before='$($valuePattern.Current.Value)' readOnly='$($valuePattern.Current.IsReadOnly)'"
        if (-not $valuePattern.Current.IsReadOnly) {
            $valuePattern.SetValue($NewName)
            Start-Sleep -Milliseconds 150
            Write-LiveLog "Inline rename selected edit value-after-set='$($valuePattern.Current.Value)'"
            $setByAutomation = ($valuePattern.Current.Value -eq $NewName)
        }
    }

    if (-not $setByAutomation) {
        Write-LiveLog "Inline rename falling back to keyboard text replacement."
        Click-ElementCenter -Element $editElement
        Start-Sleep -Milliseconds 150
        [System.Windows.Forms.SendKeys]::SendWait("^a")
        Start-Sleep -Milliseconds 150
        [System.Windows.Forms.SendKeys]::SendWait($NewName)
        Start-Sleep -Milliseconds 150
    }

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
            Write-LiveLog "Inline rename verify value='$($currentPattern.Current.Value)' expected='$NewName'"
            if ($currentPattern.Current.Value -eq $NewName) {
                $verified = $true
                break
            }
        }

        Start-Sleep -Milliseconds 100
    }

    if (-not $verified) {
        throw "Explorer inline rename edit did not contain expected value '$NewName' before Enter."
    }

    [SafeOpsOwnedInputNative]::SendEnter()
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

function Assert-CtrlZDialogContract {
    param(
        [System.Windows.Automation.AutomationElement]$Dialog,
        [string]$ExpectedTitle,
        [string]$ExpectedAction,
        [string]$ExpectedItem,
        [string]$ForbiddenFullPath
    )

    $dialogText = Get-DialogText -Dialog $Dialog
    $buttonNames = Get-DialogButtonNames -Dialog $Dialog
    $buttonText = ($buttonNames -join "`n")

    if ($dialogText -notmatch [regex]::Escape($ExpectedTitle)) {
        throw "Safe File Undo Ctrl+Z dialog title/content did not identify '$ExpectedTitle'. Dialog text: $dialogText"
    }

    if ($dialogText -notmatch [regex]::Escape("Action: $ExpectedAction")) {
        throw "Safe File Undo Ctrl+Z dialog did not show exact action '$ExpectedAction'. Dialog text: $dialogText"
    }

    if ($dialogText -notmatch [regex]::Escape("Item: $ExpectedItem")) {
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
}

function Save-ElementScreenshot {
    param(
        [System.Windows.Automation.AutomationElement]$Element,
        [string]$Path
    )

    $rect = $Element.Current.BoundingRectangle
    if ($rect.IsEmpty -or $rect.Width -le 0 -or $rect.Height -le 0) {
        throw "Cannot screenshot an element with an empty rectangle: $($Element.Current.Name)"
    }

    $left = [int][Math]::Max(0, [Math]::Floor($rect.Left))
    $top = [int][Math]::Max(0, [Math]::Floor($rect.Top))
    $width = [int][Math]::Ceiling($rect.Width)
    $height = [int][Math]::Ceiling($rect.Height)
    $bitmap = [System.Drawing.Bitmap]::new($width, $height)
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.CopyFromScreen($left, $top, 0, 0, [System.Drawing.Size]::new($width, $height))
        }
        finally {
            $graphics.Dispose()
        }

        $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $bitmap.Dispose()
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
        if ($element.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) {
            $normalized = ($element.Current.Name -replace '&', '').Trim()
            return $normalized -eq $CommandName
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
            if ($normalized -eq $CommandName -and -not $button.Current.IsOffscreen) {
                if (Click-ExplorerCommandButtonElement -Button $button -CommandName $CommandName) {
                    return
                }
            }
        }

        Start-Sleep -Milliseconds 250
    }

    throw "Could not find visible Explorer command button '$CommandName'."
}

function Assert-ForegroundExplorerWindow {
    param(
        [IntPtr]$Window,
        [string]$Context
    )

    $deadline = (Get-Date).AddSeconds(5)
    while ((Get-Date) -lt $deadline) {
        $foreground = [SafeOpsOwnedInputNative]::GetForegroundWindow()
        if ($foreground -eq $Window -or
            [SafeOpsOwnedInputNative]::GetAncestor($foreground, 2) -eq $Window -or
            [SafeOpsOwnedInputNative]::GetAncestor($Window, 2) -eq $foreground) {
            return
        }

        [void][SafeOpsOwnedInputNative]::ForceForegroundWindow($Window)
        Start-Sleep -Milliseconds 250
    }

    $actualForeground = [SafeOpsOwnedInputNative]::GetForegroundWindow()
    throw "$Context did not make the intended Explorer window foreground. Expected=$Window Actual=$actualForeground"
}

function Focus-ExplorerFilePane {
    param(
        [IntPtr]$Window,
        [string]$Context
    )

    $rect = [SafeOpsOwnedInputNative+RECT]::new()
    if (-not [SafeOpsOwnedInputNative]::GetWindowRect($Window, [ref]$rect)) {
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

    Assert-ForegroundExplorerWindow -Window $window -Context "Focus selection $Path"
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

    Assert-ForegroundExplorerWindow -Window $window -Context "Focus folder $Folder"
    Focus-ExplorerFilePane -Window $window -Context "Focus folder $Folder"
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

$testRootParent = Join-Path ([Environment]::GetFolderPath("CommonDocuments")) "SafeOpsLiveOwnedInput"
$testRoot = Join-Path $testRootParent ([guid]::NewGuid().ToString("N"))
$appDataRoot = if ($UseDefaultAppData) { $null } else { Join-Path $testRoot "AppData" }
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
    $directories = @($sourceRoot, $destinationRoot, $contextDestinationRoot, $dragSourceRoot, $dragDestinationRoot)
    if (-not [string]::IsNullOrWhiteSpace($appDataRoot)) {
        $directories += $appDataRoot
    }

    New-Item -ItemType Directory -Path $directories | Out-Null
    Write-LiveLog "Preparing live owned-input test under $testRoot"
    Set-Content -LiteralPath $copySource -Value "Safe File Undo live owned input copy validation"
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

    Write-LiveLog "Starting Safe File Undo owned-input tray."
    $tray = Start-SafeOpsTray -Exe $safeOpsDesktopExe -AppDataRoot $appDataRoot -InstanceSuffix $instanceSuffix -TraceRoot $testRoot
    Start-Sleep -Seconds 2
    if ($tray.HasExited) {
        throw "Safe File Undo owned-input tray exited early with code $($tray.ExitCode)."
    }
    Wait-ForExplorerOperationTracking -TracePath $tracePath -CtrlZTracePath $ctrlZTracePath

    Write-LiveLog "Proving Explorer Ctrl+C then Ctrl+V copy ownership."
    Focus-ExplorerSelection -Path $copySource | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlC()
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

    Write-LiveLog "Proving Explorer Ctrl+C then Ctrl+V overwrite ownership."
    Focus-ExplorerSelection -Path $overwriteSource | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlC()
    Start-Sleep -Milliseconds 750

    Focus-ExplorerFolder -Folder $destinationRoot | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlV()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer Ctrl+V overwrite"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and ((Get-Content -LiteralPath $overwriteDestination -ErrorAction SilentlyContinue) -ne "Safe File Undo live owned input overwrite replacement")) {
        Start-Sleep -Milliseconds 250
    }

    if ((Get-Content -LiteralPath $overwriteDestination -ErrorAction SilentlyContinue) -ne "Safe File Undo live owned input overwrite replacement") {
        throw "Safe File Undo-owned Explorer overwrite did not replace destination content: $overwriteDestination"
    }

    Write-LiveLog "Proving Explorer context-menu Copy then Paste ownership."
    $contextSourceWindow = Focus-ExplorerSelection -Path $contextSource
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextSourceWindow -CommandName "Copy" -ItemName (Split-Path -Leaf $contextSource)
    Start-Sleep -Milliseconds 750

    $contextDestinationWindow = Focus-ExplorerFolder -Folder $contextDestinationRoot
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextDestinationWindow -CommandName "Paste" -ItemName ""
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
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextCutSourceWindow -CommandName "Cut" -ItemName (Split-Path -Leaf $contextCutSource)
    Start-Sleep -Milliseconds 750

    $contextDestinationWindow = Focus-ExplorerFolder -Folder $contextDestinationRoot
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextDestinationWindow -CommandName "Paste" -ItemName ""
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

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $contextDeleteSource)) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $contextDeleteSource) {
        throw "Safe File Undo-owned Explorer context-menu Delete did not remove $contextDeleteSource"
    }

    Write-LiveLog "Proving Explorer context-menu Rename ownership."
    $contextRenameWindow = Focus-ExplorerSelection -Path $contextRenameSource
    Invoke-ExplorerContextMenuCommand -ExplorerWindow $contextRenameWindow -CommandName "Rename" -ItemName (Split-Path -Leaf $contextRenameSource)
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer context-menu rename start"
    Rename-ExplorerInlineSelection -NewName (Split-Path -Leaf $contextRenameDestination)
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer context-menu rename commit"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $contextRenameDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $contextRenameDestination) -or (Test-Path -LiteralPath $contextRenameSource)) {
        throw "Safe File Undo-owned Explorer context-menu Rename did not rename exactly from $contextRenameSource to $contextRenameDestination"
    }

    Write-LiveLog "Proving Explorer command-bar Copy then Paste ownership."
    $commandCopyWindow = Focus-ExplorerSelection -Path $commandCopySource
    Invoke-ExplorerCommandButton -ExplorerWindow $commandCopyWindow -CommandName "Copy"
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

    Write-LiveLog "Proving Explorer command-bar Cut then Paste ownership."
    $commandCutWindow = Focus-ExplorerSelection -Path $commandCutSource
    Invoke-ExplorerCommandButton -ExplorerWindow $commandCutWindow -CommandName "Cut"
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

    Write-LiveLog "Proving Explorer command-bar Delete ownership."
    $commandDeleteWindow = Focus-ExplorerSelection -Path $commandDeleteSource
    Invoke-ExplorerCommandButton -ExplorerWindow $commandDeleteWindow -CommandName "Delete"
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer command-bar delete"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $commandDeleteSource)) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $commandDeleteSource) {
        throw "Safe File Undo-owned Explorer command-bar Delete did not remove $commandDeleteSource"
    }

    Write-LiveLog "Proving Explorer command-bar Rename ownership."
    $commandRenameWindow = Focus-ExplorerSelection -Path $commandRenameSource
    Invoke-ExplorerCommandButton -ExplorerWindow $commandRenameWindow -CommandName "Rename"
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer command-bar rename start"
    Rename-ExplorerInlineSelection -NewName (Split-Path -Leaf $commandRenameDestination)
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer command-bar rename commit"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $commandRenameDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $commandRenameDestination) -or (Test-Path -LiteralPath $commandRenameSource)) {
        throw "Safe File Undo-owned Explorer command-bar Rename did not rename exactly from $commandRenameSource to $commandRenameDestination"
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
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer drag/drop"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and -not (Test-Path -LiteralPath $dragDestination)) {
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path -LiteralPath $dragDestination) -or (Test-Path -LiteralPath $dragSource)) {
        throw "Safe File Undo-owned Explorer drag/drop did not move exactly from $dragSource to $dragDestination"
    }

    Write-LiveLog "Proving Explorer Ctrl+X then Ctrl+V move ownership."
    Focus-ExplorerSelection -Path $moveSource | Out-Null
    [SafeOpsOwnedInputNative]::SendCtrlX()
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
    Focus-ExplorerSelection -Path $deleteSource | Out-Null
    [SafeOpsOwnedInputNative]::SendDelete()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer Delete"

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and (Test-Path -LiteralPath $deleteSource)) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $deleteSource) {
        throw "Safe File Undo-owned Explorer Delete did not remove $deleteSource"
    }

    Write-LiveLog "Proving Explorer F2 rename ownership."
    Focus-ExplorerSelection -Path $renameSource | Out-Null
    [SafeOpsOwnedInputNative]::SendF2()
    Assert-NoAutomaticSafeOpsWindow -Context "Explorer F2 rename start"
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

    Write-LiveLog "Proving Explorer Ctrl+Z prompt after normal owned Explorer operations."
    Focus-ExplorerFolder -Folder $sourceRoot | Out-Null
    if (-not (Test-Path -LiteralPath $inlineRenameDestination) -or (Test-Path -LiteralPath $inlineRenameSource)) {
        throw "Ctrl+Z precondition failed before pressing Ctrl+Z: expected renamed destination to exist and source to be absent."
    }

    [SafeOpsOwnedInputNative]::SendCtrlZ()
    $ctrlZDialog = Wait-ForNamedWindow -Name "Safe File Undo Ctrl+Z"
    if ($ctrlZDialog -eq $null) {
        throw "Explorer Ctrl+Z did not show the Safe File Undo Ctrl+Z dialog after owned Explorer operations."
    }

    if (-not (Test-Path -LiteralPath $inlineRenameDestination) -or (Test-Path -LiteralPath $inlineRenameSource)) {
        throw "Explorer native Ctrl+Z mutated files before Safe File Undo approval. Destination: $inlineRenameDestination Source: $inlineRenameSource"
    }

    $ctrlZScreenshotPath = Join-Path $testRoot "ctrl-z-dialog.png"
    Save-ElementScreenshot -Element $ctrlZDialog -Path $ctrlZScreenshotPath
    Write-LiveLog "Captured Ctrl+Z prompt screenshot: $ctrlZScreenshotPath"

    Assert-CtrlZDialogContract `
        -Dialog $ctrlZDialog `
        -ExpectedTitle "Undo rename?" `
        -ExpectedAction "Rename back" `
        -ExpectedItem (Split-Path -Leaf $inlineRenameDestination) `
        -ForbiddenFullPath $inlineRenameDestination

    Invoke-CtrlZReject -Dialog $ctrlZDialog
    Start-Sleep -Milliseconds 500

    if (-not (Test-Path -LiteralPath $inlineRenameDestination) -or (Test-Path -LiteralPath $inlineRenameSource)) {
        throw "Reject changed files after Safe File Undo Ctrl+Z prompt. Destination: $inlineRenameDestination Source: $inlineRenameSource"
    }

    Stop-LiveTray -Process $tray

    Write-LiveLog "Checking Safe File Undo history."
    $history = Invoke-SafeOpsHistoryWithRetry -Exe $safeOpsExe -AppDataRoot $appDataRoot -InstanceSuffix $instanceSuffix
    foreach ($operation in @("Copy", "Move", "Delete", "Rename")) {
        if ($history -notmatch $operation) {
            throw "Safe File Undo history did not show $operation. History: $history"
        }
    }

    if ($history -notmatch [regex]::Escape((Split-Path -Leaf $overwriteDestination))) {
        throw "Safe File Undo history did not show the overwrite target. History: $history"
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
            $ctrlZScreenshot = Join-Path $testRoot "ctrl-z-dialog.png"
            if (Test-Path -LiteralPath $ctrlZScreenshot) {
                Copy-Item -LiteralPath $ctrlZScreenshot -Destination (Join-Path $externalLogRoot "ctrl-z-dialog.png") -Force -ErrorAction SilentlyContinue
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
