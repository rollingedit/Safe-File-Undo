using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace SafeOps.Desktop;

internal enum ExplorerCtrlZAction
{
    ForwardNativeCtrlZ,
    BlockUnavailable,
    ShowSafeOpsUndo
}

internal static class ExplorerCtrlZDecision
{
    public static ExplorerCtrlZAction Decide(bool isFileExplorerWindowFocused, bool hasOwnedUndo)
    {
        if (!isFileExplorerWindowFocused)
        {
            return ExplorerCtrlZAction.ForwardNativeCtrlZ;
        }

        return hasOwnedUndo
            ? ExplorerCtrlZAction.ShowSafeOpsUndo
            : ExplorerCtrlZAction.BlockUnavailable;
    }
}

public sealed class ExplorerCtrlZBridge : IDisposable
{
    private const string TracePathEnvironmentVariable = "SAFEOPS_CTRLZ_TRACE";
    private const int HotKeyId = 0x5afe;
    private const int WmHotKey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const ushort VirtualKeyControl = 0x11;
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
    private readonly Action _showUnavailable;
    private readonly HotKeyWindow _window;
    private bool _registered;
    private bool _disposed;

    public ExplorerCtrlZBridge(SafeOpsWorkspace workspace, Action<OwnedUndoPreview> showOwnedUndo, Action showUnavailable)
    {
        _workspace = workspace;
        _showOwnedUndo = showOwnedUndo;
        _showUnavailable = showUnavailable;
        _window = new HotKeyWindow(this);
        _registered = RegisterHotKey(_window.Handle, HotKeyId, ModControl | ModNoRepeat, VirtualKeyZ);
        if (!_registered)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Safe File Undo could not register Explorer Ctrl+Z interception.");
        }

        Trace("registered");
    }

    public bool IsRegistered => _registered;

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
        HandleHotKey(isFileExplorerWindowFocused, forwardNativeCtrlZ: false);
    }

    private void HandleHotKey()
    {
        Trace("hotkey");
        HandleHotKey(IsFileExplorerFileSystemWindowFocused(), forwardNativeCtrlZ: true);
    }

    private void HandleHotKey(bool isFileExplorerWindowFocused, bool forwardNativeCtrlZ)
    {
        OwnedUndoPreview? ownedUndo = _workspace.FindMostRecentAvailableUndoPreview();
        ExplorerCtrlZAction action = ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused, ownedUndo is not null);
        Trace($"decision focused={isFileExplorerWindowFocused} ownedUndo={ownedUndo is not null} action={action}");
        if (action == ExplorerCtrlZAction.ShowSafeOpsUndo && ownedUndo is not null)
        {
            _showOwnedUndo(ownedUndo);
            return;
        }

        if (action == ExplorerCtrlZAction.BlockUnavailable)
        {
            _showUnavailable();
            return;
        }

        if (forwardNativeCtrlZ)
        {
            ForwardCtrlZ();
        }
    }

    private void ForwardCtrlZ()
    {
        bool wasRegistered = _registered;
        if (wasRegistered)
        {
            Unregister();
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
                _registered = RegisterHotKey(_window.Handle, HotKeyId, ModControl | ModNoRepeat, VirtualKeyZ);
                if (!_registered)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Safe File Undo could not restore Explorer Ctrl+Z interception.");
                }
            }
        }
    }

    private void Unregister()
    {
        if (!_registered)
        {
            return;
        }

        UnregisterHotKey(_window.Handle, HotKeyId);
        _registered = false;
    }

    internal static bool IsFileExplorerFileSystemWindowFocused()
    {
        IntPtr foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == IntPtr.Zero)
        {
            Trace("focused=false reason=no-foreground");
            return false;
        }

        IntPtr rootWindow = GetAncestor(foregroundWindow, GetAncestorRoot);
        if (rootWindow != IntPtr.Zero)
        {
            foregroundWindow = rootWindow;
        }

        if (!FileExplorerWindowClasses.Contains(GetWindowClassName(foregroundWindow), StringComparer.Ordinal))
        {
            Trace($"focused=false reason=class class={GetWindowClassName(foregroundWindow)} title={GetWindowTitle(foregroundWindow)}");
            return false;
        }

        if (IsKnownNonFileSystemExplorerTitle(GetWindowTitle(foregroundWindow)))
        {
            Trace($"focused=false reason=known-non-filesystem title={GetWindowTitle(foregroundWindow)}");
            return false;
        }

        _ = GetWindowThreadProcessId(foregroundWindow, out uint processId);
        if (processId == 0)
        {
            Trace("focused=false reason=no-process");
            return false;
        }

        try
        {
            using Process process = Process.GetProcessById((int)processId);
            bool isExplorer = string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
            Trace($"focused={isExplorer} class={GetWindowClassName(foregroundWindow)} title={GetWindowTitle(foregroundWindow)} process={process.ProcessName}");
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

        IntPtr rootWindow = GetAncestor(foregroundWindow, GetAncestorRoot);
        return rootWindow == IntPtr.Zero ? foregroundWindow : rootWindow;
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
                _owner.HandleHotKey();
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hWnd, ref char className, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, INPUT[] inputs, int inputSize);
}
