using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.CSharp.RuntimeBinder;
using Forms = System.Windows.Forms;

namespace SafeOps.Desktop;

internal enum ExplorerCtrlZAction
{
    ForwardNativeCtrlZ,
    ForwardNativeCtrlShiftZ,
    BlockTrackingMiss,
    ShowSafeOpsUndo
}

internal static class ExplorerCtrlZDecision
{
    public static ExplorerCtrlZAction Decide(bool isFileExplorerWindowFocused, bool hasOwnedUndo, bool explorerUndoActive)
    {
        if (!isFileExplorerWindowFocused)
        {
            return ExplorerCtrlZAction.ForwardNativeCtrlZ;
        }

        if (hasOwnedUndo)
        {
            return ExplorerCtrlZAction.ShowSafeOpsUndo;
        }

        return ExplorerCtrlZAction.ForwardNativeCtrlZ;
    }
}

public sealed class ExplorerCtrlZBridge : IDisposable
{
    private const string TracePathEnvironmentVariable = "SAFEOPS_CTRLZ_TRACE";
    private const int HotKeyId = 0x5afe;
    private const int RedoHotKeyId = 0x5aff;
    private const int WmHotKey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const ushort VirtualKeyControl = 0x11;
    private const ushort VirtualKeyShift = 0x10;
    private const ushort VirtualKeyZ = 0x5A;
    private const uint KeyEventFKeyUp = 0x0002;
    private const int InputKeyboard = 1;

    private static readonly string[] FileExplorerWindowClasses = ["CabinetWClass", "ExploreWClass"];
    private static readonly string[] NonFileSystemExplorerTitles =
    [
        "Control Panel",
        "Recycle Bin",
        "Network",
        "This PC",
        "Quick access",
        "Home"
    ];

    private readonly SafeOpsWorkspace _workspace;
    private readonly Action<OwnedUndoPreview> _showOwnedUndo;
    private readonly Action<OwnedUndoPreview> _showOwnedRedo;
    private readonly Action? _prepareOwnedState;
    private readonly HotKeyWindow _window;
    private bool _undoRegistered;
    private bool _redoRegistered;
    private bool _disposed;

    public ExplorerCtrlZBridge(
        SafeOpsWorkspace workspace,
        Action<OwnedUndoPreview> showOwnedUndo,
        Action<OwnedUndoPreview> showOwnedRedo,
        Action? prepareOwnedState = null)
    {
        _workspace = workspace;
        _showOwnedUndo = showOwnedUndo;
        _showOwnedRedo = showOwnedRedo;
        _prepareOwnedState = prepareOwnedState;
        _window = new HotKeyWindow(this);
        _undoRegistered = TryRegisterHotKeyWithRetry(HotKeyId, ModControl | ModNoRepeat, VirtualKeyZ, "Ctrl+Z");
        if (!_undoRegistered)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Safe File Undo could not register Explorer Ctrl+Z interception.");
        }

        _redoRegistered = TryRegisterHotKeyWithRetry(RedoHotKeyId, ModControl | ModShift | ModNoRepeat, VirtualKeyZ, "Ctrl+Shift+Z");
        if (!_redoRegistered)
        {
            Unregister();
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Safe File Undo could not register Explorer Ctrl+Shift+Z interception.");
        }

