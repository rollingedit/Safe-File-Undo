using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Microsoft.CSharp.RuntimeBinder;
using WpfClipboard = System.Windows.Clipboard;

namespace SafeOps.Desktop;

public sealed class ExplorerOwnedInputBridge : IDisposable
{
    private const string TracePathEnvironmentVariable = "SAFEOPS_OWNED_INPUT_TRACE";
    private const string SafeOpsDropEffectFormat = "SafeOps Preferred DropEffect";
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const int WmRButtonUp = 0x0205;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmMouseMove = 0x0200;
    private const ushort VirtualKeyControl = 0x11;
    private const ushort VirtualKeyC = 0x43;
    private const ushort VirtualKeyX = 0x58;
    private const ushort VirtualKeyV = 0x56;
    private const ushort VirtualKeyDelete = 0x2E;
    private const ushort VirtualKeyF2 = 0x71;
    private const ushort VirtualKeyReturn = 0x0D;
    private const ushort VirtualKeyEscape = 0x1B;
    private const ushort VirtualKeyShift = 0x10;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const int InputKeyboard = 1;

    private readonly SafeOpsWorkspace _workspace;
    private readonly LowLevelHookProc _keyboardCallback;
    private readonly LowLevelHookProc _mouseCallback;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private ExplorerContext? _contextMenuContext;
    private DragCandidate? _dragCandidate;
    private SlowClickCandidate? _slowClickCandidate;
    private string? _lastSingleSelectionPath;
    private string? _pendingRenamePath;
    private int _busy;
    private int _replayingKeyboard;
    private int _replayingMouseClick;
    private bool _disposed;

    public ExplorerOwnedInputBridge(SafeOpsWorkspace workspace)
    {
        _workspace = workspace;
        _keyboardCallback = KeyboardHookCallback;
        _mouseCallback = MouseHookCallback;

        using Process currentProcess = Process.GetCurrentProcess();
        using ProcessModule? currentModule = currentProcess.MainModule;
        IntPtr module = GetModuleHandle(currentModule?.ModuleName);
        _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardCallback, module, 0);
        if (_keyboardHook == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Safe File Undo could not install the Explorer operation ownership hook.");
        }

