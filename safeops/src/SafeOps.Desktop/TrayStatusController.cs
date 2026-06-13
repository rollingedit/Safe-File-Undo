using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace SafeOps.Desktop;

public sealed class TrayStatusController : IDisposable
{
    private readonly SafeOpsWorkspace _workspace;
    private readonly Func<MainWindow> _openWindow;
    private readonly Forms.NotifyIcon _notifyIcon;
    private bool _disposed;

    public TrayStatusController(SafeOpsWorkspace workspace, Func<MainWindow> openWindow)
    {
        _workspace = workspace;
        _openWindow = openWindow;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open SafeOps", null, (_, _) => OpenSafeOps());
        menu.Items.Add("Run Health Check", null, (_, _) => RunHealthCheck());
        menu.Items.Add("Exit", null, (_, _) => Exit());

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "SafeOps",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenSafeOps();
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

    private void Exit()
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            Dispose();
            System.Windows.Application.Current.Shutdown(0);
        });
    }
}
