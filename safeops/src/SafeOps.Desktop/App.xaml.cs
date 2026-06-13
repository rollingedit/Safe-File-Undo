using System.IO;
using System.Windows;
using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Desktop;

public partial class App : System.Windows.Application
{
    private const string AppDataRootEnvironmentVariable = "SAFEOPS_APPDATA_ROOT";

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

        if (e.Args is ["--self-test-desktop-layout"])
        {
            try
            {
                string root = Path.Combine(Path.GetTempPath(), "SafeOps.DesktopLayoutSmoke", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                using SafeOpsWorkspace workspace = SafeOpsWorkspace.Open(root);
                var window = new MainWindow(workspace, [])
                {
                    ShowActivated = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -32000,
                    Top = -32000
                };
                window.Show();
                bool passed = window.ValidateLayoutForSelfTest();
                window.Close();
                Directory.Delete(root, recursive: true);
                Shutdown(passed ? 0 : 1);
            }
            catch
            {
                Shutdown(1);
            }

            return;
        }

        if (e.Args is ["--self-test-tray-ui"])
        {
            string root = Path.Combine(Path.GetTempPath(), "SafeOps.TrayUiSmoke", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                using SafeOpsWorkspace workspace = SafeOpsWorkspace.Open(root);
                using var tray = new TrayStatusController(
                    workspace,
                    () => new MainWindow(SafeOpsWorkspace.Open(root), []),
                    enableCtrlZBridge: false,
                    enableOwnedInputBridge: false);
                tray.RunHealthCheck();
                Shutdown(0);
            }
            catch
            {
                Shutdown(1);
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    try
                    {
                        Directory.Delete(root, recursive: true);
                    }
                    catch
                    {
                    }
                }
            }

            return;
        }