        _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseCallback, module, 0);
        if (_mouseHook == IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Safe File Undo could not install the Explorer context-menu ownership hook.");
        }

        Trace("registered");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }

        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }

        _disposed = true;
    }

    internal bool SelfTestContextMenuSnapshotIsOneShot(string folderPath, string stalePath)
    {
        _contextMenuContext = new ExplorerContext(folderPath, [stalePath]);
        ExplorerContext? first = ConsumeContextMenuContext();
        ExplorerContext? second = ConsumeContextMenuContext();
        return first is not null &&
            first.SelectedPaths.Count == 1 &&
            string.Equals(first.SelectedPaths[0], stalePath, StringComparison.OrdinalIgnoreCase) &&
            second is null;
    }

    private IntPtr KeyboardHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0 || _disposed)
        {
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        int message = wParam.ToInt32();
        Trace($"keyboard message={message}");
        if (_replayingKeyboard != 0)
        {
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        if (message != WmKeyDown && message != WmSysKeyDown)
        {
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        int virtualKey = Marshal.ReadInt32(lParam);
        Trace($"keyboard vk={virtualKey}");
        if (virtualKey == VirtualKeyEscape && !string.IsNullOrWhiteSpace(_pendingRenamePath))
        {
            Trace($"rename cancelled path={_pendingRenamePath}");
            _pendingRenamePath = null;
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        if (virtualKey == VirtualKeyReturn &&
            !string.IsNullOrWhiteSpace(_pendingRenamePath) &&
            TryReadFocusedExplorerInlineRenameWithRetry(out string? editedName) &&
            Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
        {
            bool renameCommitted = false;
            try
            {
                renameCommitted = TryCommitInlineRename(editedName);
            }
            catch (Exception ex) when (IsRecoverableBridgeException(ex))
            {
                ShowBridgeFailure(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }

            return renameCommitted ? 1 : CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        bool controlDown = (GetAsyncKeyState(VirtualKeyControl) & 0x8000) != 0;
        ExplorerOwnedInput input = (controlDown, virtualKey) switch
        {
            (true, VirtualKeyC) => ExplorerOwnedInput.Copy,
            (true, VirtualKeyX) => ExplorerOwnedInput.Cut,
            (true, VirtualKeyV) => ExplorerOwnedInput.Paste,
            (false, VirtualKeyDelete) => ExplorerOwnedInput.Delete,
            (false, VirtualKeyF2) => ExplorerOwnedInput.Rename,
            _ => ExplorerOwnedInput.None
        };

        if (input == ExplorerOwnedInput.None)
        {
            Trace($"keyboard ignored input={input}");
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        if (input is ExplorerOwnedInput.Copy or ExplorerOwnedInput.Cut)
        {
            Trace($"keyboard normal-shortcut pass-through input={input}");
            ScheduleNativeClipboardCapture(move: input == ExplorerOwnedInput.Cut);
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        IntPtr focusedExplorer = ExplorerCtrlZBridge.GetFocusedExplorerRootWindow();
        if (focusedExplorer == IntPtr.Zero)
        {
            Trace($"keyboard ignored input={input} reason=not-file-explorer");
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        if (input == ExplorerOwnedInput.Rename)
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    CacheRenameSelection(ExplorerContext.TryReadFocused(focusedExplorer));
                }
                catch (Exception ex) when (IsRecoverableBridgeException(ex))
                {
                    Trace($"rename cache unavailable {ex.GetType().Name}: {ex.Message}");
                }
            });
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            Trace($"keyboard busy pass-through input={input}");
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        bool handled = false;
        try
        {
            handled = TryHandleOwnedInputSynchronously(input, focusedExplorer);
        }
        catch (Exception ex) when (IsRecoverableBridgeException(ex))
        {
            ShowBridgeFailure(ex);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }

        if (!handled)
        {
            Trace($"keyboard pass-through input={input}");
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        Trace($"keyboard owned input={input}");
        return 1;
    }

    private bool TryHandleOwnedInputSynchronously(ExplorerOwnedInput input, IntPtr focusedExplorer)
    {
        System.Windows.Threading.Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return TryHandleOwnedInput(input, focusedExplorer);
        }

        return dispatcher.Invoke(
            () => TryHandleOwnedInput(input, focusedExplorer),
            System.Windows.Threading.DispatcherPriority.Send,
            CancellationToken.None,
            TimeSpan.FromMilliseconds(300));
    }

    private IntPtr MouseHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0 || _disposed)
        {
            return CallNextHookEx(_mouseHook, code, wParam, lParam);
        }

        int message = wParam.ToInt32();
        if (message != WmMouseMove)
        {
            Trace($"mouse message={message}");
        }

        if (_replayingMouseClick != 0)
        {
            return CallNextHookEx(_mouseHook, code, wParam, lParam);
        }

        if (message == WmRButtonUp)
        {
            MOUSEHOOKSTRUCT rightUp = Marshal.PtrToStructure<MOUSEHOOKSTRUCT>(lParam);
            if (!IsExplorerWindowAtPoint(rightUp.Point))
            {
                return CallNextHookEx(_mouseHook, code, wParam, lParam);
            }

            _contextMenuContext = null;
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _contextMenuContext = ExplorerContext.TryReadFocused();
                }
                catch (Exception ex) when (IsRecoverableBridgeException(ex))
                {
                    Trace($"context-menu cache unavailable {ex.GetType().Name}: {ex.Message}");
                }
            });
            return CallNextHookEx(_mouseHook, code, wParam, lParam);
        }

        if (message == WmLButtonDown)
        {
            MOUSEHOOKSTRUCT mouseDown = Marshal.PtrToStructure<MOUSEHOOKSTRUCT>(lParam);
            if (!IsExplorerWindowAtPoint(mouseDown.Point))
            {
                return CallNextHookEx(_mouseHook, code, wParam, lParam);
            }

            if (!string.IsNullOrWhiteSpace(_pendingRenamePath))
            {
                DispatchPendingRenameClick(mouseDown.Point);
                return 1;
            }

            if (IsPotentialExplorerCommandSurfaceClick(mouseDown.Point))
            {
                DispatchMouseCommandClick(mouseDown.Point);
                return 1;
            }

            if (TryClaimSlowClickRename(mouseDown.Point, out IntPtr slowClickExplorerRoot))
            {
                SendFunctionKeyDelayed(VirtualKeyF2, 250, slowClickExplorerRoot);
                return 1;
            }

            _dragCandidate = null;
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    ExplorerContext? context = ExplorerContext.TryReadAtPoint(mouseDown.Point) ?? ExplorerContext.TryReadFocused();
                    string[] selected = context?.SelectedPaths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray() ?? [];
                    _lastSingleSelectionPath = selected.Length == 1 ? selected[0] : _lastSingleSelectionPath;
                    _dragCandidate = selected.Length == 0 ? null : new DragCandidate(mouseDown.Point, context!, false);
                    _slowClickCandidate = selected.Length == 1 ? new SlowClickCandidate(mouseDown.Point, Environment.TickCount64, context!) : null;
                    Trace($"drag cache selected={selected.Length} start={mouseDown.Point.X},{mouseDown.Point.Y}");
                }
                catch (Exception ex) when (IsRecoverableBridgeException(ex))
                {
                    Trace($"drag cache unavailable {ex.GetType().Name}: {ex.Message}");
                }
            });
            return CallNextHookEx(_mouseHook, code, wParam, lParam);
        }

        if (message == WmMouseMove && _dragCandidate is DragCandidate candidate)
        {
            MOUSEHOOKSTRUCT mouseMove = Marshal.PtrToStructure<MOUSEHOOKSTRUCT>(lParam);
            if (!candidate.Moved && Distance(candidate.Start, mouseMove.Point) >= 8)
            {
                _dragCandidate = candidate with { Moved = true };
            }

            return CallNextHookEx(_mouseHook, code, wParam, lParam);
        }

        if (message == WmLButtonUp && _dragCandidate is DragCandidate dragCandidate)
        {
            _dragCandidate = null;
            MOUSEHOOKSTRUCT mouseUp = Marshal.PtrToStructure<MOUSEHOOKSTRUCT>(lParam);
            Trace($"drag mouse-up moved={dragCandidate.Moved} distance={Distance(dragCandidate.Start, mouseUp.Point):F1} release={mouseUp.Point.X},{mouseUp.Point.Y}");
            if (!dragCandidate.Moved && Distance(dragCandidate.Start, mouseUp.Point) < 8)
            {
                return CallNextHookEx(_mouseHook, code, wParam, lParam);
            }

            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            {
                Trace("drag drop skipped reason=busy");
                return CallNextHookEx(_mouseHook, code, wParam, lParam);
            }

            DispatchDragDrop(dragCandidate, mouseUp.Point);
            return 1;
        }

        if (message == WmLButtonUp)
        {
            _dragCandidate = null;
        }

        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    private void DispatchPendingRenameClick(POINT point)
    {
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            bool renameCommitted = false;
            try
            {
                if (TryReadFocusedExplorerInlineRenameWithRetry(out string? editedName))
                {
                    renameCommitted = TryCommitInlineRename(editedName);
                }
            }
            catch (Exception ex) when (IsRecoverableBridgeException(ex))
            {
                ShowBridgeFailure(ex);
            }

            if (!renameCommitted)
            {
                ReplayLeftClick(point);
            }
        });
    }

    private void DispatchMouseCommandClick(POINT point)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            ReplayLeftClick(point);
            return;
        }

        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            bool commandHandled = false;
            try
            {
                ExplorerContextMenuCommand command = TryReadExplorerCommandAtPoint(point);
                if (command == ExplorerContextMenuCommand.Rename)
                {
                    ExplorerContext? context = ConsumeContextMenuContext() ?? ExplorerContext.TryReadFocused();
                    if (CacheRenameSelection(context))
                    {
                        SendFunctionKey(VirtualKeyF2);
                        commandHandled = true;
                    }
                }
                else if (command != ExplorerContextMenuCommand.None)
                {
                    ExplorerContext? context = ConsumeContextMenuContext() ?? ExplorerContext.TryReadFocused();
                    commandHandled = TryHandleContextMenuCommand(command, context);
                }
            }
            catch (Exception ex) when (IsRecoverableBridgeException(ex))
            {
                ShowBridgeFailure(ex);
            }
            finally
            {
                _contextMenuContext = null;
                Interlocked.Exchange(ref _busy, 0);
            }

            if (!commandHandled)
            {
                ReplayLeftClick(point);
            }
        });
    }

    private void DispatchDragDrop(DragCandidate dragCandidate, POINT releasePoint)
    {
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            bool dragHandled = false;
            try
            {
                dragHandled = TryHandleDragDrop(dragCandidate.Context, releasePoint);
            }
            catch (Exception ex) when (IsRecoverableBridgeException(ex))
            {
                ShowBridgeFailure(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }

            if (!dragHandled)
            {
                Trace("drag drop unavailable after mouse-up was held");
            }
        });
    }

    private bool TryClaimSlowClickRename(POINT point, out IntPtr explorerRoot)
    {
        explorerRoot = IntPtr.Zero;
        if (_slowClickCandidate is not { } candidate)
        {
            return false;
        }

        long elapsed = Environment.TickCount64 - candidate.TickCount;
        if (elapsed < 500 || elapsed > 3000 || Distance(candidate.Point, point) > 96)
        {
            return false;
        }

        string? path = candidate.Context.SelectedPaths.SingleOrDefault(item => File.Exists(item) || Directory.Exists(item));
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        _slowClickCandidate = null;
        _lastSingleSelectionPath = path;
        _pendingRenamePath = path;
        explorerRoot = GetAncestor(WindowFromPoint(point), 2);
        Trace($"slow-click rename cached path={path}");
        return true;
    }

    private bool TryHandleOwnedInput(ExplorerOwnedInput input, ExplorerContext? context = null)
    {
        context ??= ExplorerContext.TryReadFocused();
        return TryHandleOwnedInputWithContext(input, context);
    }

    private bool TryHandleOwnedInput(ExplorerOwnedInput input, IntPtr focusedExplorer)
    {
        ExplorerContext? context = ExplorerContext.TryReadFocused(focusedExplorer);
        return TryHandleOwnedInputWithContext(input, context);
    }

    private bool TryHandleOwnedInputWithContext(ExplorerOwnedInput input, ExplorerContext? context)
    {
        if (context is null)
        {
            Trace($"owned-input context unavailable input={input}");
            ShowUnavailable("Safe File Undo could not read the focused File Explorer selection.");
            return false;
        }

        Trace($"owned-input input={input} folder={context.FolderPath} selected={context.SelectedPaths.Count}");

        return input switch
        {
            ExplorerOwnedInput.Copy => TrySetClipboard(context, move: false),
            ExplorerOwnedInput.Cut => TrySetClipboard(context, move: true),
            ExplorerOwnedInput.Paste => TryHandlePaste(context),
            ExplorerOwnedInput.Delete => TryHandleDelete(context),
            ExplorerOwnedInput.Rename => CacheRenameSelection(context),
            _ => false
        };
    }

    private bool TryHandleContextMenuCommand(ExplorerContextMenuCommand command, ExplorerContext? context)
    {
        if (context is null)
        {
            ShowUnavailable("Safe File Undo could not read the File Explorer context-menu selection.");
            return false;
        }

        return command switch
        {
            ExplorerContextMenuCommand.Copy => TrySetClipboard(context, move: false),
            ExplorerContextMenuCommand.Cut => TrySetClipboard(context, move: true),
            ExplorerContextMenuCommand.Paste => TryHandlePaste(context),
            ExplorerContextMenuCommand.Delete => TryHandleDelete(context),
            ExplorerContextMenuCommand.Rename => CacheRenameSelection(context),
            _ => false
        };
    }

    private bool TryHandleDragDrop(ExplorerContext sourceContext, POINT releasePoint)
    {
        string[] selected = sourceContext.SelectedPaths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        Trace($"drag drop handle selected={selected.Length} release={releasePoint.X},{releasePoint.Y}");
        if (selected.Length == 0)
        {
            ShowUnavailable("Safe File Undo cannot prove the exact dragged file or folder.");
            return false;
        }

        string? destinationFolder = ExplorerContext.TryReadAtPoint(releasePoint)?.FolderPath ?? TryReadExplorerFolderAtPoint(releasePoint);
        Trace($"drag drop destination={destinationFolder ?? "<null>"}");
        if (string.IsNullOrWhiteSpace(destinationFolder) || !Directory.Exists(destinationFolder))
        {
            ShowUnavailable("drag/drop destination unavailable");
            return false;
        }

        if (selected.Any(path => string.Equals(Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), destinationFolder, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        bool move = ShouldMoveForDrop(selected, destinationFolder);
        foreach (string source in selected)
        {
            string destination = Path.Combine(destinationFolder, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            BrokerResult result = _workspace.RunBroker(move ? ["--safe-move", source, destination] : ["--safe-copy", source, destination]);
            if (result.ExitCode != 0)
            {
                ShowResult($"Safe File Undo could not {(move ? "move" : "copy")} {ShortPath(source)}.", result);
                return true;
            }
        }

        return true;
    }

    private static ExplorerContextMenuCommand TryReadExplorerCommandAtPoint(POINT point)
    {
        try
        {
            AutomationElement? element = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
            for (int depth = 0; element is not null && depth < 6; depth++)
            {
                ControlType controlType = element.Current.ControlType;
                Trace($"command-point controlType={controlType.ProgrammaticName} name={element.Current.Name}");
                if (controlType == ControlType.MenuItem || controlType == ControlType.Button)
                {
                    if (!IsExplorerCommandSurfaceElement(element))
                    {
                        return ExplorerContextMenuCommand.None;
                    }

                    string name = NormalizeMenuText(element.Current.Name);
                    Trace($"command-point normalized={name}");
                    return name switch
                    {
                        "copy" => ExplorerContextMenuCommand.Copy,
                        "cut" => ExplorerContextMenuCommand.Cut,
                        "paste" => ExplorerContextMenuCommand.Paste,
                        "delete" => ExplorerContextMenuCommand.Delete,
                        "rename" => ExplorerContextMenuCommand.Rename,
                        _ => ExplorerContextMenuCommand.None
                    };
                }

                element = TreeWalker.ControlViewWalker.GetParent(element);
            }

            if (element is null)
            {
                return ExplorerContextMenuCommand.None;
            }

            return ExplorerContextMenuCommand.None;
        }
        catch (ElementNotAvailableException)
        {
            return ExplorerContextMenuCommand.None;
        }
        catch (COMException)
        {
            return ExplorerContextMenuCommand.None;
        }
    }

    private static bool IsExplorerCommandSurfaceElement(AutomationElement element)
    {
        IntPtr elementWindow = IntPtr.Zero;
        try
        {
            elementWindow = new IntPtr(element.Current.NativeWindowHandle);
        }
        catch (ElementNotAvailableException)
        {
        }

        IntPtr root = elementWindow == IntPtr.Zero ? IntPtr.Zero : GetAncestor(elementWindow, 2);
        if (root != IntPtr.Zero && string.Equals(GetWindowClassName(root), "#32768", StringComparison.Ordinal))
        {
            return true;
        }

        AutomationElement? current = element;
        for (int depth = 0; current is not null && depth < 8; depth++)
        {
            string className;
            string automationId;
            string name;
            try
            {
                className = current.Current.ClassName ?? "";
                automationId = current.Current.AutomationId ?? "";
                name = current.Current.Name ?? "";
            }
            catch (ElementNotAvailableException)
            {
                return false;
            }

            if (className.IndexOf("Command", StringComparison.OrdinalIgnoreCase) >= 0 ||
                automationId.IndexOf("Command", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.Equals("Command bar", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            current = TreeWalker.ControlViewWalker.GetParent(current);
        }

        return false;
    }

    private static string NormalizeMenuText(string text)
    {
        return text
            .Replace("&", "", StringComparison.Ordinal)
            .Replace("_", "", StringComparison.Ordinal)
            .Replace("...", "", StringComparison.Ordinal)
            .Trim()
            .ToLowerInvariant();
    }

    private static string? TryReadExplorerFolderAtPoint(POINT point)
    {
        IntPtr window = WindowFromPoint(point);
        if (window == IntPtr.Zero)
        {
            Trace("folder-at-point unavailable reason=no-window");
            return null;
        }

        IntPtr root = GetAncestor(window, 2);
        if (root == IntPtr.Zero)
        {
            root = window;
        }

        Trace($"folder-at-point root={root} class={GetWindowClassName(root)} title={GetWindowTextValue(root)} point={point.X},{point.Y}");

        Type? shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null)
        {
            Trace("folder-at-point unavailable reason=no-shell-application");
            return null;
        }

        try
        {
            dynamic shell = Activator.CreateInstance(shellType)!;
            foreach (dynamic shellWindow in shell.Windows())
            {
                IntPtr shellRoot = new(Convert.ToInt64(shellWindow.HWND));
                Trace($"folder-at-point shellWindow={shellRoot} class={GetWindowClassName(shellRoot)} title={GetWindowTextValue(shellRoot)} same={IsSameExplorerWindow(shellRoot, root)}");
                if (!IsSameExplorerWindow(shellRoot, root))
                {
                    continue;
                }

                return ExplorerContext.TryGetPath(shellWindow.Document.Folder.Self);
            }
        }
        catch (COMException)
        {
            Trace("folder-at-point unavailable reason=com-exception");
        }
        catch (RuntimeBinderException)
        {
            Trace("folder-at-point unavailable reason=runtime-binder");
        }
        catch (InvalidCastException)
        {
            Trace("folder-at-point unavailable reason=invalid-cast");
        }

        Trace("folder-at-point unavailable reason=no-shell-window-match");
        return null;
    }

    private static bool IsExplorerWindowAtPoint(POINT point)
    {
        IntPtr window = WindowFromPoint(point);
        if (window == IntPtr.Zero)
        {
            return false;
        }

        IntPtr root = GetAncestor(window, 2);
        if (root == IntPtr.Zero)
        {
            root = window;
        }

        _ = GetWindowThreadProcessId(root, out uint processId);
        if (processId == 0)
        {
            return false;
        }

        try
        {
            using Process process = Process.GetProcessById((int)processId);
            return string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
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

    private static bool IsPotentialExplorerCommandSurfaceClick(POINT point)
    {
        IntPtr window = WindowFromPoint(point);
        if (window == IntPtr.Zero)
        {
            return false;
        }

        IntPtr root = GetAncestor(window, 2);
        if (root == IntPtr.Zero)
        {
            root = window;
        }

        string rootClass = GetWindowClassName(root);
        if (string.Equals(rootClass, "#32768", StringComparison.Ordinal))
        {
            return true;
        }

        if (!GetWindowRect(root, out RECT rect))
        {
            return false;
        }

        int commandBandHeight = Math.Min(180, Math.Max(96, (rect.Bottom - rect.Top) / 5));
        bool inTopCommandBand = point.Y >= rect.Top &&
            point.Y <= rect.Top + commandBandHeight &&
            point.X >= rect.Left &&
            point.X <= rect.Right;
        if (inTopCommandBand)
        {
            Trace($"mouse potential command surface point={point.X},{point.Y} root={root} class={rootClass}");
        }

        return inTopCommandBand;
    }

    private static double Distance(POINT first, POINT second)
    {
        int dx = first.X - second.X;
        int dy = first.Y - second.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private static bool TrySetClipboard(ExplorerContext context, bool move)
    {
        string[] selected = context.SelectedPaths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        if (selected.Length == 0)
        {
            ShowUnavailable(move
                ? "Safe File Undo cannot prove the exact selected file or folder to cut."
                : "Safe File Undo cannot prove the exact selected file or folder to copy.");
            return false;
        }

        var paths = new StringCollection();
        paths.AddRange(selected);
        var data = new System.Windows.DataObject();
        data.SetFileDropList(paths);
        data.SetData(SafeOpsDropEffectFormat, move ? "move" : "copy");
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(move ? 2 : 1)));
        WpfClipboard.SetDataObject(data, copy: true);
        return true;
    }

    private void ScheduleNativeClipboardCapture(bool move)
    {
        System.Windows.Application.Current.Dispatcher.BeginInvoke(async () =>
        {
            for (int retry = 0; retry < 30; retry++)
            {
                await Task.Delay(100).ConfigureAwait(true);
                try
                {
                    if (!WpfClipboard.ContainsFileDropList())
                    {
                        continue;
                    }

                    StringCollection dropList = WpfClipboard.GetFileDropList();
                    string[] selected = dropList.Cast<string>()
                        .Where(path => File.Exists(path) || Directory.Exists(path))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    if (selected.Length == 0)
                    {
                        continue;
                    }

                    var paths = new StringCollection();
                    paths.AddRange(selected);
                    var data = new System.Windows.DataObject();
                    data.SetFileDropList(paths);
                    data.SetData(SafeOpsDropEffectFormat, move ? "move" : "copy");
                    data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(move ? 2 : 1)));
                    WpfClipboard.SetDataObject(data, copy: true);
                    Trace($"native clipboard marked move={move} paths={selected.Length}");
                    return;
                }
                catch (Exception ex) when (ex is ExternalException or COMException or InvalidOperationException)
                {
                    Trace($"native clipboard mark retry {ex.GetType().Name}: {ex.Message}");
                }
            }

            Trace($"native clipboard mark unavailable move={move}");
        });
    }

    private bool TryHandlePaste(ExplorerContext context)
    {
        if (string.IsNullOrWhiteSpace(context.FolderPath) ||
            !Directory.Exists(context.FolderPath) ||
            !WpfClipboard.ContainsFileDropList())
        {
            Trace($"paste unavailable folder={context.FolderPath} containsFileDrop={WpfClipboard.ContainsFileDropList()}");
            ShowUnavailable("Safe File Undo cannot prove an exact paste operation from the current clipboard and Explorer folder.");
            return false;
        }

        StringCollection dropList = WpfClipboard.GetFileDropList();
        string[] sources = dropList.Cast<string>().Where(File.Exists).Concat(dropList.Cast<string>().Where(Directory.Exists)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Trace($"paste sources={sources.Length} destination={context.FolderPath}");
        if (sources.Length == 0)
        {
            ShowUnavailable("Safe File Undo cannot prove exact source files for this paste.");
            return false;
        }

        bool move = ClipboardPrefersMove();
        string verb = move ? "move" : "copy";
        Trace($"paste effect={(move ? "move" : "copy")}");
        foreach (string source in sources)
        {
            string destination = Path.Combine(context.FolderPath, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            BrokerResult result = RunOwnedPasteBroker(source, destination, move);
            if (result.ExitCode != 0)
            {
                ShowResult($"Safe File Undo could not {verb} {ShortPath(source)}.", result);
                return true;
            }
        }

        return true;
    }

    private BrokerResult RunOwnedPasteBroker(string source, string destination, bool move)
    {
        if (!move && File.Exists(source) && File.Exists(destination))
        {
            return _workspace.RunBroker(["--safe-replace", source, destination]);
        }

        return _workspace.RunBroker(move ? ["--safe-move", source, destination] : ["--safe-copy", source, destination]);
    }

    private bool TryHandleDelete(ExplorerContext context)
    {
        string[] selected = context.SelectedPaths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        if (selected.Length == 0)
        {
            ShowUnavailable("Safe File Undo cannot prove the exact selected file or folder to delete.");
            return false;
        }

        foreach (string path in selected)
        {
            BrokerResult result = _workspace.RunBroker(["--safe-delete", path]);
            if (result.ExitCode != 0)
            {
                ShowResult($"Safe File Undo could not delete {ShortPath(path)}.", result);
                return true;
            }
        }

        return true;
    }

    private bool CacheRenameSelection(ExplorerContext? context)
    {
        string? path = context?.SelectedPaths.SingleOrDefault(candidate => File.Exists(candidate) || Directory.Exists(candidate));
        if (string.IsNullOrWhiteSpace(path) &&
            !string.IsNullOrWhiteSpace(_lastSingleSelectionPath) &&
            (File.Exists(_lastSingleSelectionPath) || Directory.Exists(_lastSingleSelectionPath)) &&
            (string.IsNullOrWhiteSpace(context?.FolderPath) ||
                string.Equals(
                    Path.GetDirectoryName(_lastSingleSelectionPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                    context.FolderPath,
                    StringComparison.OrdinalIgnoreCase)))
        {
            path = _lastSingleSelectionPath;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            ShowUnavailable("rename selection unavailable");
            return false;
        }

        _lastSingleSelectionPath = path;
        Trace($"rename cached path={path}");
        _pendingRenamePath = path;
        return true;
    }

    private ExplorerContext? ConsumeContextMenuContext()
    {
        ExplorerContext? context = _contextMenuContext;
        _contextMenuContext = null;
        return context;
    }

    private bool TryCommitInlineRename(string editedName)
    {
        string? path = _pendingRenamePath;
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
        {
            _pendingRenamePath = null;
            ShowUnavailable("inline rename original path unavailable");
            return false;
        }

        string newName = editedName.Trim();
        if (string.IsNullOrWhiteSpace(newName) ||
            string.Equals(newName, Path.GetFileName(path), StringComparison.Ordinal))
        {
            _pendingRenamePath = null;
            SendFunctionKey(VirtualKeyEscape);
            return true;
        }

        _pendingRenamePath = null;
        Trace($"inline rename cancel native editor before owned commit path={path} newName={newName}");
        SendFunctionKey(VirtualKeyEscape);
        Thread.Sleep(100);

        BrokerResult result = _workspace.RunBroker(["--safe-rename", path, newName]);
        if (result.ExitCode != 0)
        {
            ShowResult($"Safe File Undo could not rename {ShortPath(path)}.", result);
            return true;
        }

        return true;
    }

    private static bool ClipboardPrefersMove()
    {
        try
        {
            object? safeOpsEffect = WpfClipboard.GetData(SafeOpsDropEffectFormat);
            if (safeOpsEffect is string effectText)
            {
                if (string.Equals(effectText, "move", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (string.Equals(effectText, "copy", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            object? data = WpfClipboard.GetData("Preferred DropEffect");
            byte[]? bytes = data switch
            {
                MemoryStream stream => stream.ToArray(),
                byte[] raw => raw,
                _ => null
            };

            if (bytes is { Length: >= 4 })
            {
                int effect = BitConverter.ToInt32(bytes, 0);
                return (effect & 2) != 0;
            }
        }
        catch (ExternalException)
        {
        }

        return false;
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

    private static void SendFunctionKey(ushort virtualKey)
    {
        keybd_event((byte)virtualKey, 0, 0, UIntPtr.Zero);
        keybd_event((byte)virtualKey, 0, KeyEventKeyUp, UIntPtr.Zero);
    }

    private void ReplayKeyboardInput(ExplorerOwnedInput input)
    {
        Trace($"keyboard replay input={input}");
        Interlocked.Increment(ref _replayingKeyboard);
        try
        {
            switch (input)
            {
                case ExplorerOwnedInput.Copy:
                    SendControlKey(VirtualKeyC);
                    break;
                case ExplorerOwnedInput.Cut:
                    SendControlKey(VirtualKeyX);
                    break;
                case ExplorerOwnedInput.Paste:
                    SendControlKey(VirtualKeyV);
                    break;
                case ExplorerOwnedInput.Delete:
                    SendFunctionKey(VirtualKeyDelete);
                    break;
            }
        }
        finally
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(100);
                Interlocked.Decrement(ref _replayingKeyboard);
            });
        }
    }

    private static void SendControlKey(ushort virtualKey)
    {
        keybd_event((byte)VirtualKeyControl, 0, 0, UIntPtr.Zero);
        keybd_event((byte)virtualKey, 0, 0, UIntPtr.Zero);
        keybd_event((byte)virtualKey, 0, KeyEventKeyUp, UIntPtr.Zero);
        keybd_event((byte)VirtualKeyControl, 0, KeyEventKeyUp, UIntPtr.Zero);
    }

    private static void SendFunctionKeyDelayed(ushort virtualKey, int delayMilliseconds, IntPtr foregroundWindow)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(delayMilliseconds);
            if (foregroundWindow != IntPtr.Zero)
            {
                _ = ForceForegroundWindow(foregroundWindow);
            }

            SendFunctionKey(virtualKey);
        });
    }

    private void ReplayLeftClick(POINT point)
    {
        Trace($"replay left click point={point.X},{point.Y}");
        Interlocked.Increment(ref _replayingMouseClick);
        try
        {
            _ = SetCursorPos(point.X, point.Y);
            mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
            mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        }
        finally
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(100);
                Interlocked.Decrement(ref _replayingMouseClick);
            });
        }
    }

    private static bool ForceForegroundWindow(IntPtr window)
    {
        _ = ShowWindow(window, 5);
        uint targetThread = GetWindowThreadProcessId(window, out _);
        IntPtr foreground = GetForegroundWindow();
        uint foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        uint currentThread = GetCurrentThreadId();

        if (targetThread != 0)
        {
            _ = AttachThreadInput(currentThread, targetThread, true);
        }

        if (foregroundThread != 0)
        {
            _ = AttachThreadInput(currentThread, foregroundThread, true);
        }

        bool result = SetForegroundWindow(window);

        if (foregroundThread != 0)
        {
            _ = AttachThreadInput(currentThread, foregroundThread, false);
        }

        if (targetThread != 0)
        {
            _ = AttachThreadInput(currentThread, targetThread, false);
        }

        return result;
    }

    private static bool TryReadFocusedExplorerInlineRenameWithRetry(out string editedName)
    {
        for (int readIndex = 0; readIndex < 8; readIndex++)
        {
            if (TryReadFocusedExplorerInlineRename(out editedName))
            {
                Trace($"inline rename read index={readIndex + 1} value={editedName}");
                return true;
            }

            Thread.Sleep(50);
        }

        editedName = string.Empty;
        Trace("inline rename read failed after retry");
        return false;
    }

    private static bool TryReadFocusedExplorerInlineRename(out string editedName)
    {
        editedName = string.Empty;
        IntPtr explorer = ExplorerCtrlZBridge.GetFocusedExplorerRootWindow();
        if (explorer == IntPtr.Zero)
        {
            return false;
        }

        _ = GetWindowThreadProcessId(explorer, out uint threadId);
        if (threadId == 0)
        {
            return false;
        }

        var info = new GUITHREADINFO();
        info.Size = Marshal.SizeOf<GUITHREADINFO>();
        if (!GetGUIThreadInfo(threadId, ref info) || info.Focus == IntPtr.Zero)
        {
            Trace("inline rename focus unavailable; trying automation");
            return TryReadFocusedAutomationEdit(explorer, out editedName);
        }

        Trace($"inline rename focus class={GetWindowClassName(info.Focus)} text={GetWindowTextValue(info.Focus)}");
        if (!string.Equals(GetWindowClassName(info.Focus), "Edit", StringComparison.Ordinal))
        {
            return TryReadFocusedAutomationEdit(explorer, out editedName);
        }

        editedName = GetWindowTextValue(info.Focus);
        return !string.IsNullOrWhiteSpace(editedName);
    }

    private static bool TryReadFocusedAutomationEdit(IntPtr explorerRoot, out string editedName)
    {
        editedName = string.Empty;
        try
        {
            AutomationElement focused = AutomationElement.FocusedElement;
            if (focused.Current.ControlType == ControlType.Edit &&
                TryReadAutomationEditValue(focused, out editedName))
            {
                return true;
            }

            AutomationElement root = AutomationElement.FromHandle(explorerRoot);
            AutomationElementCollection edits = root.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
            Trace($"inline rename automation edit count={edits.Count}");
            foreach (AutomationElement edit in edits)
            {
                string editName = string.Empty;
                try
                {
                    editName = edit.Current.Name;
                }
                catch (ElementNotAvailableException)
                {
                }

                Trace($"inline rename automation candidate name={editName}");
                if (TryReadAutomationEditValue(edit, out editedName))
                {
                    Trace($"inline rename automation edit name={edit.Current.Name}");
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

        return false;
    }

    private static bool TryReadAutomationEditValue(AutomationElement edit, out string editedName)
    {
        editedName = string.Empty;
        try
        {
            if (edit.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern) &&
                pattern is ValuePattern valuePattern &&
                !string.IsNullOrWhiteSpace(valuePattern.Current.Value))
            {
                editedName = valuePattern.Current.Value;
                return true;
            }

            if (!string.IsNullOrWhiteSpace(edit.Current.Name))
            {
                editedName = edit.Current.Name;
                return true;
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

        return false;
    }

    private void ShowResult(string message, BrokerResult result)
    {
        string details = string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error;
        Trace($"operation failed message={message} details={details.Trim()}");
    }

    private static void ShowUnavailable(string reason)
    {
        Trace($"operation unavailable reason={reason}");
    }

    private static void ShowBridgeFailure(Exception exception)
    {
        Trace($"operation internal failure {exception.GetType().Name}: {exception.Message}");
    }

    private static bool IsRecoverableBridgeException(Exception exception)
    {
        return exception is ExternalException
            or COMException
            or ElementNotAvailableException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or MissingMemberException
            or RuntimeBinderException
            or Win32Exception;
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

    private static bool ShouldMoveForDrop(IReadOnlyList<string> sources, string destinationFolder)
    {
        if ((GetKeyState(VirtualKeyControl) & 0x8000) != 0)
        {
            return false;
        }

        if ((GetKeyState(VirtualKeyShift) & 0x8000) != 0)
        {
            return true;
        }

        string destinationRoot = Path.GetPathRoot(Path.GetFullPath(destinationFolder)) ?? "";
        return sources.All(source => string.Equals(
            Path.GetPathRoot(Path.GetFullPath(source)) ?? "",
            destinationRoot,
            StringComparison.OrdinalIgnoreCase));
    }

    private static string ShortPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(parent))
        {
            return fullPath;
        }

        string? grandParent = Path.GetDirectoryName(parent);
        return string.IsNullOrWhiteSpace(grandParent)
            ? fullPath
            : Path.Combine("...", Path.GetFileName(parent), Path.GetFileName(fullPath));
    }

    private enum ExplorerOwnedInput
    {
        None,
        Copy,
        Cut,
        Paste,
        Delete,
        Rename
    }

    private enum ExplorerContextMenuCommand
    {
        None,
        Copy,
        Cut,
        Paste,
        Delete,
        Rename
    }

    private sealed record ExplorerContext(string? FolderPath, IReadOnlyList<string> SelectedPaths)
    {
        public static ExplorerContext? TryReadFocused()
        {
            IntPtr focusedExplorer = ExplorerCtrlZBridge.GetFocusedExplorerRootWindow();
            return TryReadFocused(focusedExplorer);
        }

        public static ExplorerContext? TryReadFocused(IntPtr focusedExplorer)
        {
            if (focusedExplorer == IntPtr.Zero)
            {
                Trace("context unavailable reason=no-focused-root");
                return null;
            }

            Trace($"context focusedRoot={focusedExplorer} class={GetWindowClassName(focusedExplorer)} title={GetWindowTextValue(focusedExplorer)}");

            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null)
            {
                Trace("context unavailable reason=no-shell-application");
                return null;
            }

            ExplorerContext? shellContext = TryReadShellContextOnSta(focusedExplorer, "focused");
            if (shellContext is not null)
            {
                return shellContext;
            }

            Trace("context unavailable reason=no-shell-window-match");
            return null;
        }

        public static ExplorerContext? TryReadAtPoint(POINT point)
        {
            IntPtr window = WindowFromPoint(point);
            if (window == IntPtr.Zero)
            {
                Trace("context unavailable reason=no-point-window");
                return null;
            }

            IntPtr root = GetAncestor(window, 2);
            if (root == IntPtr.Zero)
            {
                root = window;
            }

            Trace($"context pointRoot={root} class={GetWindowClassName(root)} title={GetWindowTextValue(root)} point={point.X},{point.Y}");

            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null)
            {
                Trace("context unavailable reason=no-shell-application");
                return null;
            }

            ExplorerContext? shellContext = TryReadShellContextOnSta(root, "point");
            if (shellContext is not null)
            {
                return shellContext;
            }

            Trace("context unavailable reason=no-point-shell-window-match");
            return null;
        }

        private static ExplorerContext? TryReadShellContextOnSta(IntPtr expectedExplorer, string scope)
        {
            ExplorerContext? result = null;
            Exception? failure = null;
            using var completed = new ManualResetEventSlim(initialState: false);
            var thread = new Thread(() =>
            {
                try
                {
                    Type? shellType = Type.GetTypeFromProgID("Shell.Application");
                    if (shellType is null)
                    {
                        Trace("context unavailable reason=no-shell-application");
                        return;
                    }

                    dynamic shell = Activator.CreateInstance(shellType)!;
                    foreach (dynamic window in shell.Windows())
                    {
                        ExplorerContext? context = TryReadShellWindowContext(window, expectedExplorer, scope);
                        if (context is not null)
                        {
                            result = context;
                            return;
                        }
                    }
                }
                catch (Exception ex) when (IsRecoverableBridgeException(ex))
                {
                    failure = ex;
                }
                finally
                {
                    completed.Set();
                }
            });

            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();

            if (!completed.Wait(TimeSpan.FromMilliseconds(300)))
            {
                Trace($"context unavailable reason=shell-sta-timeout scope={scope}");
                return null;
            }

            if (failure is COMException comException)
            {
                Trace($"context unavailable reason=com-exception hresult=0x{comException.HResult:X8} message={comException.Message}");
            }
            else if (failure is not null)
            {
                Trace($"context unavailable reason={failure.GetType().Name} message={failure.Message}");
            }

            return result;
        }

        private static ExplorerContext? TryReadShellWindowContext(dynamic window, IntPtr expectedExplorer, string scope)
        {
            try
            {
                IntPtr shellWindow = new(Convert.ToInt64(window.HWND));
                bool same = IsSameExplorerWindow(shellWindow, expectedExplorer);
                Trace($"context shellWindow={shellWindow} class={GetWindowClassName(shellWindow)} title={GetWindowTextValue(shellWindow)} scope={scope} same={same}");
                if (!same)
                {
                    return null;
                }

                dynamic document = window.Document;
                string? folder = TryGetPath(document.Folder.Self);
                var selected = new List<string>();
                foreach (dynamic item in document.SelectedItems())
                {
                    string? path = TryGetPath(item);
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        selected.Add(path);
                    }
                }

                Trace($"context resolved scope={scope} folder={folder ?? "<null>"} selected={selected.Count}");
                return new ExplorerContext(folder, selected);
            }
            catch (COMException ex)
            {
                Trace($"context shellWindow skipped scope={scope} reason=com-exception hresult=0x{ex.HResult:X8} message={ex.Message}");
            }
            catch (RuntimeBinderException ex)
            {
                Trace($"context shellWindow skipped scope={scope} reason=runtime-binder message={ex.Message}");
            }
            catch (InvalidCastException ex)
            {
                Trace($"context shellWindow skipped scope={scope} reason=invalid-cast message={ex.Message}");
            }

            return null;
        }

        public static string? TryGetPath(dynamic shellItem)
        {
            try
            {
                string? path = shellItem.Path;
                return string.IsNullOrWhiteSpace(path) ? null : path;
            }
            catch (RuntimeBinderException)
            {
                return null;
            }
            catch (COMException)
            {
                return null;
            }
            catch (InvalidCastException)
            {
                return null;
            }
        }
    }

    private sealed record DragCandidate(POINT Start, ExplorerContext Context, bool Moved);
    private sealed record SlowClickCandidate(POINT Point, long TickCount, ExplorerContext Context);

    private static bool IsSameExplorerWindow(IntPtr shellWindow, IntPtr focusedExplorer)
    {
        if (shellWindow == focusedExplorer)
        {
            return true;
        }

        IntPtr shellRoot = GetAncestor(shellWindow, 2);
        if (shellRoot != IntPtr.Zero && shellRoot == focusedExplorer)
        {
            return true;
        }

        if (IsChild(shellWindow, focusedExplorer) || IsChild(focusedExplorer, shellWindow))
        {
            return true;
        }

        _ = GetWindowThreadProcessId(shellWindow, out uint shellProcessId);
        _ = GetWindowThreadProcessId(focusedExplorer, out uint focusedProcessId);
        if (shellProcessId == 0 || shellProcessId != focusedProcessId)
        {
            Trace($"context hwnd mismatch reason=process shellPid={shellProcessId} focusedPid={focusedProcessId}");
            return false;
        }

        string shellClass = GetWindowClassName(shellWindow);
        string focusedClass = GetWindowClassName(focusedExplorer);
        if (!string.Equals(shellClass, "CabinetWClass", StringComparison.Ordinal) ||
            !string.Equals(focusedClass, "CabinetWClass", StringComparison.Ordinal))
        {
            Trace($"context hwnd mismatch reason=class shellClass={shellClass} focusedClass={focusedClass}");
            return false;
        }

        if (!GetWindowRect(shellWindow, out RECT shellRect) || !GetWindowRect(focusedExplorer, out RECT focusedRect))
        {
            Trace("context hwnd mismatch reason=rect-unavailable");
            return false;
        }

        bool overlap = RectsOverlap(shellRect, focusedRect);
        if (!overlap)
        {
            Trace($"context hwnd mismatch reason=rect shell={shellRect.Left},{shellRect.Top},{shellRect.Right},{shellRect.Bottom} focused={focusedRect.Left},{focusedRect.Top},{focusedRect.Right},{focusedRect.Bottom}");
        }

        return overlap;
    }

    private static bool RectsOverlap(RECT first, RECT second)
    {
        int left = Math.Max(first.Left, second.Left);
        int top = Math.Max(first.Top, second.Top);
        int right = Math.Min(first.Right, second.Right);
        int bottom = Math.Min(first.Bottom, second.Bottom);
        return right > left && bottom > top;
    }

    private delegate IntPtr LowLevelHookProc(int code, IntPtr wParam, IntPtr lParam);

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
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEHOOKSTRUCT
    {
        public POINT Point;
        public IntPtr Hwnd;
        public uint HitTestCode;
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
    private static extern IntPtr SetWindowsHookEx(int hookId, LowLevelHookProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hWnd, ref char className, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, INPUT[] inputs, int inputSize);

    private static string GetWindowClassName(IntPtr window)
    {
        Span<char> buffer = stackalloc char[256];
        int length = GetClassName(window, ref MemoryMarshal.GetReference(buffer), buffer.Length);
        return length <= 0 ? string.Empty : new string(buffer[..length]);
    }

    private static string GetWindowTextValue(IntPtr window)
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
}