        Trace("registered");
    }

    public bool IsRegistered => _undoRegistered && _redoRegistered;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Unregister();
        _window.DestroyHandle();
        _disposed = true;
    }

    internal void HandleHotKeyForSelfTest(bool isFileExplorerWindowFocused)
    {
        HandleUndoHotKey(isFileExplorerWindowFocused, forwardNativeCtrlZ: false);
    }

    internal void HandleRedoHotKeyForSelfTest(bool isFileExplorerWindowFocused)
    {
        HandleRedoHotKey(isFileExplorerWindowFocused, forwardNativeCtrlShiftZ: false);
    }

    private void HandleUndoHotKey()
    {
        Trace("hotkey");
        HandleUndoHotKey(IsFileExplorerFileSystemWindowFocused(), forwardNativeCtrlZ: true);
    }

    private void HandleUndoHotKey(bool isFileExplorerWindowFocused, bool forwardNativeCtrlZ)
    {
        if (isFileExplorerWindowFocused)
        {
            PrepareOwnedState();
        }

        OwnedUndoPreview? ownedUndo = _workspace.FindMostRecentAvailableUndoPreview();
        bool explorerUndoActive = isFileExplorerWindowFocused && IsExplorerUndoSignalActive();
        ExplorerCtrlZAction action = ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused, ownedUndo is not null, explorerUndoActive);
        Trace($"decision focused={isFileExplorerWindowFocused} ownedUndo={ownedUndo is not null} explorerUndoActive={explorerUndoActive} action={action}");
        if (action == ExplorerCtrlZAction.ShowSafeOpsUndo && ownedUndo is not null)
        {
            _showOwnedUndo(ownedUndo);
            return;
        }

        if (action == ExplorerCtrlZAction.BlockTrackingMiss)
        {
            Trace("tracking-miss-blocked-native-undo");
            return;
        }

        if (forwardNativeCtrlZ)
        {
            ForwardCtrlZ();
        }
    }

    private void HandleRedoHotKey()
    {
        Trace("redo-hotkey");
        HandleRedoHotKey(IsFileExplorerFileSystemWindowFocused(), forwardNativeCtrlShiftZ: true);
    }

    private void HandleRedoHotKey(bool isFileExplorerWindowFocused, bool forwardNativeCtrlShiftZ)
    {
        if (isFileExplorerWindowFocused)
        {
            PrepareOwnedState();
        }

        OwnedUndoPreview? ownedRedo = _workspace.FindMostRecentAvailableRedoPreview();
        bool explorerRedoActive = isFileExplorerWindowFocused && IsExplorerRedoSignalActive();
        ExplorerCtrlZAction action = DecideRedo(isFileExplorerWindowFocused, ownedRedo is not null, explorerRedoActive);
        Trace($"redo-decision focused={isFileExplorerWindowFocused} ownedRedo={ownedRedo is not null} explorerRedoActive={explorerRedoActive} action={action}");
        if (action == ExplorerCtrlZAction.ShowSafeOpsUndo && ownedRedo is not null)
        {
            _showOwnedRedo(ownedRedo);
            return;
        }

        if (action == ExplorerCtrlZAction.BlockTrackingMiss)
        {
            Trace("redo-tracking-miss-blocked-native-redo");
            return;
        }

        if (forwardNativeCtrlShiftZ)
        {
            ForwardCtrlShiftZ();
        }
    }

    private static ExplorerCtrlZAction DecideRedo(bool isFileExplorerWindowFocused, bool hasOwnedRedo, bool explorerRedoActive)
    {
        if (!isFileExplorerWindowFocused)
        {
            return ExplorerCtrlZAction.ForwardNativeCtrlShiftZ;
        }

        if (hasOwnedRedo)
        {
            return ExplorerCtrlZAction.ShowSafeOpsUndo;
        }

        return ExplorerCtrlZAction.ForwardNativeCtrlShiftZ;
    }

    private void PrepareOwnedState()
    {
        try
        {
            Forms.Application.DoEvents();
            _prepareOwnedState?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ExternalException)
        {
            Trace($"prepare-owned-state-failed {ex.GetType().Name}: {ex.Message}");
        }
    }

    internal static bool IsExplorerUndoSignalActive()
    {
        return IsExplorerCommandSignalActive("undo");
    }

    internal static bool IsExplorerRedoSignalActive()
    {
        return IsExplorerCommandSignalActive("redo");
    }

    private static bool IsExplorerCommandSignalActive(string commandName)
    {
        IntPtr explorerRoot = GetFocusedExplorerRootWindow();
        if (explorerRoot == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            AutomationElement root = AutomationElement.FromHandle(explorerRoot);
            var condition = new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));
            AutomationElementCollection elements = root.FindAll(TreeScope.Descendants, condition);
            foreach (AutomationElement element in elements)
            {
                string name = NormalizeAutomationName(element.Current.Name);
                if ((name == commandName || name.StartsWith(commandName + " ", StringComparison.Ordinal)) &&
                    element.Current.IsEnabled)
                {
                    Trace($"explorer-{commandName}-signal=true name={element.Current.Name}");
                    return true;
                }
            }
        }
        catch (ElementNotAvailableException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (COMException)
        {
        }

        Trace($"explorer-{commandName}-signal=false");
        return false;
    }

    private static string NormalizeAutomationName(string text)
    {
        return text
            .Replace("&", "", StringComparison.Ordinal)
            .Replace("_", "", StringComparison.Ordinal)
            .Trim()
            .ToLowerInvariant();
    }

    private void ForwardCtrlZ()
    {
        bool wasRegistered = _undoRegistered;
        if (wasRegistered)
        {
            UnregisterUndo();
        }

        try
        {
            INPUT[] inputs =
            [
                KeyboardInput(VirtualKeyControl, 0),
                KeyboardInput(VirtualKeyZ, 0),
                KeyboardInput(VirtualKeyZ, KeyEventFKeyUp),
                KeyboardInput(VirtualKeyControl, KeyEventFKeyUp)
            ];

            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            if (sent != inputs.Length)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Safe File Undo could not forward Ctrl+Z.");
            }
        }
        finally
        {
            if (wasRegistered && !_disposed)
            {
                _undoRegistered = TryRestoreHotKey(HotKeyId, ModControl | ModNoRepeat, VirtualKeyZ, "Ctrl+Z");
            }
        }
    }

    private void ForwardCtrlShiftZ()
    {
        bool wasRegistered = _redoRegistered;
        if (wasRegistered)
        {
            UnregisterRedo();
        }

        try
        {
            INPUT[] inputs =
            [
                KeyboardInput(VirtualKeyControl, 0),
                KeyboardInput(VirtualKeyShift, 0),
                KeyboardInput(VirtualKeyZ, 0),
                KeyboardInput(VirtualKeyZ, KeyEventFKeyUp),
                KeyboardInput(VirtualKeyShift, KeyEventFKeyUp),
                KeyboardInput(VirtualKeyControl, KeyEventFKeyUp)
            ];

            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            if (sent != inputs.Length)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Safe File Undo could not forward Ctrl+Shift+Z.");
            }
        }
        finally
        {
            if (wasRegistered && !_disposed)
            {
                _redoRegistered = TryRestoreHotKey(RedoHotKeyId, ModControl | ModShift | ModNoRepeat, VirtualKeyZ, "Ctrl+Shift+Z");
            }
        }
    }

    private bool TryRestoreHotKey(int id, uint modifiers, uint virtualKey, string label)
    {
        return TryRegisterHotKeyWithRetry(id, modifiers, virtualKey, label);
    }

    private bool TryRegisterHotKeyWithRetry(int id, uint modifiers, uint virtualKey, string label)
    {
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            if (RegisterHotKey(_window.Handle, id, modifiers, virtualKey))
            {
                if (attempt > 1)
                {
                    Trace($"register-hotkey label={label} attempt={attempt} result=success");
                }

                return true;
            }

            int error = Marshal.GetLastWin32Error();
            Trace($"register-hotkey label={label} attempt={attempt} result=failed error={error}");
            Thread.Sleep(25 * attempt);
        }

        Trace($"register-hotkey label={label} result=unregistered");
        return false;
    }

    private void Unregister()
    {
        UnregisterUndo();
        UnregisterRedo();
    }

    private void UnregisterUndo()
    {
        if (!_undoRegistered)
        {
            return;
        }

        UnregisterHotKey(_window.Handle, HotKeyId);
        _undoRegistered = false;
    }

    private void UnregisterRedo()
    {
        if (!_redoRegistered)
        {
            return;
        }

        UnregisterHotKey(_window.Handle, RedoHotKeyId);
        _redoRegistered = false;
    }

    internal static bool IsFileExplorerFileSystemWindowFocused()
    {
        return IsFileExplorerFileSystemWindowFocused(allowTextInputFocus: false);
    }

    internal static bool IsFileExplorerFileSystemWindowFocused(bool allowTextInputFocus)
    {
        IntPtr explorerRoot = GetFocusedExplorerRootWindow();
        if (explorerRoot == IntPtr.Zero)
        {
            Trace("focused=false reason=no-focused-explorer-root");
            return false;
        }

        if (IsKnownNonFileSystemExplorerTitle(GetWindowTitle(explorerRoot)))
        {
            Trace($"focused=false reason=known-non-filesystem title={GetWindowTitle(explorerRoot)}");
            return false;
        }

        _ = GetWindowThreadProcessId(explorerRoot, out uint processId);
        if (processId == 0)
        {
            Trace("focused=false reason=no-process");
            return false;
        }

        try
        {
            using Process process = Process.GetProcessById((int)processId);
            bool isExplorer = string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
            if (isExplorer && !allowTextInputFocus && IsExplorerTextInputFocused(explorerRoot))
            {
                Trace($"focused=false reason=text-input title={GetWindowTitle(explorerRoot)}");
                return false;
            }

            Trace($"focused={isExplorer} class={GetWindowClassName(explorerRoot)} title={GetWindowTitle(explorerRoot)} process={process.ProcessName}");
            return isExplorer;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    private static bool IsExplorerTextInputFocused(IntPtr explorerRoot)
    {
        _ = GetWindowThreadProcessId(explorerRoot, out uint threadId);
        if (threadId != 0)
        {
            var info = new GUITHREADINFO
            {
                Size = Marshal.SizeOf<GUITHREADINFO>()
            };
            if (GetGUIThreadInfo(threadId, ref info) &&
                info.Focus != IntPtr.Zero &&
                string.Equals(GetWindowClassName(info.Focus), "Edit", StringComparison.Ordinal))
            {
                return true;
            }
        }

        try
        {
            AutomationElement focused = AutomationElement.FocusedElement;
            return focused.Current.ControlType == ControlType.Edit;
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (COMException)
        {
            return false;
        }
    }

    private static void Trace(string message)
    {
        string? tracePath = Environment.GetEnvironmentVariable(TracePathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(tracePath))
        {
            return;
        }

        try
        {
            File.AppendAllText(tracePath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    internal static IntPtr GetFocusedExplorerRootWindow()
    {
        IntPtr foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        IntPtr threadWindow = TryGetForegroundThreadExplorerWindow(foregroundWindow);
        if (threadWindow != IntPtr.Zero)
        {
            return threadWindow;
        }

        IntPtr rootWindow = GetRootWindow(foregroundWindow);

        if (FileExplorerWindowClasses.Contains(GetWindowClassName(rootWindow), StringComparer.Ordinal))
        {
            return rootWindow;
        }

        IntPtr shellWindow = TryResolveFocusedShellExplorerWindow(foregroundWindow, rootWindow);
        if (shellWindow != IntPtr.Zero)
        {
            return shellWindow;
        }

        Trace($"focused-root unavailable foregroundClass={GetWindowClassName(foregroundWindow)} foregroundTitle={GetWindowTitle(foregroundWindow)} rootClass={GetWindowClassName(rootWindow)} rootTitle={GetWindowTitle(rootWindow)}");
        return IntPtr.Zero;
    }

    private static IntPtr TryGetForegroundThreadExplorerWindow(IntPtr foregroundWindow)
    {
        _ = GetWindowThreadProcessId(foregroundWindow, out uint threadId);
        if (threadId == 0)
        {
            return IntPtr.Zero;
        }

        var info = new GUITHREADINFO
        {
            Size = Marshal.SizeOf<GUITHREADINFO>()
        };
        if (!GetGUIThreadInfo(threadId, ref info))
        {
            return IntPtr.Zero;
        }

        foreach (IntPtr candidate in new[] { info.Active, info.Focus, info.Capture, info.MenuOwner, foregroundWindow })
        {
            IntPtr root = GetRootWindow(candidate);
            if (root != IntPtr.Zero && FileExplorerWindowClasses.Contains(GetWindowClassName(root), StringComparer.Ordinal))
            {
                return root;
            }
        }

        return IntPtr.Zero;
    }

    private static IntPtr GetRootWindow(IntPtr window)
    {
        if (window == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        IntPtr rootWindow = GetAncestor(window, GetAncestorRoot);
        return rootWindow == IntPtr.Zero ? window : rootWindow;
    }

    private static IntPtr TryResolveFocusedShellExplorerWindow(IntPtr foregroundWindow, IntPtr rootWindow)
    {
        Type? shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null)
        {
            return IntPtr.Zero;
        }

        try
        {
            dynamic shell = Activator.CreateInstance(shellType)!;
            foreach (dynamic window in shell.Windows())
            {
                IntPtr shellWindow = new(Convert.ToInt64(window.HWND));
                if (IsSameOrRelatedWindow(shellWindow, foregroundWindow) ||
                    IsSameOrRelatedWindow(shellWindow, rootWindow))
                {
                    Trace($"focused-root shell-match class={GetWindowClassName(shellWindow)} title={GetWindowTitle(shellWindow)}");
                    return shellWindow;
                }
            }
        }
        catch (COMException)
        {
        }
        catch (RuntimeBinderException)
        {
        }
        catch (InvalidCastException)
        {
        }

        return IntPtr.Zero;
    }

    private static bool IsSameOrRelatedWindow(IntPtr shellWindow, IntPtr candidate)
    {
        if (shellWindow == IntPtr.Zero || candidate == IntPtr.Zero)
        {
            return false;
        }

        return shellWindow == candidate ||
            IsChild(shellWindow, candidate) ||
            IsChild(candidate, shellWindow);
    }

    private static string GetWindowClassName(IntPtr window)
    {
        Span<char> buffer = stackalloc char[256];
        int length = GetClassName(window, ref MemoryMarshal.GetReference(buffer), buffer.Length);
        return length <= 0 ? string.Empty : new string(buffer[..length]);
    }

    private static string GetWindowTitle(IntPtr window)
    {
        int length = GetWindowTextLength(window);
        if (length <= 0)
        {
            return string.Empty;
        }

        char[] buffer = new char[length + 1];
        int copied = GetWindowText(window, buffer, buffer.Length);
        return copied <= 0 ? string.Empty : new string(buffer, 0, copied);
    }

    private static bool IsKnownNonFileSystemExplorerTitle(string title)
    {
        return NonFileSystemExplorerTitles.Any(candidate =>
            string.Equals(title, candidate, StringComparison.OrdinalIgnoreCase));
    }

    private static INPUT KeyboardInput(ushort virtualKey, uint flags)
    {
        return new INPUT
        {
            Type = InputKeyboard,
            Data = new INPUTUNION
            {
                Keyboard = new KEYBDINPUT
                {
                    VirtualKey = virtualKey,
                    Scan = 0,
                    Flags = flags,
                    Time = 0,
                    ExtraInfo = UIntPtr.Zero
                }
            }
        };
    }

    private sealed class HotKeyWindow : Forms.NativeWindow
    {
        private readonly ExplorerCtrlZBridge _owner;

        public HotKeyWindow(ExplorerCtrlZBridge owner)
        {
            _owner = owner;
            CreateHandle(new Forms.CreateParams());
        }

        protected override void WndProc(ref Forms.Message message)
        {
            if (message.Msg == WmHotKey && message.WParam.ToInt32() == HotKeyId)
            {
                _owner.HandleUndoHotKey();
                return;
            }

            if (message.Msg == WmHotKey && message.WParam.ToInt32() == RedoHotKeyId)
            {
                _owner.HandleRedoHotKey();
                return;
            }

            base.WndProc(ref message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public int Type;
        public INPUTUNION Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)]
        public KEYBDINPUT Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int Size;
        public int Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public RECT CaretRect;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private const uint GetAncestorRoot = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr parent, IntPtr child);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hWnd, ref char className, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, INPUT[] inputs, int inputSize);
}
