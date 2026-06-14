using System.IO;
using System.Windows;

namespace SafeOps.Desktop;

public partial class App : System.Windows.Application
{
    private const string AppDataRootEnvironmentVariable = "SAFEOPS_APPDATA_ROOT";

    private TrayStatusController? _tray;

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
            string root = Path.Combine(Path.GetTempPath(), "SafeOps.TrayUiSmoke", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                using SafeOpsWorkspace workspace = SafeOpsWorkspace.Open(root);
                using var tray = new TrayStatusController(
                    workspace,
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
                using var bridge = new ExplorerOwnedInputBridge(workspace);
                string staleFolder = Path.Combine(root, "Stale");
                string stalePath = Path.Combine(staleFolder, "stale-context.txt");
                Directory.CreateDirectory(staleFolder);
                File.WriteAllText(stalePath, "stale context");
                if (!bridge.SelfTestContextMenuSnapshotIsOneShot(staleFolder, stalePath))
                {
                    Environment.Exit(1);
                }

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

        if (e.Args is ["--self-test-explorer-ctrl-z-ui"])
        {
            _ = RunExplorerCtrlZUiSelfTestAsync();
            return;
        }

        if (e.Args is ["--tray-ui"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _tray = new TrayStatusController(SafeOpsWorkspace.OpenDefault());
            return;
        }

        if (e.Args is ["--owned-input-tray-ui"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _tray = new TrayStatusController(
                SafeOpsWorkspace.OpenDefault(),
                enableCtrlZBridge: false,
                enableOwnedInputBridge: true);
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _tray = new TrayStatusController(SafeOpsWorkspace.OpenDefault());
    }

    private Task RunExplorerCtrlZUiSelfTestAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.ExplorerCtrlZSmoke", Guid.NewGuid().ToString("N"));
        string dataRoot = Path.Combine(root, "Data");
        string source = Path.Combine(dataRoot, "source.txt");
        string destination = Path.Combine(dataRoot, "destination.txt");
        string? previousRoot = Environment.GetEnvironmentVariable(AppDataRootEnvironmentVariable);

        try
        {
            if (ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused: true, hasOwnedUndo: true, explorerUndoActive: true) != ExplorerCtrlZAction.ShowSafeOpsUndo ||
                ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused: true, hasOwnedUndo: false, explorerUndoActive: false) != ExplorerCtrlZAction.SwallowNoOp ||
                ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused: true, hasOwnedUndo: false, explorerUndoActive: true) != ExplorerCtrlZAction.SwallowTrackingMiss ||
                ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused: false, hasOwnedUndo: true, explorerUndoActive: true) != ExplorerCtrlZAction.ForwardNativeCtrlZ)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            Directory.CreateDirectory(dataRoot);
            Environment.SetEnvironmentVariable(AppDataRootEnvironmentVariable, root, EnvironmentVariableTarget.Process);
            File.WriteAllText(source, "explorer ctrl z owned stack bytes");

            using SafeOpsWorkspace setupWorkspace = SafeOpsWorkspace.Open(root);
            if (setupWorkspace.FindMostRecentAvailableUndoPreview() is not null)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            BrokerResult createResult = setupWorkspace.RunBroker(["--safe-copy", source, destination]);
            if (createResult.ExitCode != 0 || !File.Exists(destination))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            using SafeOpsWorkspace lookupWorkspace = SafeOpsWorkspace.Open(root);
            OwnedUndoPreview preview = lookupWorkspace.FindMostRecentAvailableUndoPreview()
                ?? throw new InvalidOperationException("Safe File Undo Ctrl+Z smoke did not find an owned undo transaction.");
            Guid transactionId = ParseTransactionId(createResult.Output);
            if (preview.TransactionId != transactionId ||
                preview.Title != "Undo copy?" ||
                preview.Action != "Remove copied file" ||
                preview.Item != Path.GetFileName(destination) ||
                preview.ToPath != destination ||
                !preview.Details.Contains(source, StringComparison.Ordinal) ||
                !preview.Details.Contains(destination, StringComparison.Ordinal))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            if (!CtrlZUndoDialog.SelfTestCompactContract(preview))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            BrokerResult undoResult = lookupWorkspace.RunBroker(["--undo", transactionId.ToString("D")]);
            using SafeOpsWorkspace verifyWorkspace = SafeOpsWorkspace.Open(root);
            bool passed = undoResult.ExitCode == 0 &&
                !File.Exists(destination) &&
                verifyWorkspace.FindMostRecentAvailableUndoPreview() is null;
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

        return Task.CompletedTask;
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

        throw new InvalidOperationException("Safe File Undo broker output did not include a transaction id.");
    }
}
