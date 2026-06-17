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
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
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
        string selfTestTrace = Path.Combine(Path.GetTempPath(), "SafeFileUndo.ExplorerCtrlZSelfTest.trace.log");
        void TraceSelfTest(string message)
        {
            try
            {
                File.AppendAllText(selfTestTrace, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
            }
            catch
            {
            }
        }

        try
        {
            File.Delete(selfTestTrace);
            TraceSelfTest("start");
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
            TraceSelfTest("record single copy");

            using SafeOpsWorkspace setupWorkspace = SafeOpsWorkspace.Open(root);
            if (setupWorkspace.FindMostRecentAvailableUndoPreview() is not null)
            {
                TraceSelfTest("failed initial preview expected null");
                Shutdown(1);
                return Task.CompletedTask;
            }

            TraceSelfTest("copy source to destination");
            File.Copy(source, destination);
            TraceSelfTest("record observed copy");
            Guid transactionId = setupWorkspace.RecordObservedCopy(source, destination);
            if (!File.Exists(destination))
            {
                TraceSelfTest("failed destination missing after copy");
                Shutdown(1);
                return Task.CompletedTask;
            }

            TraceSelfTest("open stale lookup workspace");
            using SafeOpsWorkspace staleLookupWorkspace = SafeOpsWorkspace.Open(root);
            OwnedUndoPreview? restartedWorkspacePreview = staleLookupWorkspace.FindMostRecentAvailableUndoPreview();
            if (restartedWorkspacePreview is null ||
                restartedWorkspacePreview.TransactionId != transactionId)
            {
                TraceSelfTest($"failed restarted preview transaction={restartedWorkspacePreview?.TransactionId:D} expected={transactionId:D}");
                Shutdown(1);
                return Task.CompletedTask;
            }

            TraceSelfTest("lookup preview");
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
                TraceSelfTest($"failed preview contract transaction={preview.TransactionId:D} title={preview.Title} action={preview.Action} item={preview.Item} to={preview.ToPath}");
                Shutdown(1);
                return Task.CompletedTask;
            }

            bool compactContract = CtrlZUndoDialog.SelfTestCompactContract(preview);
            TraceSelfTest($"single compact contract result={compactContract}");
            if (!compactContract)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            var shortDrivePathPreview = new OwnedUndoPreview(
                Guid.NewGuid(),
                "Move",
                "Move",
                "Move a folder back.",
                "Undo move?",
                "Move back",
                "cross-volume-folder",
                @"V:\SafeOpsCrossVolume\cross-volume-folder",
                Path.Combine(root, "CrossVolumeFolderSource", "cross-volume-folder"),
                "1. Move",
                [new AffectedItemPreview("cross-volume-folder", @"V:\SafeOpsCrossVolume", "Folder")]);
            bool shortDriveCompact = CtrlZUndoDialog.SelfTestCompactContract(shortDrivePathPreview);
            TraceSelfTest($"short drive compact contract result={shortDriveCompact}");
            if (!shortDriveCompact)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            bool multiItemContract = CtrlZUndoDialog.SelfTestMultiItemContract();
            TraceSelfTest($"multi item contract result={multiItemContract}");
            if (!multiItemContract)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }
            bool nativeMultiLayout = CtrlZUndoDialog.SelfTestNativeMultiItemLayout(out string nativeMultiLayoutDiagnostic);
            TraceSelfTest($"native multi layout result={nativeMultiLayout} {nativeMultiLayoutDiagnostic}");
            if (!nativeMultiLayout)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }
            bool nativeTheme = CtrlZUndoDialog.SelfTestNativeThemeContract();
            TraceSelfTest($"native theme result={nativeTheme}");
            if (!nativeTheme)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }
            TraceSelfTest("single and dialog contracts passed");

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
            TraceSelfTest("batch copy passed");

            string moveCopyPhaseRoot = Path.Combine(root, "MoveCopyPhase");
            string moveCopyPhaseOriginal = Path.Combine(moveCopyPhaseRoot, "OriginalFolder");
            string moveCopyPhaseCurrent = Path.Combine(moveCopyPhaseRoot, "CurrentFolder");
            Directory.CreateDirectory(moveCopyPhaseOriginal);
            Directory.CreateDirectory(moveCopyPhaseCurrent);
            File.WriteAllText(Path.Combine(moveCopyPhaseOriginal, "payload.txt"), "original remains during cross-volume move");
            File.WriteAllText(Path.Combine(moveCopyPhaseCurrent, "payload.txt"), "original remains during cross-volume move");
            Guid moveCopyPhaseTransactionId = setupWorkspace.RecordObservedMoveBatch([
                new ObservedPathPair(moveCopyPhaseOriginal, moveCopyPhaseCurrent)
            ]);
            BrokerResult moveCopyPhaseUndoResult = setupWorkspace.RunBroker(["--undo", moveCopyPhaseTransactionId.ToString("D")]);
            if (moveCopyPhaseUndoResult.ExitCode != 0 ||
                !Directory.Exists(moveCopyPhaseOriginal) ||
                Directory.Exists(moveCopyPhaseCurrent))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }
            TraceSelfTest("copy-phase move undo passed");

            if (OperatingSystem.IsWindows())
            {
                string? driveLetter = FindFreeDriveLetter();
                if (driveLetter is null)
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }

                string crossRootSource = Path.Combine(root, "CrossRootSource", "folder");
                string crossRootBacking = Path.Combine(root, "CrossRootBacking");
                Directory.CreateDirectory(crossRootSource);
                Directory.CreateDirectory(crossRootBacking);
                File.WriteAllText(Path.Combine(crossRootSource, "payload.txt"), "cross-root folder move undo");
                RunSubst($"{driveLetter}:", crossRootBacking);
                try
                {
                    string crossRootCurrent = Path.Combine($@"{driveLetter}:\", "folder");
                    Directory.CreateDirectory(crossRootCurrent);
                    File.Copy(Path.Combine(crossRootSource, "payload.txt"), Path.Combine(crossRootCurrent, "payload.txt"));
                    Directory.Delete(crossRootSource, recursive: true);
                    Guid crossRootMoveTransactionId = setupWorkspace.RecordObservedMoveBatch([
                        new ObservedPathPair(crossRootSource, crossRootCurrent)
                    ]);
                    BrokerResult crossRootMoveUndoResult = setupWorkspace.RunBroker(["--undo", crossRootMoveTransactionId.ToString("D")]);
                    if (crossRootMoveUndoResult.ExitCode != 0 ||
                        !Directory.Exists(crossRootSource) ||
                        Directory.Exists(crossRootCurrent) ||
                        !File.Exists(Path.Combine(crossRootSource, "payload.txt")))
                    {
                        Shutdown(1);
                        return Task.CompletedTask;
                    }
                }
                finally
                {
                    RunSubst($"{driveLetter}:", "/D");
                }
            }
            TraceSelfTest("cross-root move undo passed");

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
            TraceSelfTest("batch rename undo redo passed");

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
            TraceSelfTest("batch delete undo redo passed");

            string singleDeleteRoot = Path.Combine(root, "SingleDelete");
            Directory.CreateDirectory(singleDeleteRoot);
            string singleDeleteOriginal = Path.Combine(singleDeleteRoot, "deleted-single.txt");
            string singleDeletePayload = Path.Combine(singleDeleteRoot, "payload-single.txt");
            File.WriteAllText(singleDeletePayload, "single delete");
            Guid singleDeleteTransactionId = setupWorkspace.RecordObservedDeleteFromPayload(singleDeleteOriginal, singleDeletePayload);
            BrokerResult singleDeleteUndoResult = setupWorkspace.RunBroker(["--undo", singleDeleteTransactionId.ToString("D")]);
            if (singleDeleteUndoResult.ExitCode != 0 ||
                !File.Exists(singleDeleteOriginal) ||
                File.ReadAllText(singleDeleteOriginal) != "single delete")
            {
                Shutdown(1);
                return Task.CompletedTask;
            }
            TraceSelfTest("single observed delete undo passed");

            using (SafeOpsWorkspace orderingWorkspace = SafeOpsWorkspace.Open(Path.Combine(root, "ActiveOrdering")))
            {
                string orderingRoot = Path.Combine(root, "ActiveOrderingData");
                Directory.CreateDirectory(orderingRoot);
                string staleDeleteOriginal = Path.Combine(orderingRoot, "older-delete.txt");
                string staleDeletePayload = Path.Combine(orderingRoot, "older-delete-payload.txt");
                string orderingRenameOriginal = Path.Combine(orderingRoot, "rename-original.txt");
                string orderingRenameDestination = Path.Combine(orderingRoot, "rename-destination.txt");
                File.WriteAllText(staleDeletePayload, "older delete");
                File.WriteAllText(orderingRenameDestination, "newer rename");

                DateTimeOffset observedBase = DateTimeOffset.UtcNow;
                orderingWorkspace.RecordObservedDeleteBatchFromPayloads(
                    [new ObservedDeletePayload(staleDeleteOriginal, staleDeletePayload)],
                    observedBase);
                Guid orderingRenameTransactionId = orderingWorkspace.RecordObservedRenameBatch(
                    [new ObservedPathPair(orderingRenameOriginal, orderingRenameDestination)],
                    observedBase.AddMilliseconds(100));
                OwnedUndoPreview orderingPreview = orderingWorkspace.FindMostRecentAvailableUndoPreview()
                    ?? throw new InvalidOperationException("Safe File Undo active ordering smoke did not find an undo transaction.");
                if (orderingPreview.TransactionId != orderingRenameTransactionId ||
                    orderingPreview.Title != "Undo rename?")
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }
            }
            TraceSelfTest("active ordering passed");

            if (!ExplorerNativeOperationWatcher.IsExplorerGeneratedCopyNameForSelfTest("report.txt", "report - Copy.txt") ||
                !ExplorerNativeOperationWatcher.IsExplorerGeneratedCopyNameForSelfTest("report.txt", "report - Copy (2).txt") ||
                !ExplorerNativeOperationWatcher.IsExplorerGeneratedCopyNameForSelfTest("report.txt", "report (1).txt") ||
                ExplorerNativeOperationWatcher.IsExplorerGeneratedCopyNameForSelfTest("report.txt", "other (1).txt"))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }
            string matchRoot = Path.Combine(root, "GeneratedNameMatching");
            string matchDestination = Path.Combine(matchRoot, "vocals - Copy.flac");
            string exactSource = Path.Combine(matchRoot, "source", "vocals - Copy.flac");
            string baseSource = Path.Combine(matchRoot, "source", "vocals.flac");
            string? matchedSource = ExplorerNativeOperationWatcher.FindClipboardSourceForDestinationForSelfTest(
                matchDestination,
                [baseSource, exactSource],
                move: true);
            if (!string.Equals(matchedSource, exactSource, StringComparison.OrdinalIgnoreCase))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }
            TraceSelfTest("generated copy name matching passed");

            string publicDocumentsProbe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
                "SafeOpsInternalPathFilterProbe");
            if (!ExplorerNativeOperationWatcher.IsIgnoredNoisePathForSelfTest(Path.Combine(publicDocumentsProbe, ".safe-file-undo", "Payloads", "C", "payload.txt")) ||
                ExplorerNativeOperationWatcher.IsIgnoredNoisePathForSelfTest(Path.Combine(publicDocumentsProbe, "user-file.txt")))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }
            TraceSelfTest("internal path filter passed");

            using (SafeOpsWorkspace duplicateCopyWorkspace = SafeOpsWorkspace.Open(Path.Combine(root, "DuplicateCopyBatch")))
            {
                string duplicateRoot = Path.Combine(root, "DuplicateCopyBatchData");
                Directory.CreateDirectory(duplicateRoot);
                string duplicateSource = Path.Combine(duplicateRoot, "song.flac");
                string duplicateOne = Path.Combine(duplicateRoot, "song - Copy.flac");
                string duplicateTwo = Path.Combine(duplicateRoot, "song - Copy (2).flac");
                File.WriteAllText(duplicateSource, "source");
                File.WriteAllText(duplicateOne, "copy one");
                File.WriteAllText(duplicateTwo, "copy two");
                Guid duplicateCopyTransactionId = duplicateCopyWorkspace.RecordObservedCopyBatch([
                    new ObservedPathPair(duplicateSource, duplicateOne),
                    new ObservedPathPair(duplicateSource, duplicateTwo)
                ]);
                OwnedUndoPreview duplicateCopyPreview = duplicateCopyWorkspace.FindMostRecentAvailableUndoPreview()
                    ?? throw new InvalidOperationException("Safe File Undo duplicate-copy smoke did not find an owned undo transaction.");
                if (duplicateCopyPreview.TransactionId != duplicateCopyTransactionId ||
                    duplicateCopyPreview.Title != "Undo copy?" ||
                    duplicateCopyPreview.AffectedItems.Count != 2)
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }

                BrokerResult duplicateCopyUndo = duplicateCopyWorkspace.RunBroker(["--undo", duplicateCopyTransactionId.ToString("D")]);
                TraceSelfTest(
                    $"duplicate copy undo result exit={duplicateCopyUndo.ExitCode} source={File.Exists(duplicateSource)} one={File.Exists(duplicateOne)} two={File.Exists(duplicateTwo)} stdout={duplicateCopyUndo.Output.Trim()} stderr={duplicateCopyUndo.Error.Trim()}");
                if (duplicateCopyUndo.ExitCode != 0 ||
                    !File.Exists(duplicateSource) ||
                    File.Exists(duplicateOne) ||
                    File.Exists(duplicateTwo))
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }
            }
            TraceSelfTest("duplicate copy batch preservation passed");

            using (SafeOpsWorkspace stalePreviewWorkspace = SafeOpsWorkspace.Open(Path.Combine(root, "StalePreviewInvalidation")))
            {
                string staleRoot = Path.Combine(root, "StalePreviewInvalidationData");
                Directory.CreateDirectory(staleRoot);
                string staleSource = Path.Combine(staleRoot, "source.txt");
                string staleDestination = Path.Combine(staleRoot, "source - Copy.txt");
                File.WriteAllText(staleSource, "source");
                File.WriteAllText(staleDestination, "copy");
                Guid staleTransactionId = stalePreviewWorkspace.RecordObservedCopy(staleSource, staleDestination);
                File.Delete(staleDestination);
                if (stalePreviewWorkspace.FindMostRecentAvailableUndoPreview()?.TransactionId == staleTransactionId)
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }
            }
            TraceSelfTest("stale undo preview invalidation passed");

            using (SafeOpsWorkspace failedUndoWorkspace = SafeOpsWorkspace.Open(Path.Combine(root, "FailedUndoInvalidation")))
            {
                string failedRoot = Path.Combine(root, "FailedUndoInvalidationData");
                Directory.CreateDirectory(failedRoot);
                string failedSource = Path.Combine(failedRoot, "source.txt");
                string failedDestination = Path.Combine(failedRoot, "source - Copy.txt");
                File.WriteAllText(failedSource, "source");
                File.WriteAllText(failedDestination, "copy");
                Guid failedTransactionId = failedUndoWorkspace.RecordObservedCopy(failedSource, failedDestination);
                File.WriteAllText(failedDestination, "changed after tracking");
                BrokerResult failedUndo = failedUndoWorkspace.RunBroker(["--undo", failedTransactionId.ToString("D")]);
                string failedDetail = failedUndoWorkspace.GetTransactionDetail(failedTransactionId);
                if (failedUndo.ExitCode == 0 ||
                    failedUndoWorkspace.FindMostRecentAvailableUndoPreview()?.TransactionId == failedTransactionId ||
                    !failedDetail.Contains("Status: Failed", StringComparison.Ordinal) ||
                    !failedDetail.Contains("Undo: Invalidated", StringComparison.Ordinal))
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }
            }
            TraceSelfTest("failed undo invalidation passed");

            if (ExplorerNativeOperationWatcher.ShouldFlushPendingClipboardBatchForSelfTest(
                    force: false,
                    idleTime: TimeSpan.FromMilliseconds(100)) ||
                !ExplorerNativeOperationWatcher.ShouldFlushPendingClipboardBatchForSelfTest(
                    force: true,
                    idleTime: TimeSpan.Zero) ||
                !ExplorerNativeOperationWatcher.ShouldFlushPendingClipboardBatchForSelfTest(
                    force: false,
                    idleTime: TimeSpan.FromSeconds(1)))
            {
                Shutdown(1);
                return Task.CompletedTask;
            }
            TraceSelfTest("clipboard batch flush guard passed");

            using (SafeOpsWorkspace createWorkspace = SafeOpsWorkspace.Open(Path.Combine(root, "ObservedCreate")))
            {
                string createRoot = Path.Combine(root, "ObservedCreateData");
                Directory.CreateDirectory(createRoot);
                string createdPath = Path.Combine(createRoot, "new-file.txt");
                File.WriteAllText(createdPath, "created bytes");
                Guid createTransactionId = createWorkspace.RecordObservedCreate(createdPath);
                OwnedUndoPreview createPreview = createWorkspace.FindMostRecentAvailableUndoPreview()
                    ?? throw new InvalidOperationException("Safe File Undo create smoke did not find an undo transaction.");
                if (createPreview.TransactionId != createTransactionId ||
                    createPreview.Title != "Undo create?" ||
                    createPreview.Action != "Remove created item")
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }

                BrokerResult createUndoResult = createWorkspace.RunBroker(["--undo", createTransactionId.ToString("D")]);
                OwnedUndoPreview createRedoPreview = createWorkspace.FindMostRecentAvailableRedoPreview()
                    ?? throw new InvalidOperationException("Safe File Undo create smoke did not find a redo transaction.");
                if (createUndoResult.ExitCode != 0 ||
                    File.Exists(createdPath) ||
                    createRedoPreview.Title != "Redo create?")
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }

                BrokerResult createRedoResult = createWorkspace.RunRedo(createTransactionId);
                OwnedUndoPreview createRedonePreview = createWorkspace.FindMostRecentAvailableUndoPreview()
                    ?? throw new InvalidOperationException("Safe File Undo create smoke did not find a redone undo transaction.");
                if (createRedoResult.ExitCode != 0 ||
                    !File.Exists(createdPath) ||
                    File.ReadAllText(createdPath) != "created bytes" ||
                    createRedonePreview.Title != "Undo create?")
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }

                createWorkspace.RemoveActiveUndo(createRedonePreview.TransactionId);
                if (createWorkspace.FindMostRecentAvailableUndoPreview()?.TransactionId == createRedonePreview.TransactionId)
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }
            }
            TraceSelfTest("observed create undo redo passed");

            setupWorkspace.ResetActiveUndoSession();
            if (setupWorkspace.FindMostRecentAvailableUndoPreview() is null)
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
            TraceSelfTest("single redo passed");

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
            TraceSelfTest("missing payload hidden passed");

            string activeRetentionRoot = Path.Combine(root, "ActiveRetention");
            Directory.CreateDirectory(activeRetentionRoot);
            string oldestDestination = "";
            for (int index = 0; index < 30; index++)
            {
                string activeSource = Path.Combine(activeRetentionRoot, $"source-{index:D2}.txt");
                string activeDestination = Path.Combine(activeRetentionRoot, $"destination-{index:D2}.txt");
                File.WriteAllText(activeSource, $"active retention source {index}");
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

            for (int index = 29; index >= 1; index--)
            {
                OwnedUndoPreview activePreview = setupWorkspace.FindMostRecentAvailableUndoPreview()
                    ?? throw new InvalidOperationException("Safe File Undo active retention smoke lost an expected active undo.");
                BrokerResult activeUndoResult = setupWorkspace.RunBroker(["--undo", activePreview.TransactionId.ToString("D")]);
                if (activeUndoResult.ExitCode != 0)
                {
                    Shutdown(1);
                    return Task.CompletedTask;
                }
            }

            OwnedUndoPreview oldestPreview = setupWorkspace.FindMostRecentAvailableUndoPreview()
                ?? throw new InvalidOperationException("Safe File Undo active retention smoke pruned the oldest still-reachable undo.");
            if (oldestPreview.ToPath != oldestDestination)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }

            BrokerResult oldestUndoResult = setupWorkspace.RunBroker(["--undo", oldestPreview.TransactionId.ToString("D")]);
            if (oldestUndoResult.ExitCode != 0 ||
                File.Exists(oldestDestination) ||
                setupWorkspace.FindMostRecentAvailableUndoPreview() is null)
            {
                Shutdown(1);
                return Task.CompletedTask;
            }
            TraceSelfTest("active retention passed");

            BrokerResult undoResult = setupWorkspace.RunBroker(["--undo", transactionId.ToString("D")]);
            using SafeOpsWorkspace verifyWorkspace = SafeOpsWorkspace.Open(root);
            bool passed = undoResult.ExitCode == 0 &&
                !File.Exists(destination) &&
                verifyWorkspace.FindMostRecentAvailableRedoPreview() is not null;
            TraceSelfTest($"final passed={passed} undoExit={undoResult.ExitCode}");
            Shutdown(passed ? 0 : 1);
        }
        catch (Exception ex)
        {
            TraceSelfTest($"exception {ex.GetType().Name}: {ex.Message}");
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

    private static string? FindFreeDriveLetter()
    {
        for (char letter = 'Z'; letter >= 'P'; letter--)
        {
            if (!Directory.Exists($@"{letter}:\"))
            {
                return letter.ToString();
            }
        }

        return null;
    }

    private static void RunSubst(string drive, string target)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "subst.exe",
            Arguments = string.Equals(target, "/D", StringComparison.OrdinalIgnoreCase)
                ? $"{drive} /D"
                : $"{drive} \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Could not start subst.exe.");
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"subst failed with exit code {process.ExitCode}.");
        }
    }
}
