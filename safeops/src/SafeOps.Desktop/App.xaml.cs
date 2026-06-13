using System.Windows;

namespace SafeOps.Desktop;

public partial class App : Application
{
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

        var window = new MainWindow(SafeOpsWorkspace.OpenDefault(), e.Args);
        window.Show();
    }
}
