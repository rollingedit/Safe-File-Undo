using System.Drawing;
using System.IO;
using System.Windows;
using Forms = System.Windows.Forms;

namespace SafeOps.Desktop;

public sealed class TrayStatusController : IDisposable
{
    private const string CtrlZTracePathEnvironmentVariable = "SAFEOPS_CTRLZ_TRACE";
    private readonly SafeOpsWorkspace _workspace;
    private readonly Func<MainWindow> _openWindow;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly ExplorerCtrlZBridge? _ctrlZBridge;
    private readonly ExplorerOwnedInputBridge? _ownedInputBridge;
    private bool _disposed;

    public TrayStatusController(
        SafeOpsWorkspace workspace,
        Func<MainWindow> openWindow,
        bool enableCtrlZBridge = true,
        bool enableOwnedInputBridge = true)
    {
        _workspace = workspace;
        _openWindow = openWindow;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open SafeOps", null, (_, _) => OpenSafeOps());
        menu.Items.Add("Run Health Check", null, (_, _) => RunHealthCheck());
        menu.Items.Add("Exit", null, (_, _) => Exit());

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = LoadSafeOpsIcon(),
            Text = "SafeOps",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenSafeOps();
        if (enableCtrlZBridge)
        {
            _ctrlZBridge = new ExplorerCtrlZBridge(_workspace, ShowOwnedUndo);
        }

        if (enableOwnedInputBridge)
        {
            _ownedInputBridge = new ExplorerOwnedInputBridge(_workspace, _openWindow);
        }
    }

    public void RunHealthCheck()
    {
        IReadOnlyList<SafeOps.Core.HealthCheckResult> results = _workspace.RunHealth();
        bool failed = results.Any(result => result.Status == SafeOps.Core.HealthCheckStatus.Failed);
        bool warning = results.Any(result => result.Status == SafeOps.Core.HealthCheckStatus.Warning);
        _notifyIcon.BalloonTipTitle = "SafeOps";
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
        _ownedInputBridge?.Dispose();
        _ctrlZBridge?.Dispose();
        _notifyIcon.Dispose();
        _workspace.Dispose();
        _disposed = true;
    }

    private void OpenSafeOps()
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            MainWindow window = _openWindow();
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
        });
    }

    private void ShowOwnedUndo(OwnedUndoPreview preview)
    {
        TraceCtrlZ("tray-show-owned-undo");
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            TraceCtrlZ("tray-dispatch-start");
            MainWindow window = _openWindow();
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
            _ = window.RunExplorerCtrlZUndoAsync(preview, requireConfirmation: true);
            TraceCtrlZ("tray-dispatch-end");
        });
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
        string iconPath = Path.Combine(AppContext.BaseDirectory, "SafeOps.ico");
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
