using System.IO;
using System.Windows;

namespace SafeOps.Desktop;

public partial class App : System.Windows.Application
{
    private TrayStatusController? _tray;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args is ["--self-test-desktop"])
        {
            try
            {
                using SafeOpsWorkspace workspace = SafeOpsWorkspace.OpenDefault();
                _ = workspace.RunHealth();
                Shutdown(0);
            }
            catch
            {
                Shutdown(1);
            }

            return;
        }

        if (e.Args is ["--self-test-tray-ui"])
        {
            try
            {
                using SafeOpsWorkspace workspace = SafeOpsWorkspace.OpenDefault();
                using var tray = new TrayStatusController(workspace, () => new MainWindow(SafeOpsWorkspace.OpenDefault(), []));
                tray.RunHealthCheck();
                Shutdown(0);
            }
            catch
            {
                Shutdown(1);
            }

            return;
        }

        if (e.Args is ["--self-test-explorer-ui", "--manifest", var manifestPath])
        {
            try
            {
                SafeOps.Desktop.MainWindow.ReadExplorerManifest(manifestPath, consume: true);
                Shutdown(File.Exists(manifestPath) ? 1 : 0);
            }
            catch
            {
                Shutdown(1);
            }

            return;
        }

        if (e.Args is ["--tray-ui"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _tray = new TrayStatusController(SafeOpsWorkspace.OpenDefault(), OpenMainWindow);
            _tray.RunHealthCheck();
            return;
        }

        OpenMainWindow(e.Args).Show();
    }

    private MainWindow OpenMainWindow() => OpenMainWindow([]);

    private MainWindow OpenMainWindow(string[] args)
    {
        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow(SafeOpsWorkspace.OpenDefault(), args);
            _mainWindow.Closed += (_, _) => _mainWindow = null;
        }

        return _mainWindow;
    }
}
