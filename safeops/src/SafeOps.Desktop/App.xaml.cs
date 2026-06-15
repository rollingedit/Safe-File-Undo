using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Windows;

namespace SafeOps.Desktop;

public partial class App : System.Windows.Application
{
    private const string AppDataRootEnvironmentVariable = "SAFEOPS_APPDATA_ROOT";
    private const string InstanceSuffixEnvironmentVariable = "SAFEOPS_INSTANCE_SUFFIX";

    private TrayStatusController? _tray;
    private Mutex? _trayMutex;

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
                    enableNativeOperationWatcher: true);
                tray.RunHealthCheck();
                if (!tray.IsProtectionEnabled)
                {
                    Shutdown(1);
                    return;
                }

                tray.SetProtectionEnabled(false);
                if (tray.IsProtectionEnabled)
                {
                    Shutdown(1);
                    return;
                }

                tray.SetProtectionEnabled(true);
                if (!tray.IsProtectionEnabled)
                {
                    Shutdown(1);
                    return;
                }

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

        if (e.Args is ["--self-test-explorer-ctrl-z-ui"])
        {
            _ = RunExplorerCtrlZUiSelfTestAsync();
            return;
        }

        if (e.Args is ["--self-test-tray-single-instance"])
        {
            string suffix = ".TraySingleInstance." + Guid.NewGuid().ToString("N");
            Environment.SetEnvironmentVariable(InstanceSuffixEnvironmentVariable, suffix, EnvironmentVariableTarget.Process);
            using Mutex firstMutex = CreateTrayMutex(out bool firstCreated);
            using Mutex secondMutex = CreateTrayMutex(out bool secondCreated);
            Shutdown(firstCreated && !secondCreated ? 0 : 1);
            return;
        }

        if (e.Args is ["--tray-ui"])
        {
            if (!TryAcquireTrayMutex())
            {
                Shutdown(0);
                return;
            }

            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _tray = new TrayStatusController(
                SafeOpsWorkspace.OpenDefault(),
                enableNativeOperationWatcher: true);
            return;
        }

        if (!TryAcquireTrayMutex())
        {
            Shutdown(0);
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _tray = new TrayStatusController(
            SafeOpsWorkspace.OpenDefault(),
            enableNativeOperationWatcher: true);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _trayMutex?.Dispose();
        base.OnExit(e);
    }

    private bool TryAcquireTrayMutex()
    {
        _trayMutex = CreateTrayMutex(out bool createdNew);
        return createdNew;
    }

    private static Mutex CreateTrayMutex(out bool createdNew)
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        string suffix = Environment.GetEnvironmentVariable(InstanceSuffixEnvironmentVariable) ?? "";
        return new Mutex(initiallyOwned: true, $"SafeFileUndo.Desktop.{sid}{suffix}", out createdNew);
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
                ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused: true, hasOwnedUndo: true, explorerUndoActive: false) != ExplorerCtrlZAction.ShowSafeOpsUndo ||
                ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused: true, hasOwnedUndo: false, explorerUndoActive: false) != ExplorerCtrlZAction.ForwardNativeCtrlZ ||
                ExplorerCtrlZDecision.Decide(isFileExplorerWindowFocused: true, hasOwnedUndo: false, explorerUndoActive: true) != ExplorerCtrlZAction.ForwardNativeCtrlZ ||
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

            File.Copy(source, destination);
            Guid transactionId = setupWorkspace.RecordObservedCopy(source, destination);
            if (!File.Exists(destination))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            using SafeOpsWorkspace staleLookupWorkspace = SafeOpsWorkspace.Open(root);
            if (staleLookupWorkspace.FindMostRecentAvailableUndoPreview() is not null)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            OwnedUndoPreview preview = setupWorkspace.FindMostRecentAvailableUndoPreview()
                ?? throw new InvalidOperationException("Safe File Undo Ctrl+Z smoke did not find an owned undo transaction.");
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

            if (!CtrlZUndoDialog.SelfTestMultiItemContract())
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            string batchRoot = Path.Combine(root, "Batch");
            Directory.CreateDirectory(batchRoot);
            string batchSourceRoot = Path.Combine(batchRoot, "Source");
            string batchDestinationRoot = Path.Combine(batchRoot, "Destination");
            Directory.CreateDirectory(batchSourceRoot);
            Directory.CreateDirectory(batchDestinationRoot);
            string batchSourceA = Path.Combine(batchSourceRoot, "batch-a.txt");
            string batchSourceB = Path.Combine(batchSourceRoot, "batch-b.txt");
            string batchDestinationA = Path.Combine(batchDestinationRoot, "batch-a.txt");
            string batchDestinationB = Path.Combine(batchDestinationRoot, "batch-b.txt");
            File.WriteAllText(batchSourceA, "batch a");
            File.WriteAllText(batchSourceB, "batch b");
            File.Copy(batchSourceA, batchDestinationA);
            File.Copy(batchSourceB, batchDestinationB);
            Guid batchTransactionId = setupWorkspace.RecordObservedCopyBatch([
                new ObservedPathPair(batchSourceA, batchDestinationA),
                new ObservedPathPair(batchSourceB, batchDestinationB)
            ]);
            OwnedUndoPreview batchPreview = setupWorkspace.FindMostRecentAvailableUndoPreview()
                ?? throw new InvalidOperationException("Safe File Undo batch Ctrl+Z smoke did not find an owned batch undo transaction.");
            if (batchPreview.TransactionId != batchTransactionId ||
                batchPreview.Title != "Undo copy?" ||
                batchPreview.Action != "Remove copied items" ||
                batchPreview.AffectedItems.Count != 2 ||
                !CtrlZUndoDialog.SelfTestCompactContract(batchPreview))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            BrokerResult batchUndoResult = setupWorkspace.RunBroker(["--undo", batchTransactionId.ToString("D")]);
            if (batchUndoResult.ExitCode != 0 ||
                File.Exists(batchDestinationA) ||
                File.Exists(batchDestinationB))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            string renameBatchRoot = Path.Combine(root, "RenameBatch");
            Directory.CreateDirectory(renameBatchRoot);
            string renameOriginalA = Path.Combine(renameBatchRoot, "rename-a.txt");
            string renameOriginalB = Path.Combine(renameBatchRoot, "rename-b.txt");
            string renameDestinationA = Path.Combine(renameBatchRoot, "renamed-a.txt");
            string renameDestinationB = Path.Combine(renameBatchRoot, "renamed-b.txt");
            File.WriteAllText(renameDestinationA, "rename a");
            File.WriteAllText(renameDestinationB, "rename b");
            Guid renameBatchTransactionId = setupWorkspace.RecordObservedRenameBatch([
                new ObservedPathPair(renameOriginalA, renameDestinationA),
                new ObservedPathPair(renameOriginalB, renameDestinationB)
            ]);
            OwnedUndoPreview renameBatchPreview = setupWorkspace.FindMostRecentAvailableUndoPreview()
                ?? throw new InvalidOperationException("Safe File Undo rename batch smoke did not find an owned batch undo transaction.");
            if (renameBatchPreview.TransactionId != renameBatchTransactionId ||
                renameBatchPreview.Title != "Undo rename?" ||
                renameBatchPreview.AffectedItems.Count != 2 ||
                !CtrlZUndoDialog.SelfTestCompactContract(renameBatchPreview))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            BrokerResult renameBatchUndoResult = setupWorkspace.RunBroker(["--undo", renameBatchTransactionId.ToString("D")]);
            if (renameBatchUndoResult.ExitCode != 0 ||
                !File.Exists(renameOriginalA) ||
                !File.Exists(renameOriginalB) ||
                File.Exists(renameDestinationA) ||
                File.Exists(renameDestinationB))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            BrokerResult renameBatchRedoResult = setupWorkspace.RunRedo(renameBatchTransactionId);
            if (renameBatchRedoResult.ExitCode != 0 ||
                File.Exists(renameOriginalA) ||
                File.Exists(renameOriginalB) ||
                !File.Exists(renameDestinationA) ||
                !File.Exists(renameDestinationB))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            string deleteBatchRoot = Path.Combine(root, "DeleteBatch");
            Directory.CreateDirectory(deleteBatchRoot);
            string deleteOriginalA = Path.Combine(deleteBatchRoot, "deleted-a.txt");
            string deleteOriginalB = Path.Combine(deleteBatchRoot, "deleted-b.txt");
            string deletePayloadA = Path.Combine(deleteBatchRoot, "payload-a.txt");
            string deletePayloadB = Path.Combine(deleteBatchRoot, "payload-b.txt");
            File.WriteAllText(deletePayloadA, "delete a");
            File.WriteAllText(deletePayloadB, "delete b");
            Guid deleteBatchTransactionId = setupWorkspace.RecordObservedDeleteBatchFromPayloads([
                new ObservedDeletePayload(deleteOriginalA, deletePayloadA),
                new ObservedDeletePayload(deleteOriginalB, deletePayloadB)
            ]);
            OwnedUndoPreview deleteBatchPreview = setupWorkspace.FindMostRecentAvailableUndoPreview()
                ?? throw new InvalidOperationException("Safe File Undo delete batch smoke did not find an owned batch undo transaction.");
            if (deleteBatchPreview.TransactionId != deleteBatchTransactionId ||
                deleteBatchPreview.Title != "Undo delete?" ||
                deleteBatchPreview.Action != "Restore deleted items" ||
                deleteBatchPreview.AffectedItems.Count != 2 ||
                !CtrlZUndoDialog.SelfTestCompactContract(deleteBatchPreview))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            BrokerResult deleteBatchUndoResult = setupWorkspace.RunBroker(["--undo", deleteBatchTransactionId.ToString("D")]);
            if (deleteBatchUndoResult.ExitCode != 0 ||
                !File.Exists(deleteOriginalA) ||
                !File.Exists(deleteOriginalB))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            BrokerResult deleteBatchRedoResult = setupWorkspace.RunRedo(deleteBatchTransactionId);
            OwnedUndoPreview? redoneDeleteBatchPreview = setupWorkspace.FindMostRecentAvailableUndoPreview();
            if (deleteBatchRedoResult.ExitCode != 0 ||
                File.Exists(deleteOriginalA) ||
                File.Exists(deleteOriginalB) ||
                redoneDeleteBatchPreview is null ||
                redoneDeleteBatchPreview.Title != "Undo delete?" ||
                redoneDeleteBatchPreview.AffectedItems.Count != 2)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            setupWorkspace.ResetActiveUndoSession();
            if (setupWorkspace.FindMostRecentAvailableUndoPreview() is not null)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            Guid redoSourceTransactionId = setupWorkspace.RecordObservedCopy(source, destination);
            BrokerResult activeCopyUndoResult = setupWorkspace.RunBroker(["--undo", redoSourceTransactionId.ToString("D")]);
            if (activeCopyUndoResult.ExitCode != 0 || File.Exists(destination))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            OwnedUndoPreview redoPreview = setupWorkspace.FindMostRecentAvailableRedoPreview()
                ?? throw new InvalidOperationException("Safe File Undo Ctrl+Shift+Z smoke did not find an owned redo transaction.");
            if (redoPreview.TransactionId != redoSourceTransactionId ||
                redoPreview.Title != "Redo copy?" ||
                redoPreview.Action != "Copy again" ||
                redoPreview.Item != Path.GetFileName(destination) ||
                redoPreview.FromPath != source ||
                redoPreview.ToPath != destination)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            if (!CtrlZUndoDialog.SelfTestCompactContract(redoPreview))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            BrokerResult redoResult = setupWorkspace.RunRedo(redoPreview.TransactionId);
            OwnedUndoPreview? redoneUndoPreview = setupWorkspace.FindMostRecentAvailableUndoPreview();
            if (redoResult.ExitCode != 0 ||
                !File.Exists(destination) ||
                redoneUndoPreview is null ||
                redoneUndoPreview.TransactionId == redoSourceTransactionId ||
                redoneUndoPreview.Title != "Undo copy?")
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            string deletedOriginal = Path.Combine(dataRoot, "deleted-original.txt");
            string observedDeletePayload = Path.Combine(dataRoot, "deleted-payload.txt");
            File.WriteAllText(observedDeletePayload, "payload backed delete");
            Guid deleteTransactionId = setupWorkspace.RecordObservedDeleteFromPayload(deletedOriginal, observedDeletePayload);
            OwnedUndoPreview deletePreview = setupWorkspace.FindMostRecentAvailableUndoPreview()
                ?? throw new InvalidOperationException("Safe File Undo Ctrl+Z smoke did not find the payload backed delete.");
            if (deletePreview.TransactionId != deleteTransactionId ||
                deletePreview.Title != "Undo delete?" ||
                deletePreview.Item != Path.GetFileName(deletedOriginal))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            string storedPayload = Directory.EnumerateFiles(dataRoot, Path.GetFileName(deletedOriginal), SearchOption.AllDirectories).Single();
            File.Delete(storedPayload);

            OwnedUndoPreview? unavailablePayloadPreview = setupWorkspace.FindMostRecentAvailableUndoPreview();
            if (unavailablePayloadPreview is not null &&
                unavailablePayloadPreview.TransactionId == deleteTransactionId)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            string activeLimitRoot = Path.Combine(root, "ActiveLimit");
            Directory.CreateDirectory(activeLimitRoot);
            string oldestDestination = "";
            for (int index = 0; index < 26; index++)
            {
                string activeSource = Path.Combine(activeLimitRoot, $"source-{index:D2}.txt");
                string activeDestination = Path.Combine(activeLimitRoot, $"destination-{index:D2}.txt");
                File.WriteAllText(activeSource, $"active limit source {index}");
                File.Copy(activeSource, activeDestination);
                setupWorkspace.RecordObservedCopy(activeSource, activeDestination);
                if (!File.Exists(activeDestination))
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }

                if (index == 0)
                {
                    oldestDestination = activeDestination;
                }
            }

            for (int index = 25; index >= 1; index--)
            {
                OwnedUndoPreview activePreview = setupWorkspace.FindMostRecentAvailableUndoPreview()
                    ?? throw new InvalidOperationException("Safe File Undo active limit smoke lost an expected active undo.");
                BrokerResult activeUndoResult = setupWorkspace.RunBroker(["--undo", activePreview.TransactionId.ToString("D")]);
                if (activeUndoResult.ExitCode != 0)
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }
            }

            if (setupWorkspace.FindMostRecentAvailableUndoPreview() is not null ||
                !File.Exists(oldestDestination))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            BrokerResult undoResult = setupWorkspace.RunBroker(["--undo", transactionId.ToString("D")]);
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
