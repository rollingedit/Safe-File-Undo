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
    private readonly ExplorerCtrlZBridge? _ctrlZBridge;
    private readonly ExplorerNativeOperationWatcher? _nativeOperationWatcher;
    private readonly DispatcherTimer _retentionTimer;
    private bool _disposed;

    public TrayStatusController(
        SafeOpsWorkspace workspace,
        bool enableCtrlZBridge = true,
        bool enableNativeOperationWatcher = false)
    {
        _workspace = workspace;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Run Health Check", null, (_, _) => RunHealthCheck());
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

        if (enableCtrlZBridge)
        {
            _ctrlZBridge = new ExplorerCtrlZBridge(_workspace, ShowOwnedUndo);
        }

        if (enableNativeOperationWatcher)
        {
            _nativeOperationWatcher = new ExplorerNativeOperationWatcher(_workspace, System.Windows.Application.Current.Dispatcher);
        }
    }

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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _notifyIcon.Visible = false;
        _retentionTimer.Stop();
        _nativeOperationWatcher?.Dispose();
        _ctrlZBridge?.Dispose();
        _notifyIcon.Dispose();
        _workspace.Dispose();
        _disposed = true;
    }

    private void ShowOwnedUndo(OwnedUndoPreview preview)
    {
        TraceCtrlZ("tray-show-owned-undo");
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            TraceCtrlZ("tray-dispatch-start");
            bool confirmed = CtrlZUndoDialog.Confirm(ExplorerCtrlZBridge.GetFocusedExplorerRootWindow(), preview);
            TraceCtrlZ($"ctrl-z-dialog-result={confirmed}");
            if (confirmed)
            {
                BrokerResult result = _workspace.RunBroker(["--undo", preview.TransactionId.ToString("D")]);
                if (result.ExitCode != 0)
                {
                    TraceCtrlZ("ctrl-z-undo-failed " + (string.IsNullOrWhiteSpace(result.Error) ? result.Output.Trim() : result.Error.Trim()));
                    _notifyIcon.BalloonTipTitle = "Safe File Undo Ctrl+Z";
                    _notifyIcon.BalloonTipText = "Undo failed. No file changes were confirmed.";
                    _notifyIcon.ShowBalloonTip(4000);
                }
            }

            TraceCtrlZ("tray-dispatch-end");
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