        if (e.Args is ["--self-test-owned-input-bridge"])
        {
            string root = Path.Combine(Path.GetTempPath(), "SafeOps.OwnedInputBridgeSmoke", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                using SafeOpsWorkspace workspace = SafeOpsWorkspace.Open(root);
                using var bridge = new ExplorerOwnedInputBridge(
                    workspace,
                    () => new MainWindow(SafeOpsWorkspace.Open(root), []));
                Environment.Exit(0);
            }
            catch
            {
                Environment.Exit(1);
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    try
                    {
                        Directory.Delete(root, recursive: true);
                    }
                    catch
                    {
                    }
                }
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

        if (e.Args is ["--self-test-notification-ui"])
        {
            try
            {
                string root = Path.Combine(Path.GetTempPath(), "SafeOps.DesktopNotificationSmoke", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
                database.Migrate();
                var transactions = new SqliteTransactionRepository(database);
                Guid transactionId = Guid.NewGuid();
                DateTimeOffset now = DateTimeOffset.UtcNow;
                transactions.Upsert(new TransactionRecord(
                    transactionId,
                    now,
                    now,
                    OperationType.Copy,
                    TransactionStatus.Completed,
                    UndoStatus.Available,
                    """{"text":"Desktop notification view"}"""));

                var window = new MainWindow(
                    SafeOpsWorkspace.Open(root),
                    ["--handle-notification", $"safeops://transaction/{transactionId:D}"]);
                bool passed = window.IsTransactionSelectedForSelfTest(transactionId);
                window.Close();
                Shutdown(passed ? 0 : 1);
            }
            catch
            {
                Shutdown(1);
            }

            return;
        }

        if (e.Args is ["--self-test-notification-undo-ui"])
        {
            _ = RunNotificationUndoUiSelfTestAsync();
            return;
        }

        if (e.Args is ["--self-test-explorer-ctrl-z-ui"])
        {
            _ = RunExplorerCtrlZUiSelfTestAsync();
            return;
        }

        if (e.Args is ["--tray-ui"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _tray = new TrayStatusController(SafeOpsWorkspace.OpenDefault(), OpenMainWindow);
            _tray.RunHealthCheck();
            return;
        }

        if (e.Args is ["--owned-input-tray-ui"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _tray = new TrayStatusController(
                SafeOpsWorkspace.OpenDefault(),
                OpenMainWindow,
                enableCtrlZBridge: false,
                enableOwnedInputBridge: true);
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

    private async Task RunNotificationUndoUiSelfTestAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.DesktopNotificationUndoSmoke", Guid.NewGuid().ToString("N"));
        string dataRoot = Path.Combine(root, "Data");
        string source = Path.Combine(dataRoot, "source.txt");
        string destination = Path.Combine(dataRoot, "destination.txt");
        string? previousRoot = Environment.GetEnvironmentVariable(AppDataRootEnvironmentVariable);

        try
        {
            Directory.CreateDirectory(dataRoot);
            Environment.SetEnvironmentVariable(AppDataRootEnvironmentVariable, root, EnvironmentVariableTarget.Process);
            File.WriteAllText(source, "desktop notification undo bytes");

            using SafeOpsWorkspace setupWorkspace = SafeOpsWorkspace.Open(root);
            BrokerResult createResult = setupWorkspace.RunBroker(["--safe-copy", source, destination]);
            if (createResult.ExitCode != 0 || !File.Exists(destination))
            {
                Shutdown(1);
                return;
            }

            Guid transactionId = ParseTransactionId(createResult.Output);
            var window = new MainWindow(
                SafeOpsWorkspace.Open(root),
                ["--handle-notification", $"safeops://undo/{transactionId:D}"])
            {
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000
            };

            window.Show();
            Guid completedTransactionId = await window.NotificationUndoCompletionForSelfTest.WaitAsync(TimeSpan.FromSeconds(15));
            bool passed = completedTransactionId == transactionId &&
                !File.Exists(destination) &&
                window.IsTransactionUndoneForSelfTest(transactionId);
            window.Close();
            Shutdown(passed ? 0 : 1);
        }
        catch
        {
            Shutdown(1);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppDataRootEnvironmentVariable, previousRoot, EnvironmentVariableTarget.Process);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private async Task RunExplorerCtrlZUiSelfTestAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.ExplorerCtrlZSmoke", Guid.NewGuid().ToString("N"));
        string dataRoot = Path.Combine(root, "Data");
        string source = Path.Combine(dataRoot, "source.txt");
        string destination = Path.Combine(dataRoot, "destination.txt");
        string? previousRoot = Environment.GetEnvironmentVariable(AppDataRootEnvironmentVariable);

        try
        {
            if (ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused: true, hasOwnedUndo: true) != ExplorerCtrlZAction.ShowSafeOpsUndo ||
                ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused: true, hasOwnedUndo: false) != ExplorerCtrlZAction.ForwardNativeCtrlZ ||
                ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused: false, hasOwnedUndo: true) != ExplorerCtrlZAction.ForwardNativeCtrlZ)
            {
                Shutdown(1);
                return;
            }

            Directory.CreateDirectory(dataRoot);
            Environment.SetEnvironmentVariable(AppDataRootEnvironmentVariable, root, EnvironmentVariableTarget.Process);
            File.WriteAllText(source, "explorer ctrl z owned stack bytes");

            using SafeOpsWorkspace setupWorkspace = SafeOpsWorkspace.Open(root);
            if (setupWorkspace.FindMostRecentAvailableUndoPreview() is not null)
            {
                Shutdown(1);
                return;
            }

            BrokerResult createResult = setupWorkspace.RunBroker(["--safe-copy", source, destination]);
            if (createResult.ExitCode != 0 || !File.Exists(destination))
            {
                Shutdown(1);
                return;
            }

            using SafeOpsWorkspace lookupWorkspace = SafeOpsWorkspace.Open(root);
            OwnedUndoPreview preview = lookupWorkspace.FindMostRecentAvailableUndoPreview()
                ?? throw new InvalidOperationException("SafeOps Ctrl+Z smoke did not find an owned undo transaction.");
            Guid transactionId = ParseTransactionId(createResult.Output);
            if (preview.TransactionId != transactionId ||
                !preview.Message.Contains(destination, StringComparison.Ordinal) ||
                !preview.Message.Contains("remove copied", StringComparison.OrdinalIgnoreCase) ||
                !preview.Details.Contains(source, StringComparison.Ordinal) ||
                !preview.Details.Contains(destination, StringComparison.Ordinal))
            {
                Shutdown(1);
                return;
            }

            var window = new MainWindow(SafeOpsWorkspace.Open(root), [])
            {
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000
            };

            window.Show();
            await window.RunExplorerCtrlZUndoAsync(preview, requireConfirmation: false);
            bool passed = !File.Exists(destination) && window.IsTransactionUndoneForSelfTest(transactionId);
            window.Close();
            Shutdown(passed ? 0 : 1);
        }
        catch
        {
            Shutdown(1);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppDataRootEnvironmentVariable, previousRoot, EnvironmentVariableTarget.Process);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static Guid ParseTransactionId(string output)
    {
        foreach (string line in output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
        {
            const string prefix = "Transaction: ";
            if (line.StartsWith(prefix, StringComparison.Ordinal) &&
                Guid.TryParse(line[prefix.Length..].Trim(), out Guid transactionId))
            {
                return transactionId;
            }
        }

        throw new InvalidOperationException("SafeOps broker output did not include a transaction id.");
    }
}
