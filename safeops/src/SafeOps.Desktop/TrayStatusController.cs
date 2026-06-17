using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace SafeOps.Desktop;

public sealed class TrayStatusController : IDisposable
{
    private const string CtrlZTracePathEnvironmentVariable = "SAFEOPS_CTRLZ_TRACE";
    private readonly SafeOpsWorkspace _workspace;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _enabledMenuItem;
    private readonly bool _allowCtrlZBridge;
    private readonly bool _allowNativeOperationWatcher;
    private readonly DispatcherTimer _retentionTimer;
    private readonly DispatcherTimer _bridgeWatchdogTimer;
    private ExplorerCtrlZBridge? _ctrlZBridge;
    private ExplorerNativeOperationWatcher? _nativeOperationWatcher;
    private bool _protectionRequested;
    private bool _disposed;

    public TrayStatusController(
        SafeOpsWorkspace workspace,
        bool enableCtrlZBridge = true,
        bool enableNativeOperationWatcher = false)
    {
        _workspace = workspace;
        _allowCtrlZBridge = enableCtrlZBridge;
        _allowNativeOperationWatcher = enableNativeOperationWatcher;
        var menu = new Forms.ContextMenuStrip();
        _enabledMenuItem = new Forms.ToolStripMenuItem("Enabled")
        {
            Checked = enableCtrlZBridge || enableNativeOperationWatcher,
            CheckOnClick = false
        };
        _enabledMenuItem.Click += (_, _) => SetProtectionEnabled(!IsProtectionEnabled);
        menu.Items.Add(_enabledMenuItem);
        menu.Items.Add("Exit", null, (_, _) => Exit());

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = LoadSafeOpsIcon(),
            Text = "Safe File Undo",
            ContextMenuStrip = menu,
            Visible = true
        };

        _retentionTimer = new DispatcherTimer(DispatcherPriority.Background, System.Windows.Application.Current.Dispatcher)
        {
            Interval = TimeSpan.FromHours(6)
        };
        _retentionTimer.Tick += (_, _) => RunRetentionSweepQuietly();
        RunRetentionSweepQuietly();
        _retentionTimer.Start();

        _bridgeWatchdogTimer = new DispatcherTimer(DispatcherPriority.Background, System.Windows.Application.Current.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        _bridgeWatchdogTimer.Tick += (_, _) => RepairCtrlZBridgeIfNeeded();
        _bridgeWatchdogTimer.Start();

        SetProtectionEnabled(enableCtrlZBridge || enableNativeOperationWatcher);
    }

    internal bool IsProtectionEnabled => _ctrlZBridge is not null || _nativeOperationWatcher is not null;

    public void RunHealthCheck()
    {
        IReadOnlyList<SafeOps.Core.HealthCheckResult> results = _workspace.RunHealth();
        bool failed = results.Any(result => result.Status == SafeOps.Core.HealthCheckStatus.Failed);
        bool warning = results.Any(result => result.Status == SafeOps.Core.HealthCheckStatus.Warning);
        _notifyIcon.BalloonTipTitle = "Safe File Undo";
        _notifyIcon.BalloonTipText = failed
            ? "Health check failed."
            : warning
                ? "Health check warning."
                : "Health check passed.";
        _notifyIcon.ShowBalloonTip(4000);
    }

    internal void SetProtectionEnabled(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        _protectionRequested = enabled;
        if (enabled)
        {
            if (_allowNativeOperationWatcher && _nativeOperationWatcher is null)
            {
                _nativeOperationWatcher = new ExplorerNativeOperationWatcher(_workspace, System.Windows.Application.Current.Dispatcher);
            }

            if (_allowCtrlZBridge && _ctrlZBridge is null)
            {
                TryStartCtrlZBridge();
            }
        }
        else
        {
            _nativeOperationWatcher?.Dispose();
            _nativeOperationWatcher = null;
            _ctrlZBridge?.Dispose();
            _ctrlZBridge = null;
        }

        _enabledMenuItem.Checked = _protectionRequested;
        TraceCtrlZ($"tray-enabled requested={_protectionRequested} active={IsProtectionEnabled} bridge={_ctrlZBridge?.IsRegistered == true} watcher={_nativeOperationWatcher is not null}");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _notifyIcon.Visible = false;
        _retentionTimer.Stop();
        _bridgeWatchdogTimer.Stop();
        SetProtectionEnabled(false);
        _notifyIcon.Dispose();
        _workspace.Dispose();
        _disposed = true;
    }

