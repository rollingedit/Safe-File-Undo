using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.CSharp.RuntimeBinder;
using WpfClipboard = System.Windows.Clipboard;
using WpfMessageBox = System.Windows.MessageBox;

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

    private readonly SafeOpsWorkspace _workspace;
    private readonly Func<MainWindow> _openWindow;
    private readonly LowLevelHookProc _keyboardCallback;
    private readonly LowLevelHookProc _mouseCallback;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private ExplorerContext? _contextMenuContext;
    private DragCandidate? _dragCandidate;
    private SlowClickCandidate? _slowClickCandidate;
    private string? _lastSingleSelectionPath;
    private int _busy;
    private bool _disposed;

    public ExplorerOwnedInputBridge(SafeOpsWorkspace workspace, Func<MainWindow> openWindow)
    {
        _workspace = workspace;
        _openWindow = openWindow;
        _keyboardCallback = KeyboardHookCallback;
        _mouseCallback = MouseHookCallback;
        using Process currentProcess = Process.GetCurrentProcess();
        using ProcessModule? currentModule = currentProcess.MainModule;
        IntPtr module = GetModuleHandle(currentModule?.ModuleName);
        _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardCallback, module, 0);
        if (_keyboardHook == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SafeOps could not install the Explorer operation ownership hook.");
        }

        _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseCallback, module, 0);
        if (_mouseHook == IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SafeOps could not install the Explorer context-menu ownership hook.");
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

    private IntPtr KeyboardHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0 || _disposed)
        {
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        int message = wParam.ToInt32();
        Trace($"keyboard message={message}");
        if (message != WmKeyDown && message != WmSysKeyDown)
        {
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        int virtualKey = Marshal.ReadInt32(lParam);
        Trace($"keyboard vk={virtualKey}");
        if (virtualKey == VirtualKeyReturn &&
            TryReadFocusedExplorerInlineRename(out string? editedName) &&
            Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    TryCommitInlineRename(editedName);
                }
                catch (Exception ex) when (IsRecoverableBridgeException(ex))
                {
                    ShowBridgeFailure(ex);
                }
                finally
                {
                    Interlocked.Exchange(ref _busy, 0);
                }
            });
            return 1;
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

        if (!ExplorerCtrlZBridge.IsFileExplorerFileSystemWindowFocused())
        {
            Trace($"keyboard ignored input={input} reason=not-file-explorer");
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            Trace($"keyboard busy input={input}");
            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                TryHandleOwnedInput(input);
            }
            catch (Exception ex) when (IsRecoverableBridgeException(ex))
            {
                ShowBridgeFailure(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        });

        return 1;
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
        if (message == WmRButtonUp && ExplorerCtrlZBridge.IsFileExplorerFileSystemWindowFocused())
        {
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

        if (message == WmLButtonDown && IsExplorerWindowAtPoint(Marshal.PtrToStructure<MOUSEHOOKSTRUCT>(lParam).Point))
        {
            MOUSEHOOKSTRUCT mouseDown = Marshal.PtrToStructure<MOUSEHOOKSTRUCT>(lParam);
            if (TryReadFocusedExplorerInlineRename(out string? editedName) &&
                Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
            {
                System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        TryCommitInlineRename(editedName);
                    }
                    catch (Exception ex) when (IsRecoverableBridgeException(ex))
                    {
                        ShowBridgeFailure(ex);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _busy, 0);
                    }
                });
                return 1;
            }

            ExplorerContextMenuCommand command = TryReadExplorerCommandAtPoint(mouseDown.Point);
            if (command != ExplorerContextMenuCommand.None &&
                Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
            {
                System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        TryHandleContextMenuCommand(command, ExplorerContext.TryReadFocused());
                    }
                    catch (Exception ex) when (IsRecoverableBridgeException(ex))
                    {
                        ShowBridgeFailure(ex);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _busy, 0);
                    }
                });

                return 1;
            }

            if (TryClaimSlowClickRename(mouseDown.Point))
            {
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
                return 1;
            }

            System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    TryHandleDragDrop(dragCandidate.Context, mouseUp.Point);
                }
                catch (Exception ex) when (IsRecoverableBridgeException(ex))
                {
                    ShowBridgeFailure(ex);
                }
                finally
                {
                    Interlocked.Exchange(ref _busy, 0);
                }
            });

            return 1;
        }

        if (message == WmLButtonUp)
        {
            _dragCandidate = null;
        }

        if (message != WmLButtonDown)
        {
            return CallNextHookEx(_mouseHook, code, wParam, lParam);
        }

        MOUSEHOOKSTRUCT hook = Marshal.PtrToStructure<MOUSEHOOKSTRUCT>(lParam);
        ExplorerContextMenuCommand menuCommand = TryReadExplorerCommandAtPoint(hook.Point);
        if (menuCommand == ExplorerContextMenuCommand.None ||
            Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            return CallNextHookEx(_mouseHook, code, wParam, lParam);
        }

        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                ExplorerContext? context = _contextMenuContext ?? ExplorerContext.TryReadFocused();
                TryHandleContextMenuCommand(menuCommand, context);
            }
            catch (Exception ex) when (IsRecoverableBridgeException(ex))
            {
                ShowBridgeFailure(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        });

        return 1;
    }

    private bool TryClaimSlowClickRename(POINT point)
    {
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

        ExplorerContextMenuCommand commandAtPoint = TryReadExplorerCommandAtPoint(point);
        if (commandAtPoint != ExplorerContextMenuCommand.None)
        {
            return false;
        }

        _slowClickCandidate = null;
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            Trace("slow-click rename skipped reason=busy");
            return true;
        }

        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                Trace($"slow-click rename path={path}");
                TryHandleRename(candidate.Context);
            }
            catch (Exception ex) when (IsRecoverableBridgeException(ex))
            {
                ShowBridgeFailure(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        });

        return true;
    }

    private bool TryHandleOwnedInput(ExplorerOwnedInput input, ExplorerContext? context = null)
    {
        context ??= ExplorerContext.TryReadFocused();
        if (context is null)
        {
            Trace($"owned-input context unavailable input={input}");
            ShowUnavailable("SafeOps could not read the focused File Explorer selection.");
            return false;
        }

        Trace($"owned-input input={input} folder={context.FolderPath} selected={context.SelectedPaths.Count}");

        return input switch
        {
            ExplorerOwnedInput.Copy => TrySetClipboard(context, move: false),
            ExplorerOwnedInput.Cut => TrySetClipboard(context, move: true),
            ExplorerOwnedInput.Paste => TryHandlePaste(context),
            ExplorerOwnedInput.Delete => TryHandleDelete(context),
            ExplorerOwnedInput.Rename => TryHandleRename(context),
            _ => false
        };
    }

    private bool TryHandleContextMenuCommand(ExplorerContextMenuCommand command, ExplorerContext? context)
    {
        if (context is null)
        {
            ShowUnavailable("SafeOps could not read the File Explorer context-menu selection.");
            return false;
        }

        return command switch
        {
            ExplorerContextMenuCommand.Copy => TrySetClipboard(context, move: false),
            ExplorerContextMenuCommand.Cut => TrySetClipboard(context, move: true),
            ExplorerContextMenuCommand.Paste => TryHandlePaste(context),
            ExplorerContextMenuCommand.Delete => TryHandleDelete(context),
            ExplorerContextMenuCommand.Rename => TryHandleRename(context),
            _ => false
        };
    }

    private bool TryHandleDragDrop(ExplorerContext sourceContext, POINT releasePoint)
    {
        string[] selected = sourceContext.SelectedPaths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        Trace($"drag drop handle selected={selected.Length} release={releasePoint.X},{releasePoint.Y}");
        if (selected.Length == 0)
        {
            ShowUnavailable("SafeOps cannot prove the exact dragged file or folder.");
            return false;
        }

        string? destinationFolder = ExplorerContext.TryReadAtPoint(releasePoint)?.FolderPath ?? TryReadExplorerFolderAtPoint(releasePoint);
        Trace($"drag drop destination={destinationFolder ?? "<null>"}");
        if (string.IsNullOrWhiteSpace(destinationFolder) || !Directory.Exists(destinationFolder))
        {
            ShowUnavailable("SafeOps blocked Explorer drag/drop because the exact destination folder was unavailable.");
            return false;
        }

        if (selected.Any(path => string.Equals(Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), destinationFolder, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        MessageBoxResult choice = WpfMessageBox.Show(
            BuildSummary("Run this drag/drop through SafeOps?", selected, destinationFolder) + "\n\nYes: Move safely\nNo: Copy safely\nCancel: Block",
            "SafeOps",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Cancel);
        if (choice == MessageBoxResult.Cancel)
        {
            return true;
        }

        bool move = choice == MessageBoxResult.Yes;
        foreach (string source in selected)
        {
            string destination = Path.Combine(destinationFolder, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            BrokerResult result = _workspace.RunBroker(move ? ["--safe-move", source, destination] : ["--safe-copy", source, destination]);
            if (result.ExitCode != 0)
            {
                ShowResult($"SafeOps could not {(move ? "move" : "copy")} {ShortPath(source)}.", result);
                return true;
            }
        }

        ShowHistory();
        return true;
    }

    private static ExplorerContextMenuCommand TryReadExplorerCommandAtPoint(POINT point)
    {
        if (!IsExplorerCommandSurfaceAtPoint(point))
        {
            return ExplorerContextMenuCommand.None;
        }

        try
        {
            AutomationElement? element = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
            for (int depth = 0; element is not null && depth < 6; depth++)
            {
                ControlType controlType = element.Current.ControlType;
                Trace($"command-point controlType={controlType.ProgrammaticName} name={element.Current.Name}");
                if (controlType == ControlType.MenuItem || controlType == ControlType.Button)
                {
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

    private static bool IsExplorerCommandSurfaceAtPoint(POINT point)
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
                ? "SafeOps cannot prove the exact selected file or folder to cut."
                : "SafeOps cannot prove the exact selected file or folder to copy.");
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

    private bool TryHandlePaste(ExplorerContext context)
    {
        if (string.IsNullOrWhiteSpace(context.FolderPath) ||
            !Directory.Exists(context.FolderPath) ||
            !WpfClipboard.ContainsFileDropList())
        {
            Trace($"paste unavailable folder={context.FolderPath} containsFileDrop={WpfClipboard.ContainsFileDropList()}");
            ShowUnavailable("SafeOps cannot prove an exact paste operation from the current clipboard and Explorer folder.");
            return false;
        }

        StringCollection dropList = WpfClipboard.GetFileDropList();
        string[] sources = dropList.Cast<string>().Where(File.Exists).Concat(dropList.Cast<string>().Where(Directory.Exists)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Trace($"paste sources={sources.Length} destination={context.FolderPath}");
        if (sources.Length == 0)
        {
            ShowUnavailable("SafeOps cannot prove exact source files for this paste.");
            return false;
        }

        bool move = ClipboardPrefersMove();
        string verb = move ? "move" : "copy";
        Trace($"paste effect={(move ? "move" : "copy")}");
        string summary = BuildSummary($"{(move ? "Move" : "Copy")} with SafeOps?", sources, context.FolderPath);
        if (!Confirm(summary))
        {
            return true;
        }

        foreach (string source in sources)
        {
            string destination = Path.Combine(context.FolderPath, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            BrokerResult result = _workspace.RunBroker(move ? ["--safe-move", source, destination] : ["--safe-copy", source, destination]);
            if (result.ExitCode != 0)
            {
                ShowResult($"SafeOps could not {verb} {ShortPath(source)}.", result);
                return true;
            }
        }

        ShowHistory();
        return true;
    }

    private bool TryHandleDelete(ExplorerContext context)
    {
        string[] selected = context.SelectedPaths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        if (selected.Length == 0)
        {
            ShowUnavailable("SafeOps cannot prove the exact selected file or folder to delete.");
            return false;
        }

        if (!Confirm(BuildSummary("Delete with SafeOps?", selected, null)))
        {
            return true;
        }

        foreach (string path in selected)
        {
            BrokerResult result = _workspace.RunBroker(["--safe-delete", path]);
            if (result.ExitCode != 0)
            {
                ShowResult($"SafeOps could not delete {ShortPath(path)}.", result);
                return true;
            }
        }

        ShowHistory();
        return true;
    }

    private bool TryHandleRename(ExplorerContext context)
    {
        string? path = context.SelectedPaths.SingleOrDefault(candidate => File.Exists(candidate) || Directory.Exists(candidate));
        if (string.IsNullOrWhiteSpace(path))
        {
            ShowUnavailable("SafeOps rename requires exactly one selected file or folder.");
            return false;
        }

        string? newName = RenamePrompt.Show(path);
        if (string.IsNullOrWhiteSpace(newName) ||
            string.Equals(newName, Path.GetFileName(path), StringComparison.Ordinal))
        {
            return true;
        }

        BrokerResult result = _workspace.RunBroker(["--safe-rename", path, newName]);
        if (result.ExitCode != 0)
        {
            ShowResult($"SafeOps could not rename {ShortPath(path)}.", result);
            return true;
        }

        ShowHistory();
        return true;
    }

    private bool TryCommitInlineRename(string editedName)
    {
        string? path = _lastSingleSelectionPath;
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
        {
            ShowUnavailable("SafeOps blocked Explorer inline rename because the original selected file or folder was unavailable.");
            return false;
        }

        string newName = editedName.Trim();
        if (string.IsNullOrWhiteSpace(newName) ||
            string.Equals(newName, Path.GetFileName(path), StringComparison.Ordinal))
        {
            return true;
        }

        BrokerResult result = _workspace.RunBroker(["--safe-rename", path, newName]);
        if (result.ExitCode != 0)
        {
            ShowResult($"SafeOps could not rename {ShortPath(path)}.", result);
            return true;
        }

        ShowHistory();
        return true;
    }

    private static bool ClipboardPrefersMove()
    {
        try
        {
            object? safeOpsEffect = WpfClipboard.GetData(SafeOpsDropEffectFormat);
            if (safeOpsEffect is string effectText)
            {
                return string.Equals(effectText, "move", StringComparison.OrdinalIgnoreCase);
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
            return false;
        }

        if (!string.Equals(GetWindowClassName(info.Focus), "Edit", StringComparison.Ordinal))
        {
            return false;
        }

        editedName = GetWindowTextValue(info.Focus);
        return !string.IsNullOrWhiteSpace(editedName);
    }

    private static string BuildSummary(string title, IReadOnlyList<string> paths, string? destination)
    {
        string itemText = paths.Count == 1 ? ShortPath(paths[0]) : $"{paths.Count} items";
        string text = destination is null
            ? $"{title}\n\n{itemText}"
            : $"{title}\n\n{itemText}\nTo: {ShortPath(destination)}";

        if (paths.Count > 1)
        {
            text += "\n\nFirst: " + ShortPath(paths[0]);
        }

        return text;
    }

    private static bool Confirm(string message)
    {
        return WpfMessageBox.Show(
            message,
            "SafeOps",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }

    private void ShowResult(string message, BrokerResult result)
    {
        string details = string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error;
        WpfMessageBox.Show(
            $"{message}\n\n{details.Trim()}",
            "SafeOps",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private static void ShowUnavailable(string reason)
    {
        WpfMessageBox.Show(
            "SafeOps blocked this Explorer operation because exact ownership was unavailable.\n\n" + reason,
            "SafeOps",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private static void ShowBridgeFailure(Exception exception)
    {
        ShowUnavailable("SafeOps hit an internal ownership error before the Explorer operation could run: " + exception.Message);
    }

    private static bool IsRecoverableBridgeException(Exception exception)
    {
        return exception is ExternalException
            or COMException
            or ElementNotAvailableException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException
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

    private void ShowHistory()
    {
        MainWindow window = _openWindow();
        window.Show();
        window.WindowState = WindowState.Normal;
        window.Activate();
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

            try
            {
                dynamic shell = Activator.CreateInstance(shellType)!;
                foreach (dynamic window in shell.Windows())
                {
                    IntPtr shellWindow = new(Convert.ToInt64(window.HWND));
                    Trace($"context shellWindow={shellWindow} class={GetWindowClassName(shellWindow)} title={GetWindowTextValue(shellWindow)} same={IsSameExplorerWindow(shellWindow, focusedExplorer)}");
                    if (!IsSameExplorerWindow(shellWindow, focusedExplorer))
                    {
                        continue;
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

                    return new ExplorerContext(folder, selected);
                }
            }
            catch (COMException)
            {
                Trace("context unavailable reason=com-exception");
            }
            catch (RuntimeBinderException)
            {
                Trace("context unavailable reason=runtime-binder");
            }
            catch (InvalidCastException)
            {
                Trace("context unavailable reason=invalid-cast");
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

            try
            {
                dynamic shell = Activator.CreateInstance(shellType)!;
                foreach (dynamic windowItem in shell.Windows())
                {
                    IntPtr shellWindow = new(Convert.ToInt64(windowItem.HWND));
                    Trace($"context shellWindow={shellWindow} class={GetWindowClassName(shellWindow)} title={GetWindowTextValue(shellWindow)} samePoint={IsSameExplorerWindow(shellWindow, root)}");
                    if (!IsSameExplorerWindow(shellWindow, root))
                    {
                        continue;
                    }

                    dynamic document = windowItem.Document;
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

                    return new ExplorerContext(folder, selected);
                }
            }
            catch (COMException)
            {
                Trace("context unavailable reason=com-exception");
            }
            catch (RuntimeBinderException)
            {
                Trace("context unavailable reason=runtime-binder");
            }
            catch (InvalidCastException)
            {
                Trace("context unavailable reason=invalid-cast");
            }

            Trace("context unavailable reason=no-point-shell-window-match");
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

        return IsChild(shellWindow, focusedExplorer) || IsChild(focusedExplorer, shellWindow);
    }

    private sealed class RenamePrompt : Window
    {
        private readonly System.Windows.Controls.TextBox _textBox;

        private RenamePrompt(string path)
        {
            Title = "SafeOps Rename";
            Width = 360;
            Height = 150;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = $"Rename {ShortPath(path)}", Margin = new Thickness(0, 0, 0, 8) });
            _textBox = new System.Windows.Controls.TextBox { Text = Path.GetFileName(path), Margin = new Thickness(0, 0, 0, 12) };
            panel.Children.Add(_textBox);
            var buttons = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right
            };
            var ok = new System.Windows.Controls.Button { Content = "Rename", MinWidth = 84, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var cancel = new System.Windows.Controls.Button { Content = "Cancel", MinWidth = 84, IsCancel = true };
            ok.Click += (_, _) => DialogResult = true;
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;
        }

        public static string? Show(string path)
        {
            var prompt = new RenamePrompt(path);
            bool? result = prompt.ShowDialog();
            return result == true ? prompt._textBox.Text.Trim() : null;
        }
    }

    private delegate IntPtr LowLevelHookProc(int code, IntPtr wParam, IntPtr lParam);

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
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hWnd, ref char className, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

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