    private void ShowOwnedUndo(OwnedUndoPreview preview)
    {
        TraceCtrlZ($"tray-show-owned-undo transaction={preview.TransactionId:D} operation={preview.Operation} affected={preview.AffectedItems.Count} title={preview.Title}");
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            TraceCtrlZ("tray-dispatch-start");
            bool confirmed = CtrlZUndoDialog.Confirm(ExplorerCtrlZBridge.GetFocusedExplorerRootWindow(), preview, TraceCtrlZ);
            TraceCtrlZ($"ctrl-z-dialog-result={confirmed}");
            if (confirmed)
            {
                TraceCtrlZ($"ctrl-z-undo-start transaction={preview.TransactionId:D} operation={preview.Operation}");
                BrokerResult result;
                using (_nativeOperationWatcher?.SuppressSelfOperationTracking())
                {
                    result = _workspace.RunBroker(["--undo", preview.TransactionId.ToString("D")]);
                }

                if (result.ExitCode != 0)
                {
                    TraceCtrlZ("ctrl-z-undo-failed output=" + TrimForTrace(result.Output) + " error=" + TrimForTrace(result.Error));
                    _workspace.InvalidateUndo(preview.TransactionId);
                    _notifyIcon.BalloonTipTitle = "Safe File Undo Ctrl+Z";
                    _notifyIcon.BalloonTipText = "Undo failed. No file changes were confirmed.";
                    _notifyIcon.ShowBalloonTip(4000);
                }
                else
                {
                    TraceCtrlZ($"ctrl-z-undo-completed transaction={preview.TransactionId:D} output={TrimForTrace(result.Output)} error={TrimForTrace(result.Error)}");
                }
            }

            TraceCtrlZ("tray-dispatch-end");
        });
    }

    private void ShowOwnedRedo(OwnedUndoPreview preview)
    {
        TraceCtrlZ("tray-show-owned-redo");
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            try
            {
                TraceCtrlZ("tray-redo-dispatch-start");
                IntPtr owner = ExplorerCtrlZBridge.GetFocusedExplorerRootWindow();
                TraceCtrlZ($"ctrl-shift-z-dialog-before owner={owner} transaction={preview.TransactionId:D}");
                bool confirmed = CtrlZUndoDialog.Confirm(owner, preview, TraceCtrlZ);
                TraceCtrlZ($"ctrl-shift-z-dialog-result={confirmed}");
                if (confirmed)
                {
                    BrokerResult result;
                    using (_nativeOperationWatcher?.SuppressSelfOperationTracking())
                    {
                        result = _workspace.RunRedo(preview.TransactionId);
                    }

                    if (result.ExitCode != 0)
                    {
                        TraceCtrlZ("ctrl-shift-z-redo-failed output=" + TrimForTrace(result.Output) + " error=" + TrimForTrace(result.Error));
                        _workspace.InvalidateUndo(preview.TransactionId);
                        _notifyIcon.BalloonTipTitle = "Safe File Undo Ctrl+Shift+Z";
                        _notifyIcon.BalloonTipText = "Redo failed. No file changes were confirmed.";
                        _notifyIcon.ShowBalloonTip(4000);
                    }
                    else
                    {
                        TraceCtrlZ($"ctrl-shift-z-redo-completed transaction={preview.TransactionId:D} output={TrimForTrace(result.Output)} error={TrimForTrace(result.Error)}");
                    }
                }

                TraceCtrlZ("tray-redo-dispatch-end");
            }
            catch (Exception ex)
            {
                TraceCtrlZ($"ctrl-shift-z-redo-dialog-failed {ex.GetType().Name}: {ex.Message}");
                _notifyIcon.BalloonTipTitle = "Safe File Undo Ctrl+Shift+Z";
                _notifyIcon.BalloonTipText = "Redo prompt failed. No file changes were confirmed.";
                _notifyIcon.ShowBalloonTip(4000);
            }
        });
    }

    private void RunRetentionSweepQuietly()
    {
        try
        {
            int expired = _workspace.RunRetentionSweep();
            TraceCtrlZ($"retention-sweep expired={expired}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            TraceCtrlZ($"retention-sweep-failed {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static string TrimForTrace(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        string singleLine = text.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Trim();
        return singleLine.Length <= 1000 ? singleLine : singleLine[..1000] + "...";
    }

    private void RepairCtrlZBridgeIfNeeded()
    {
        if (_disposed || !_allowCtrlZBridge || !_protectionRequested)
        {
            return;
        }

        if (_ctrlZBridge is null)
        {
            TryStartCtrlZBridge();
            return;
        }

        if (_ctrlZBridge.IsRegistered)
        {
            return;
        }

        TraceCtrlZ("ctrl-z-bridge-watchdog-repair-start");
        try
        {
            _ctrlZBridge.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            TraceCtrlZ($"ctrl-z-bridge-watchdog-dispose-failed {ex.GetType().Name}: {ex.Message}");
        }

        _ctrlZBridge = null;
        TryStartCtrlZBridge();
        TraceCtrlZ($"ctrl-z-bridge-watchdog-repair-complete registered={_ctrlZBridge?.IsRegistered == true}");
    }

    private bool TryStartCtrlZBridge()
    {
        if (_disposed || !_allowCtrlZBridge || _ctrlZBridge is not null)
        {
            return _ctrlZBridge?.IsRegistered == true;
        }

        try
        {
            _ctrlZBridge = new ExplorerCtrlZBridge(_workspace, ShowOwnedUndo, ShowOwnedRedo, () => _nativeOperationWatcher?.FlushPendingOperations());
            TraceCtrlZ("ctrl-z-bridge-started");
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            TraceCtrlZ($"ctrl-z-bridge-start-failed {ex.GetType().Name}: {ex.Message}");
            _ctrlZBridge = null;
            return false;
        }
    }

    private void Exit()
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            Dispose();
            System.Windows.Application.Current.Shutdown(0);
        });
    }

    private static Icon LoadSafeOpsIcon()
    {
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Safe File Undo.ico");
        return File.Exists(iconPath) ? new Icon(iconPath) : SystemIcons.Application;
    }

    private static void TraceCtrlZ(string message)
    {
        string? tracePath = Environment.GetEnvironmentVariable(CtrlZTracePathEnvironmentVariable);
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
}
