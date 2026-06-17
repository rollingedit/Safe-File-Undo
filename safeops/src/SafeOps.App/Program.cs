using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Notifications;
using SafeOps.Operations;
using SafeOps.Storage;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

const string InstanceSuffixEnvironmentVariable = "SAFEOPS_INSTANCE_SUFFIX";
const string AppDataRootEnvironmentVariable = "SAFEOPS_APPDATA_ROOT";

if (args.Length == 0)
{
    Environment.ExitCode = RunDefaultLaunch(GetLocalAppDataRoot(), Console.Out);
    return;
}

if (args.Length >= 1 && string.Equals(args[0], "--ui", StringComparison.Ordinal))
{
    Environment.ExitCode = RunDesktopUi(args.Skip(1).ToArray(), Console.Error);
    return;
}

if (args is ["--health"])
{
    string root = GetLocalAppDataRoot();
    IReadOnlyList<HealthCheckResult> results = RunHealthCheck(root, DateTimeOffset.UtcNow);

    foreach (HealthCheckResult result in results)
    {
        Console.WriteLine($"{result.Status}: {result.Component}: {result.Message}");
    }

    if (results.Any(result => result.Status == HealthCheckStatus.Failed))
    {
        Environment.ExitCode = 1;
    }

    return;
}

if (args is ["--tray"])
{
    Environment.ExitCode = RunStatusMode(GetLocalAppDataRoot(), Console.Out);
    return;
}

if (args is ["--tray-background"])
{
    Environment.ExitCode = RunStatusBackground(GetLocalAppDataRoot(), Console.Out, CancellationToken.None);
    return;
}

if (args is ["--repair"])
{
    string root = GetLocalAppDataRoot();
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    var repair = new SafeOpsRepairService(database, Path.Combine(root, "Payloads"));
    IReadOnlyList<RepairResult> results = repair.Repair()
        .Concat([RunIntegrationRepair()])
        .ToArray();

    foreach (RepairResult result in results)
    {
        Console.WriteLine($"{(result.Repaired ? "Repaired" : "Failed")}: {result.Component}: {result.Message}");
    }

    if (results.Any(result => !result.Repaired))
    {
        Environment.ExitCode = 1;
    }

    return;
}

if (args is ["--can-upgrade"])
{
    Environment.ExitCode = RunUpgradeGuard(GetLocalAppDataRoot(), Console.Out, Console.Error);
    return;
}

if (args is ["--self-test-single-instance"])
{
    Environment.ExitCode = RunSingleInstanceSelfTest(Console.Out, Console.Error);
    return;
}

if (args is ["--self-test-true-cross-root-observed-undo"])
{
    Environment.ExitCode = RunTrueCrossRootObservedUndoSelfTest(Console.Out, Console.Error);
    return;
}

if (args is ["--self-test-owned-explorer-operation"])
{
    Environment.ExitCode = RunOwnedExplorerOperationSelfTest(Console.Out, Console.Error);
    return;
}

if (args is ["--register-application-restart"])
{
    Environment.ExitCode = RunApplicationRestartRegistration(Console.Out, Console.Error);
    return;
}

if (args is ["--unregister-application-restart"])
{
    Environment.ExitCode = RunApplicationRestartUnregistration(Console.Out, Console.Error);
    return;
}

if (args is ["--register-application-recovery"])
{
    Environment.ExitCode = RunApplicationRecoveryRegistration(Console.Out, Console.Error);
    return;
}

if (args is ["--unregister-application-recovery"])
{
    Environment.ExitCode = RunApplicationRecoveryUnregistration(Console.Out, Console.Error);
    return;
}

if (args is ["--history"])
{
    string root = GetLocalAppDataRoot();
    RunRetentionSweep(root, DateTimeOffset.UtcNow);
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);

    WriteHistory(transactions, Console.Out, 20);
    return;
}

if (args is ["--history", "--limit", var limitText])
{
    if (!int.TryParse(limitText, out int limit) || limit <= 0)
    {
        Console.Error.WriteLine("History limit must be a positive integer.");
        Environment.ExitCode = 1;
        return;
    }

    string root = GetLocalAppDataRoot();
    RunRetentionSweep(root, DateTimeOffset.UtcNow);
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);

    WriteHistory(transactions, Console.Out, limit);
    return;
}

if (args is ["--transaction", var transactionIdText])
{
    if (!Guid.TryParse(transactionIdText, out Guid transactionId))
    {
        Console.Error.WriteLine("Transaction id must be a GUID.");
        Environment.ExitCode = 1;
        return;
    }

    string root = GetLocalAppDataRoot();
    RunRetentionSweep(root, DateTimeOffset.UtcNow);
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);

    if (!WriteTransactionDetail(transactions, steps, payloads, transactionId, Console.Out))
    {
        Console.Error.WriteLine($"Safe File Undo transaction was not found: {transactionId:D}");
        Environment.ExitCode = 1;
    }

    return;
}

if (args is ["--undo", var undoTransactionIdText])
{
    if (!Guid.TryParse(undoTransactionIdText, out Guid undoTransactionId))
    {
        Console.Error.WriteLine("Transaction id must be a GUID.");
        Environment.ExitCode = 1;
        return;
    }

    RunRetentionSweep(GetLocalAppDataRoot(), DateTimeOffset.UtcNow);
    Environment.ExitCode = RunCliOperation(() => RunUndo(GetLocalAppDataRoot(), undoTransactionId), Console.Out, Console.Error);
    return;
}

if (args is ["--handle-notification", var notificationRoute])
{
    Environment.ExitCode = RunNotificationRoute(GetLocalAppDataRoot(), notificationRoute, Console.Out, Console.Error);
    return;
}

if (args is ["--show-test-toast"])
{
    Environment.ExitCode = RunWindowsToastSmoke(Console.Out, Console.Error);
    return;
}

if (args is ["--retention-sweep"])
{
    int expired = RunRetentionSweep(GetLocalAppDataRoot(), DateTimeOffset.UtcNow);
    Console.WriteLine($"Safe File Undo retention sweep expired {expired} payload(s).");
    return;
}

if (args is ["--preview-delete", var exportDeletePath, "--export", var exportDeleteFile])
{
    Environment.ExitCode = RunPreviewOperation("Delete", writer => WriteDeletePreview(GetLocalAppDataRoot(), exportDeletePath, writer), Console.Out, exportDeleteFile);
    return;
}

if (args is ["--preview-move", var exportMoveSource, var exportMoveDestination, "--export", var exportMoveFile])
{
    Environment.ExitCode = RunPreviewOperation("Move", writer => WriteMovePreview(exportMoveSource, exportMoveDestination, writer), Console.Out, exportMoveFile);
    return;
}

if (args is ["--preview-copy", var exportCopySource, var exportCopyDestination, "--export", var exportCopyFile])
{
    Environment.ExitCode = RunPreviewOperation("Copy", writer => WriteCopyPreview(GetLocalAppDataRoot(), exportCopySource, exportCopyDestination, writer), Console.Out, exportCopyFile);
    return;
}

if (args is ["--preview-replace", var exportReplacement, var exportReplaceDestination, "--export", var exportReplaceFile])
{
    Environment.ExitCode = RunPreviewOperation("Replace", writer => WriteReplacePreview(GetLocalAppDataRoot(), exportReplacement, exportReplaceDestination, writer), Console.Out, exportReplaceFile);
    return;
}

if (args is ["--preview-rename", var exportRenameSource, var exportNewName, "--export", var exportRenameFile])
{
    Environment.ExitCode = RunPreviewOperation("Rename", writer => WriteRenamePreview(exportRenameSource, exportNewName, writer), Console.Out, exportRenameFile);
    return;
}

if (args is ["--preview-folder-merge", var exportMergeSource, var exportMergeDestination, "--export", var exportMergeFile])
{
    Environment.ExitCode = RunPreviewOperation("FolderMerge", writer => WriteFolderMergePreview(exportMergeSource, exportMergeDestination, writer), Console.Out, exportMergeFile);
    return;
}

if (args is ["--preview-delete", var previewDeletePath])
{
    Environment.ExitCode = RunPreviewOperation("Delete", writer => WriteDeletePreview(GetLocalAppDataRoot(), previewDeletePath, writer), Console.Out);
    return;
}

if (args is ["--preview-move", var previewMoveSource, var previewMoveDestination])
{
    Environment.ExitCode = RunPreviewOperation("Move", writer => WriteMovePreview(previewMoveSource, previewMoveDestination, writer), Console.Out);
    return;
}

if (args is ["--preview-copy", var previewCopySource, var previewCopyDestination])
{
    Environment.ExitCode = RunPreviewOperation("Copy", writer => WriteCopyPreview(GetLocalAppDataRoot(), previewCopySource, previewCopyDestination, writer), Console.Out);
    return;
}

if (args is ["--preview-replace", var previewReplacement, var previewReplaceDestination])
{
    Environment.ExitCode = RunPreviewOperation("Replace", writer => WriteReplacePreview(GetLocalAppDataRoot(), previewReplacement, previewReplaceDestination, writer), Console.Out);
    return;
}

if (args is ["--preview-rename", var previewRenameSource, var previewNewName])
{
    Environment.ExitCode = RunPreviewOperation("Rename", writer => WriteRenamePreview(previewRenameSource, previewNewName, writer), Console.Out);
    return;
}

if (args is ["--preview-folder-merge", var previewMergeSource, var previewMergeDestination])
{
    Environment.ExitCode = RunPreviewOperation("FolderMerge", writer => WriteFolderMergePreview(previewMergeSource, previewMergeDestination, writer), Console.Out);
    return;
}

if (args is ["--safe-delete", var deletePath])
{
    Environment.ExitCode = RunCliOperation(() => RunSafeDelete(GetLocalAppDataRoot(), deletePath), Console.Out, Console.Error);
    return;
}

if (args is ["--safe-move", var moveSource, var moveDestination])
{
    Environment.ExitCode = RunCliOperation(() => RunSafeMove(GetLocalAppDataRoot(), moveSource, moveDestination), Console.Out, Console.Error);
    return;
}

if (args is ["--safe-copy", var copySource, var copyDestination])
{
    Environment.ExitCode = RunCliOperation(() => RunSafeCopy(GetLocalAppDataRoot(), copySource, copyDestination), Console.Out, Console.Error);
    return;
}

if (args is ["--safe-replace", var replacementPath, var replaceDestination])
{
    Environment.ExitCode = RunCliOperation(() => RunSafeReplace(GetLocalAppDataRoot(), replacementPath, replaceDestination), Console.Out, Console.Error);
    return;
}

if (args is ["--safe-rename", var renameSource, var newName])
{
    Environment.ExitCode = RunCliOperation(() => RunSafeRename(GetLocalAppDataRoot(), renameSource, newName), Console.Out, Console.Error);
    return;
}

if (args is ["--safe-folder-merge", var mergeSource, var mergeDestination])
{
    Environment.ExitCode = RunCliOperation(() => RunSafeFolderMerge(GetLocalAppDataRoot(), mergeSource, mergeDestination), Console.Out, Console.Error);
    return;
}

if (args is ["--own-explorer-operation", "--manifest", var operationManifestPath])
{
    Environment.ExitCode = RunCliOperation(
        () => RunOwnedExplorerOperation(GetLocalAppDataRoot(), operationManifestPath),
        Console.Out,
        Console.Error);
    return;
}

if (args is ["--from-explorer", "--manifest", var manifestPath])
{
    if (!File.Exists(manifestPath))
    {
        Console.Error.WriteLine($"Safe File Undo Explorer manifest was not found: {manifestPath}");
        Environment.ExitCode = 1;
        return;
    }

    string[] selectedPaths = File.ReadAllLines(manifestPath)
        .Where(path => !string.IsNullOrWhiteSpace(path))
        .ToArray();

    try
    {
        File.Delete(manifestPath);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"Safe File Undo Explorer manifest could not be removed after reading: {ex.Message}");
        Environment.ExitCode = 1;
        return;
    }

    WriteExplorerOperationChooser(selectedPaths, Console.Out);

    return;
}

if (args is ["--self-test-tray"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.TraySmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    using var output = new StringWriter();
    int exitCode = RunStatusMode(root, output);
    string text = output.ToString();

    if (exitCode != 0 || !text.Contains("Safe File Undo status mode completed.", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Status mode smoke failed.");
    }

    Console.WriteLine("Safe File Undo status mode smoke passed.");
    return;
}

if (args is ["--self-test-tray-background"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.TrayBackgroundSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    using var output = new StringWriter();
    int exitCode = RunStatusBackground(root, output, CancellationToken.None, iterations: 2, interval: TimeSpan.Zero);
    string text = output.ToString();

    if (exitCode != 0 ||
        CountOccurrences(text, "Safe File Undo status mode completed.") != 2 ||
        !text.Contains("Safe File Undo background status started.", StringComparison.Ordinal) ||
        !text.Contains("Safe File Undo background status stopped.", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Background status smoke failed.");
    }

    Console.WriteLine("Safe File Undo background status smoke passed.");
    return;
}

if (args is ["--self-test-explorer-chooser"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.ExplorerChooserSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string file = Path.Combine(root, "selected.txt");
    string directory = Path.Combine(root, "selected-directory");
    string missing = Path.Combine(root, "missing.txt");
    File.WriteAllText(file, "selected");
    Directory.CreateDirectory(directory);

    using var output = new StringWriter();
    WriteExplorerOperationChooser([file, directory, missing], output);
    string text = output.ToString();
    foreach (string expected in new[]
    {
        "Safe File Undo Explorer activation: 3 selected item(s).",
        $"Selected: {file}",
        "Action: Safe Delete",
        "Action: Safe Move",
        "Action: Safe Copy",
        "Action: Safe Rename",
        $"Selected: {directory}",
        "Action: Folder Merge",
        $"Selected: {missing}",
        "ExactUndo: Unavailable",
        "Reason:"
    })
    {
        if (!text.Contains(expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Explorer chooser smoke did not include: {expected}");
        }
    }

    Console.WriteLine("Safe File Undo Explorer chooser smoke passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-launch"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.LaunchSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    using var output = new StringWriter();
    int exitCode = RunDefaultLaunch(root, output);
    string text = output.ToString();

    if (exitCode != 0 || !text.Contains("Safe File Undo developer launch completed.", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Default launch smoke failed.");
    }

    Console.WriteLine("Safe File Undo default launch smoke passed.");
    return;
}

if (args is ["--self-test-notification-actions"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.NotificationSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string dataRoot = Path.Combine(root, "data");
    Directory.CreateDirectory(dataRoot);
    string source = Path.Combine(dataRoot, "source.txt");
    string destination = Path.Combine(dataRoot, "destination.txt");
    File.WriteAllText(source, "notification bytes");
    TransactionRecord transaction = RunSafeCopy(root, source, destination);
    var notification = new SafeOpsNotificationFactory().OperationCompleted(transaction);
    string viewRoute = notification.Actions.Single(action => action.Kind == NotificationActionKind.View).Arguments;
    string undoRoute = notification.Actions.Single(action => action.Kind == NotificationActionKind.Undo).Arguments;

    using var output = new StringWriter();
    using var error = new StringWriter();
    int viewExitCode = RunNotificationRoute(root, viewRoute, output, error);
    int undoExitCode = RunNotificationRoute(root, undoRoute, output, error);

    if (viewExitCode != 0 ||
        undoExitCode != 0 ||
        File.Exists(destination) ||
        !output.ToString().Contains($"Transaction: {transaction.Id:D}", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Notification action smoke failed.");
    }

    Console.WriteLine("Safe File Undo notification action smoke passed.");
    return;
}

if (args is ["--self-test-toast"])
{
    using var output = new StringWriter();
    using var error = new StringWriter();
    int exitCode = RunWindowsToastSmoke(output, error);
    string text = output.ToString();

    if (exitCode != 0 ||
        !text.Contains("Safe File Undo Windows toast submitted.", StringComparison.Ordinal) ||
        !text.Contains(WindowsToastNotificationService.AppUserModelId, StringComparison.Ordinal))
    {
        throw new InvalidOperationException($"Windows toast smoke failed. {error}");
    }

    Console.WriteLine("Safe File Undo Windows toast smoke passed.");
    Console.Write(text);
    return;
}

if (args is ["--self-test-application-restart"])
{
    using var output = new StringWriter();
    using var error = new StringWriter();
    int registerExitCode = RunApplicationRestartRegistration(output, error);
    int unregisterExitCode = RunApplicationRestartUnregistration(output, error);

    if (registerExitCode != 0 ||
        unregisterExitCode != 0 ||
        !output.ToString().Contains("Safe File Undo application restart registration updated.", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Application restart registration smoke failed.");
    }

    Console.WriteLine("Safe File Undo application restart registration smoke passed.");
    return;
}

if (args is ["--self-test-application-recovery"])
{
    using var output = new StringWriter();
    using var error = new StringWriter();
    int registerExitCode = RunApplicationRecoveryRegistration(output, error);
    int unregisterExitCode = RunApplicationRecoveryUnregistration(output, error);

    if (registerExitCode != 0 ||
        unregisterExitCode != 0 ||
        !output.ToString().Contains("Safe File Undo application recovery callback registration updated.", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Application recovery callback registration smoke failed.");
    }

    Console.WriteLine("Safe File Undo application recovery callback registration smoke passed.");
    return;
}

if (args is ["--self-test-integration-repair"])
{
    if (!OperatingSystem.IsWindows())
    {
        Console.WriteLine("Safe File Undo integration repair smoke skipped on non-Windows platform.");
        return;
    }

    string root = Path.Combine(Path.GetTempPath(), "SafeOps.IntegrationRepairSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string exe = Path.Combine(root, "Safe File Undo.exe");
    string desktopExe = Path.Combine(root, "Safe File Undo.Desktop.exe");
    string shellDll = Path.Combine(root, "Safe File Undo.ShellExt.dll");
    File.WriteAllText(exe, "safeops");
    File.WriteAllText(desktopExe, "desktop");
    File.WriteAllText(shellDll, "shell");
    string classesRoot = $@"Software\Classes\SafeOpsIntegrationRepairSmoke-{Guid.NewGuid():N}";
    string startupRoot = $@"Software\SafeOpsIntegrationRepairSmoke-{Guid.NewGuid():N}\Run";

    try
    {
        WindowsIntegrationRepair.Repair(exe, classesRoot, startupRoot);
        AssertRegistryKeyMissing(classesRoot + $@"\CLSID\{WindowsIntegrationRepair.ShellClsid}");
        AssertRegistryKeyMissing(classesRoot + $@"\*\shell\Safe File Undo");
        AssertRegistryKeyMissing(classesRoot + $@"\Directory\shell\Safe File Undo");
        AssertRegistryKeyMissing(classesRoot + @"\Directory\shellex\CopyHookHandlers\Safe File Undo");
        AssertRegistryKeyMissing(classesRoot + @"\*\shellex\CopyHookHandlers\Safe File Undo");
        AssertRegistryKeyMissing(classesRoot + @"\AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo");
        AssertRegistryValue(classesRoot + @"\safefileundo\shell\open\command", "", $"\"{exe}\" --ui --handle-notification \"%1\"");
        AssertRegistryValue(startupRoot, "Safe File Undo", $"\"{desktopExe}\" --tray-ui");
        File.Delete(desktopExe);
        bool blockedConsoleStartupRepair = false;
        try
        {
            WindowsIntegrationRepair.Repair(exe, classesRoot, startupRoot);
        }
        catch (FileNotFoundException ex) when (string.Equals(ex.FileName, desktopExe, StringComparison.OrdinalIgnoreCase))
        {
            blockedConsoleStartupRepair = true;
        }

        if (!blockedConsoleStartupRepair)
        {
            throw new InvalidOperationException("Integration repair allowed console broker startup registration.");
        }
    }
    finally
    {
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(classesRoot, throwOnMissingSubKey: false);
        string startupParent = startupRoot[..startupRoot.LastIndexOf('\\')];
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(startupParent, throwOnMissingSubKey: false);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    Console.WriteLine("Safe File Undo integration repair smoke passed.");
    return;
}

if (args is ["--self-test-upgrade-guard"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.UpgradeGuardSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    if (RunUpgradeGuard(root, TextWriter.Null, TextWriter.Null) != 0)
    {
        throw new InvalidOperationException("Upgrade guard blocked an empty data root.");
    }

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    DateTimeOffset now = DateTimeOffset.UtcNow;
    transactions.Upsert(new TransactionRecord(
        Guid.NewGuid(),
        now,
        now,
        OperationType.Copy,
        TransactionStatus.Executing,
        UndoStatus.Available,
        """{"text":"Upgrade guard active transaction"}"""));

    if (RunUpgradeGuard(root, TextWriter.Null, TextWriter.Null) == 0)
    {
        throw new InvalidOperationException("Upgrade guard allowed an active transaction.");
    }

    Console.WriteLine("Safe File Undo upgrade guard smoke passed.");
    return;
}

if (args is ["--self-test-operation-recovery"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.OperationRecoverySmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string executionSource = Path.Combine(root, "execution-source.txt");
    string executionDestination = Path.Combine(root, "execution-destination.txt");
    File.WriteAllText(executionSource, "execution recovery");
    (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items) = CreateRepositories(root);

    Guid executionTransactionId = Guid.NewGuid();
    DateTimeOffset now = DateTimeOffset.UtcNow;
    transactions.Upsert(new TransactionRecord(
        executionTransactionId,
        now,
        now,
        OperationType.Move,
        TransactionStatus.Executing,
        UndoStatus.UnavailableUnsupported,
        """{"text":"Move execution recovery"}"""));
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), executionTransactionId, 1, "Move", "Started", executionSource, executionDestination, null));
    File.Move(executionSource, executionDestination);

    using var executionOutput = new StringWriter();
    int executionExit = RunStatusMode(root, executionOutput);
    TransactionRecord executionRecovered = transactions.Get(executionTransactionId)
        ?? throw new InvalidOperationException("Operation recovery smoke lost execution transaction.");
    if (executionExit != 0 ||
        executionRecovered.Status != TransactionStatus.Completed ||
        executionRecovered.UndoStatus != UndoStatus.Available ||
        executionOutput.ToString().Contains("need recovery review", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Operation recovery smoke did not recover moved execution state.");
    }

    string undoSource = Path.Combine(root, "undo-source.txt");
    string undoDestination = Path.Combine(root, "undo-destination.txt");
    File.WriteAllText(undoSource, "undo recovery");
    TransactionRecord moved = RunSafeMove(root, undoSource, undoDestination);
    TransactionRecord undoPlanning = TransactionStateMachine.Transition(moved, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
    transactions.Upsert(undoPlanning);
    TransactionRecord undoing = TransactionStateMachine.Transition(undoPlanning, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
    transactions.Upsert(undoing);
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), moved.Id, 2, "UndoMove", "Started", undoDestination, undoSource, null));
    File.Move(undoDestination, undoSource);

    using var undoOutput = new StringWriter();
    int undoExit = RunStatusMode(root, undoOutput);
    TransactionRecord undoRecovered = transactions.Get(moved.Id)
        ?? throw new InvalidOperationException("Operation recovery smoke lost undo transaction.");
    if (undoExit != 0 ||
        undoRecovered.Status != TransactionStatus.Undone ||
        undoRecovered.UndoStatus != UndoStatus.Undone ||
        undoOutput.ToString().Contains("need recovery review", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Operation recovery smoke did not recover moved undo state.");
    }

    string deleteSource = Path.Combine(root, "delete-source.txt");
    File.WriteAllText(deleteSource, "delete recovery");
    var deleteService = new SafeDeleteService(new PayloadStoreManager(GetPayloadRoot(root)));
    SafeDeletePlan deletePlan = deleteService.Preflight(deleteSource);
    transactions.Upsert(new TransactionRecord(
        deletePlan.TransactionId,
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        OperationType.Delete,
        TransactionStatus.Executing,
        UndoStatus.UnavailableUnsupported,
        """{"text":"Delete execution recovery"}"""));
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), deletePlan.TransactionId, 1, "MoveToPayload", "Started", deleteSource, null, deletePlan.PayloadPath));
    File.Move(deleteSource, deletePlan.PayloadPath);

    using var deleteOutput = new StringWriter();
    int deleteExit = RunStatusMode(root, deleteOutput);
    TransactionRecord deleteRecovered = transactions.Get(deletePlan.TransactionId)
        ?? throw new InvalidOperationException("Operation recovery smoke lost delete transaction.");
    PayloadRecord deletePayload = payloads.ListByTransaction(deletePlan.TransactionId).SingleOrDefault()
        ?? throw new InvalidOperationException("Operation recovery smoke did not create delete payload metadata.");
    if (deleteExit != 0 ||
        deleteRecovered.Status != TransactionStatus.Completed ||
        deleteRecovered.UndoStatus != UndoStatus.Available ||
        deletePayload.Status != "Active" ||
        deleteOutput.ToString().Contains("need recovery review", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Operation recovery smoke did not recover delete execution state.");
    }

    TransactionRecord deleteUndone = RunUndo(root, deletePlan.TransactionId);
    if (deleteUndone.Status != TransactionStatus.Undone ||
        !File.Exists(deleteSource) ||
        File.ReadAllText(deleteSource) != "delete recovery")
    {
        throw new InvalidOperationException("Operation recovery smoke could not undo recovered delete state.");
    }

    string recoveryCopySource = Path.Combine(root, "copy-source.txt");
    string recoveryCopyDestination = Path.Combine(root, "copy-destination.txt");
    File.WriteAllText(recoveryCopySource, "copy recovery");
    var copyService = new SafeCopyService(new PayloadStoreManager(GetPayloadRoot(root)));
    SafeCopyPlan copyPlan = copyService.Preflight(recoveryCopySource, recoveryCopyDestination);
    transactions.Upsert(new TransactionRecord(
        copyPlan.TransactionId,
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        OperationType.Copy,
        TransactionStatus.Executing,
        UndoStatus.UnavailableUnsupported,
        """{"text":"Copy execution recovery"}"""));
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), copyPlan.TransactionId, 1, "Copy", "Started", recoveryCopySource, recoveryCopyDestination, null));
    File.Copy(recoveryCopySource, recoveryCopyDestination);

    using var copyOutput = new StringWriter();
    int copyExit = RunStatusMode(root, copyOutput);
    TransactionRecord copyRecovered = transactions.Get(copyPlan.TransactionId)
        ?? throw new InvalidOperationException("Operation recovery smoke lost copy transaction.");
    if (copyExit != 0 ||
        copyRecovered.Status != TransactionStatus.Completed ||
        copyRecovered.UndoStatus != UndoStatus.Available ||
        copyOutput.ToString().Contains("need recovery review", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Operation recovery smoke did not recover copy execution state.");
    }

    TransactionRecord copyUndone = RunUndo(root, copyPlan.TransactionId);
    if (copyUndone.Status != TransactionStatus.Undone ||
        !File.Exists(recoveryCopySource) ||
        File.Exists(recoveryCopyDestination))
    {
        throw new InvalidOperationException("Operation recovery smoke could not undo recovered copy state.");
    }

    string recoveryReplacement = Path.Combine(root, "replacement.txt");
    string recoveryReplaceDestination = Path.Combine(root, "replace-destination.txt");
    File.WriteAllText(recoveryReplacement, "replace recovery new");
    File.WriteAllText(recoveryReplaceDestination, "replace recovery original");
    var replaceService = new SafeReplaceService(new PayloadStoreManager(GetPayloadRoot(root)));
    SafeCopyPlan replacePlan = replaceService.Preflight(recoveryReplacement, recoveryReplaceDestination);
    transactions.Upsert(new TransactionRecord(
        replacePlan.TransactionId,
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        OperationType.Replace,
        TransactionStatus.Executing,
        UndoStatus.UnavailableUnsupported,
        """{"text":"Replace execution recovery"}"""));
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), replacePlan.TransactionId, 1, "PreserveDestination", "Started", recoveryReplaceDestination, null, replacePlan.PreservedDestinationPayloadPath));
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), replacePlan.TransactionId, 2, "Replace", "Started", recoveryReplacement, recoveryReplaceDestination, null));
    File.Move(recoveryReplaceDestination, replacePlan.PreservedDestinationPayloadPath!);
    File.Copy(recoveryReplacement, recoveryReplaceDestination);

    using var replaceOutput = new StringWriter();
    int replaceExit = RunStatusMode(root, replaceOutput);
    TransactionRecord replaceRecovered = transactions.Get(replacePlan.TransactionId)
        ?? throw new InvalidOperationException("Operation recovery smoke lost replace transaction.");
    if (replaceExit != 0 ||
        replaceRecovered.Status != TransactionStatus.Completed ||
        replaceRecovered.UndoStatus != UndoStatus.Available ||
        replaceOutput.ToString().Contains("need recovery review", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Operation recovery smoke did not recover replace execution state.");
    }

    TransactionRecord replaceUndone = RunUndo(root, replacePlan.TransactionId);
    if (replaceUndone.Status != TransactionStatus.Undone ||
        File.ReadAllText(recoveryReplaceDestination) != "replace recovery original")
    {
        throw new InvalidOperationException("Operation recovery smoke could not undo recovered replace state.");
    }

    string recoveryMergeSource = Path.Combine(root, "merge-source");
    string recoveryMergeDestination = Path.Combine(root, "merge-destination");
    Directory.CreateDirectory(recoveryMergeSource);
    Directory.CreateDirectory(recoveryMergeDestination);
    File.WriteAllText(Path.Combine(recoveryMergeSource, "created.txt"), "merge recovery created");
    File.WriteAllText(Path.Combine(recoveryMergeSource, "overwrite.txt"), "merge recovery new");
    File.WriteAllText(Path.Combine(recoveryMergeDestination, "overwrite.txt"), "merge recovery original");
    Guid mergeTransactionId = Guid.NewGuid();
    string mergePayload = Path.Combine(GetPayloadRoot(root), "merge-overwrite.payload");
    Directory.CreateDirectory(Path.GetDirectoryName(mergePayload)!);
    transactions.Upsert(new TransactionRecord(
        mergeTransactionId,
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        OperationType.FolderMerge,
        TransactionStatus.Executing,
        UndoStatus.UnavailableUnsupported,
        """{"text":"Folder merge execution recovery"}"""));
    items.Add(new TransactionItemRecord(
        Guid.NewGuid(),
        mergeTransactionId,
        "FolderMergeRoot",
        recoveryMergeSource,
        recoveryMergeDestination,
        recoveryMergeSource,
        recoveryMergeDestination,
        null,
        true,
        true,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        "Completed",
        null));
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), mergeTransactionId, 1, "FolderMerge:CopyFile", "Pending", Path.Combine(recoveryMergeSource, "created.txt"), Path.Combine(recoveryMergeDestination, "created.txt"), null));
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), mergeTransactionId, 2, "FolderMerge:OverwriteFile", "Pending", Path.Combine(recoveryMergeSource, "overwrite.txt"), Path.Combine(recoveryMergeDestination, "overwrite.txt"), mergePayload));

    using var mergeOutput = new StringWriter();
    int mergeExit = RunStatusMode(root, mergeOutput);
    TransactionRecord mergeRecovered = transactions.Get(mergeTransactionId)
        ?? throw new InvalidOperationException("Operation recovery smoke lost folder-merge transaction.");
    if (mergeExit != 0 ||
        mergeRecovered.Status != TransactionStatus.Completed ||
        mergeRecovered.UndoStatus != UndoStatus.Available ||
        mergeOutput.ToString().Contains("need recovery review", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Operation recovery smoke did not recover folder-merge execution state.");
    }

    TransactionRecord mergeUndone = RunUndo(root, mergeTransactionId);
    if (mergeUndone.Status != TransactionStatus.Undone ||
        File.Exists(Path.Combine(recoveryMergeDestination, "created.txt")) ||
        File.ReadAllText(Path.Combine(recoveryMergeDestination, "overwrite.txt")) != "merge recovery original")
    {
        throw new InvalidOperationException("Operation recovery smoke could not undo recovered folder-merge state.");
    }

    string mergeUndoRecoverySource = Path.Combine(root, "merge-undo-source");
    string mergeUndoRecoveryDestination = Path.Combine(root, "merge-undo-destination");
    Directory.CreateDirectory(mergeUndoRecoverySource);
    Directory.CreateDirectory(mergeUndoRecoveryDestination);
    File.WriteAllText(Path.Combine(mergeUndoRecoverySource, "created.txt"), "merge undo recovery created");
    File.WriteAllText(Path.Combine(mergeUndoRecoverySource, "overwrite.txt"), "merge undo recovery new");
    File.WriteAllText(Path.Combine(mergeUndoRecoveryDestination, "overwrite.txt"), "merge undo recovery original");
    TransactionRecord mergeUndoRecovery = RunSafeFolderMerge(root, mergeUndoRecoverySource, mergeUndoRecoveryDestination);
    TransactionRecord mergeUndoPlanning = TransactionStateMachine.Transition(mergeUndoRecovery, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
    transactions.Upsert(mergeUndoPlanning);
    TransactionRecord mergeUndoing = TransactionStateMachine.Transition(mergeUndoPlanning, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
    transactions.Upsert(mergeUndoing);
    int mergeUndoStepOrder = steps.List(mergeUndoRecovery.Id).Count + 1;
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), mergeUndoRecovery.Id, mergeUndoStepOrder++, "UndoFolderMerge", "Started", mergeUndoRecoveryDestination, mergeUndoRecoverySource, null));
    foreach (TransactionItemRecord item in items.List(mergeUndoRecovery.Id)
                 .Where(item => item.ItemKind.StartsWith("FolderMerge:", StringComparison.Ordinal))
                 .Reverse())
    {
        steps.Add(new TransactionStepRecord(
            Guid.NewGuid(),
            mergeUndoRecovery.Id,
            mergeUndoStepOrder++,
            $"Undo{item.ItemKind}",
            "Pending",
            item.CurrentPath,
            item.OriginalPath,
            item.PayloadPath));
    }

    using var mergeUndoOutput = new StringWriter();
    int mergeUndoExit = RunStatusMode(root, mergeUndoOutput);
    TransactionRecord mergeUndoRecovered = transactions.Get(mergeUndoRecovery.Id)
        ?? throw new InvalidOperationException("Operation recovery smoke lost folder-merge undo transaction.");
    if (mergeUndoExit != 0 ||
        mergeUndoRecovered.Status != TransactionStatus.Undone ||
        mergeUndoRecovered.UndoStatus != UndoStatus.Undone ||
        File.Exists(Path.Combine(mergeUndoRecoveryDestination, "created.txt")) ||
        File.ReadAllText(Path.Combine(mergeUndoRecoveryDestination, "overwrite.txt")) != "merge undo recovery original" ||
        mergeUndoOutput.ToString().Contains("need recovery review", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Operation recovery smoke did not recover folder-merge undo state.");
    }

    Console.WriteLine("Safe File Undo operation recovery smoke passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-cli-operations"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.CliSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string dataRoot = Path.Combine(root, "data");
    Directory.CreateDirectory(dataRoot);

    string smokeDeletePath = Path.Combine(dataRoot, "delete.txt");
    File.WriteAllText(smokeDeletePath, "delete bytes");
    AssertCliTransaction(RunSafeDelete(root, smokeDeletePath), OperationType.Delete);

    string smokeMoveSource = Path.Combine(dataRoot, "move.txt");
    string smokeMoveDestination = Path.Combine(dataRoot, "moved.txt");
    File.WriteAllText(smokeMoveSource, "move bytes");
    AssertCliTransaction(RunSafeMove(root, smokeMoveSource, smokeMoveDestination), OperationType.Move);

    string smokeCopySource = Path.Combine(dataRoot, "copy-source.txt");
    string smokeCopyDestination = Path.Combine(dataRoot, "copy-destination.txt");
    File.WriteAllText(smokeCopySource, "copy bytes");
    AssertCliTransaction(RunSafeCopy(root, smokeCopySource, smokeCopyDestination), OperationType.Copy);

    string replacement = Path.Combine(dataRoot, "replacement.txt");
    string smokeReplaceDestination = Path.Combine(dataRoot, "replace-destination.txt");
    File.WriteAllText(replacement, "replacement bytes");
    File.WriteAllText(smokeReplaceDestination, "original bytes");
    AssertCliTransaction(RunSafeReplace(root, replacement, smokeReplaceDestination), OperationType.Replace);

    string smokeRenameSource = Path.Combine(dataRoot, "rename-source.txt");
    File.WriteAllText(smokeRenameSource, "rename bytes");
    AssertCliTransaction(RunSafeRename(root, smokeRenameSource, "renamed.txt"), OperationType.Rename);

    string smokeMergeSource = Path.Combine(dataRoot, "merge-source");
    string smokeMergeDestination = Path.Combine(dataRoot, "merge-destination");
    Directory.CreateDirectory(smokeMergeSource);
    Directory.CreateDirectory(smokeMergeDestination);
    File.WriteAllText(Path.Combine(smokeMergeSource, "new.txt"), "merge bytes");
    AssertCliTransaction(RunSafeFolderMerge(root, smokeMergeSource, smokeMergeDestination), OperationType.FolderMerge);

    var transactions = new SqliteTransactionRepository(new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName)));
    if (transactions.ListRecent(10).Count != 6)
    {
        throw new InvalidOperationException("CLI operation smoke did not persist all expected transactions.");
    }

    Console.WriteLine("Safe File Undo CLI operation smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-cli-failure"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.CliFailureSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    using var output = new StringWriter();
    using var error = new StringWriter();
    int exitCode = RunCliOperation(() => RunSafeDelete(root, Path.Combine(root, "missing.txt")), output, error);
    if (exitCode == 0 ||
        !error.ToString().Contains("Safe File Undo operation failed:", StringComparison.Ordinal) ||
        output.ToString().Length != 0)
    {
        throw new InvalidOperationException("CLI failure smoke did not return a clean operation error.");
    }

    Console.WriteLine("Safe File Undo CLI failure smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-preview"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.PreviewSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);

    string previewSmokeDeletePath = Path.Combine(root, "delete.txt");
    File.WriteAllText(previewSmokeDeletePath, "delete");
    AssertPreview(
        "Delete",
        writer => WriteDeletePreview(root, previewSmokeDeletePath, writer),
        "Preview: Delete",
        "ExactUndo: Available",
        $"Source: {previewSmokeDeletePath}",
        "Payload:",
        "Bytes:");

    string previewSmokeMoveSource = Path.Combine(root, "move.txt");
    string previewSmokeMoveDestination = Path.Combine(root, "moved.txt");
    File.WriteAllText(previewSmokeMoveSource, "move");
    AssertPreview(
        "Move",
        writer => WriteMovePreview(previewSmokeMoveSource, previewSmokeMoveDestination, writer),
        "Preview: Move",
        "ExactUndo: Available",
        $"Source: {previewSmokeMoveSource}",
        $"Destination: {previewSmokeMoveDestination}");

    string previewSmokeCopySource = Path.Combine(root, "copy-source.txt");
    string previewSmokeCopyDestination = Path.Combine(root, "copy-destination.txt");
    File.WriteAllText(previewSmokeCopySource, "copy");
    File.WriteAllText(previewSmokeCopyDestination, "existing");
    AssertPreview(
        "Copy",
        writer => WriteCopyPreview(root, previewSmokeCopySource, previewSmokeCopyDestination, writer),
        "Preview: Copy",
        "ExactUndo: Available",
        $"Source: {previewSmokeCopySource}",
        $"Destination: {previewSmokeCopyDestination}",
        "DestinationExistedBefore: True",
        "Payload:");

    string replacement = Path.Combine(root, "replacement.txt");
    string previewSmokeReplaceDestination = Path.Combine(root, "replace-destination.txt");
    File.WriteAllText(replacement, "replacement");
    File.WriteAllText(previewSmokeReplaceDestination, "destination");
    AssertPreview(
        "Replace",
        writer => WriteReplacePreview(root, replacement, previewSmokeReplaceDestination, writer),
        "Preview: Replace",
        "ExactUndo: Available",
        $"Source: {replacement}",
        $"Destination: {previewSmokeReplaceDestination}",
        "DestinationExistedBefore: True");

    string previewSmokeRenameSource = Path.Combine(root, "rename.txt");
    string renamedPath = Path.Combine(root, "renamed.txt");
    File.WriteAllText(previewSmokeRenameSource, "rename");
    AssertPreview(
        "Rename",
        writer => WriteRenamePreview(previewSmokeRenameSource, "renamed.txt", writer),
        "Preview: Rename",
        "ExactUndo: Available",
        $"Source: {previewSmokeRenameSource}",
        $"Destination: {renamedPath}");

    string previewSmokeMergeSource = Path.Combine(root, "merge-source");
    string previewSmokeMergeDestination = Path.Combine(root, "merge-destination");
    Directory.CreateDirectory(previewSmokeMergeSource);
    Directory.CreateDirectory(previewSmokeMergeDestination);
    File.WriteAllText(Path.Combine(previewSmokeMergeSource, "copied.txt"), "copy");
    File.WriteAllText(Path.Combine(previewSmokeMergeSource, "blocked.txt"), "blocked");
    Directory.CreateDirectory(Path.Combine(previewSmokeMergeDestination, "blocked.txt"));
    AssertPreview(
        "FolderMerge",
        writer => WriteFolderMergePreview(previewSmokeMergeSource, previewSmokeMergeDestination, writer),
        "Preview: FolderMerge",
        "ExactUndo: NonReversible",
        "Action: CopyFile",
        "Action: Unsupported",
        "Reason: Destination path is a directory.");

    string previewSmokeExportPath = Path.Combine(root, "merge-preview.txt");
    using var exportOutput = new StringWriter();
    int exportExit = RunPreviewOperation(
        "FolderMerge",
        writer => WriteFolderMergePreview(previewSmokeMergeSource, previewSmokeMergeDestination, writer),
        exportOutput,
        previewSmokeExportPath);
    string exportedText = File.Exists(previewSmokeExportPath) ? File.ReadAllText(previewSmokeExportPath) : "";
    if (exportExit != 0 ||
        exportedText.IndexOf("Preview: FolderMerge", StringComparison.Ordinal) < 0 ||
        exportedText.IndexOf("Action: Unsupported", StringComparison.Ordinal) < 0 ||
        exportOutput.ToString().IndexOf($"PreviewExport: {previewSmokeExportPath}", StringComparison.Ordinal) < 0)
    {
        throw new InvalidOperationException("Preview smoke did not export the operation plan.");
    }

    using var unavailableOutput = new StringWriter();
    int unavailableExit = RunPreviewOperation("Delete", writer => WriteDeletePreview(root, Path.Combine(root, "missing.txt"), writer), unavailableOutput);
    string unavailableText = unavailableOutput.ToString();
    if (unavailableExit == 0 ||
        unavailableText.IndexOf("ExactUndo: Unavailable", StringComparison.Ordinal) < 0 ||
        unavailableText.IndexOf("Reason:", StringComparison.Ordinal) < 0)
    {
        throw new InvalidOperationException("Preview smoke did not report an unavailable operation.");
    }

    Console.WriteLine("Safe File Undo preview smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-cli-undo-delete"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.CliUndoDeleteSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string source = Path.Combine(root, "delete-me.txt");
    File.WriteAllText(source, "persistent undo bytes");

    TransactionRecord completed = RunSafeDelete(root, source);
    if (File.Exists(source))
    {
        throw new InvalidOperationException("CLI undo smoke delete did not move the source file.");
    }

    TransactionRecord undone = RunUndo(root, completed.Id);
    IReadOnlyList<TransactionStepRecord> undoSteps = new SqliteTransactionStepRepository(new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName)))
        .List(completed.Id);
    if (undone.Status != TransactionStatus.Undone ||
        undone.UndoStatus != UndoStatus.Undone ||
        File.ReadAllText(source) != "persistent undo bytes" ||
        !undoSteps.Any(step => step.StepType == "UndoDelete" && step.Status == "Completed"))
    {
        throw new InvalidOperationException("CLI undo smoke did not restore the deleted file.");
    }

    Console.WriteLine("Safe File Undo CLI delete undo smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-cli-undo-move-rename"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.CliUndoMoveRenameSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);

    string undoMoveSource = Path.Combine(root, "move.txt");
    string undoMoveDestination = Path.Combine(root, "moved.txt");
    File.WriteAllText(undoMoveSource, "persistent move bytes");
    TransactionRecord moved = RunSafeMove(root, undoMoveSource, undoMoveDestination);
    TransactionRecord moveUndone = RunUndo(root, moved.Id);
    if (moveUndone.Status != TransactionStatus.Undone ||
        File.ReadAllText(undoMoveSource) != "persistent move bytes" ||
        File.Exists(undoMoveDestination))
    {
        throw new InvalidOperationException("CLI move undo smoke did not restore the moved file.");
    }

    string undoRenameSource = Path.Combine(root, "rename.txt");
    string undoRenameDestination = Path.Combine(root, "renamed.txt");
    File.WriteAllText(undoRenameSource, "persistent rename bytes");
    TransactionRecord renamed = RunSafeRename(root, undoRenameSource, "renamed.txt");
    TransactionRecord renameUndone = RunUndo(root, renamed.Id);
    if (renameUndone.Status != TransactionStatus.Undone ||
        File.ReadAllText(undoRenameSource) != "persistent rename bytes" ||
        File.Exists(undoRenameDestination))
    {
        throw new InvalidOperationException("CLI rename undo smoke did not restore the original name.");
    }

    Console.WriteLine("Safe File Undo CLI move/rename undo smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-cli-undo-copy-replace"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.CliUndoCopyReplaceSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);

    string undoCopySource = Path.Combine(root, "copy-source.txt");
    string undoCopyDestination = Path.Combine(root, "copy-destination.txt");
    File.WriteAllText(undoCopySource, "persistent copy bytes");
    TransactionRecord copied = RunSafeCopy(root, undoCopySource, undoCopyDestination);
    TransactionRecord copyUndone = RunUndo(root, copied.Id);
    if (copyUndone.Status != TransactionStatus.Undone ||
        File.ReadAllText(undoCopySource) != "persistent copy bytes" ||
        File.Exists(undoCopyDestination))
    {
        throw new InvalidOperationException("CLI copy undo smoke did not remove the copied file.");
    }

    string overwriteSource = Path.Combine(root, "overwrite-source.txt");
    string overwriteDestination = Path.Combine(root, "overwrite-destination.txt");
    File.WriteAllText(overwriteSource, "new overwrite bytes");
    File.WriteAllText(overwriteDestination, "original overwrite bytes");
    TransactionRecord overwritten = RunSafeCopy(root, overwriteSource, overwriteDestination);
    TransactionRecord overwriteUndone = RunUndo(root, overwritten.Id);
    if (overwriteUndone.Status != TransactionStatus.Undone ||
        File.ReadAllText(overwriteDestination) != "original overwrite bytes" ||
        File.ReadAllText(overwriteSource) != "new overwrite bytes")
    {
        throw new InvalidOperationException("CLI overwrite copy undo smoke did not restore the original destination.");
    }

    string replacement = Path.Combine(root, "replacement.txt");
    string undoReplaceDestination = Path.Combine(root, "replace-destination.txt");
    File.WriteAllText(replacement, "replacement bytes");
    File.WriteAllText(undoReplaceDestination, "original replace bytes");
    TransactionRecord replaced = RunSafeReplace(root, replacement, undoReplaceDestination);
    TransactionRecord replaceUndone = RunUndo(root, replaced.Id);
    if (replaceUndone.Status != TransactionStatus.Undone ||
        File.ReadAllText(undoReplaceDestination) != "original replace bytes" ||
        File.ReadAllText(replacement) != "replacement bytes")
    {
        throw new InvalidOperationException("CLI replace undo smoke did not restore the original destination.");
    }

    Console.WriteLine("Safe File Undo CLI copy/replace undo smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-cli-undo-folder-merge"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.CliUndoFolderMergeSmoke", Guid.NewGuid().ToString("N"));
    string source = Path.Combine(root, "source");
    string destination = Path.Combine(root, "destination");
    Directory.CreateDirectory(Path.Combine(source, "nested"));
    Directory.CreateDirectory(destination);
    File.WriteAllText(Path.Combine(source, "nested", "new.txt"), "persistent merge new");
    File.WriteAllText(Path.Combine(source, "overwrite.txt"), "persistent merge overwrite");
    File.WriteAllText(Path.Combine(destination, "overwrite.txt"), "persistent merge original");
    File.WriteAllText(Path.Combine(source, "same.txt"), "same");
    File.WriteAllText(Path.Combine(destination, "same.txt"), "same");

    TransactionRecord merged = RunSafeFolderMerge(root, source, destination);
    TransactionRecord undone = RunUndo(root, merged.Id);
    if (undone.Status != TransactionStatus.Undone ||
        File.Exists(Path.Combine(destination, "nested", "new.txt")) ||
        Directory.Exists(Path.Combine(destination, "nested")) ||
        File.ReadAllText(Path.Combine(destination, "overwrite.txt")) != "persistent merge original" ||
        File.ReadAllText(Path.Combine(destination, "same.txt")) != "same")
    {
        throw new InvalidOperationException("CLI folder merge undo smoke did not restore the destination state.");
    }

    Console.WriteLine("Safe File Undo CLI folder merge undo smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-retention-sweep"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.RetentionSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    (SqliteTransactionRepository transactions, _, SqlitePayloadRepository payloads, _) = CreateRepositories(root);
    DateTimeOffset now = DateTimeOffset.UtcNow;
    Guid transactionId = Guid.NewGuid();
    transactions.Upsert(new TransactionRecord(
        transactionId,
        now.AddDays(-40),
        now.AddDays(-40),
        OperationType.Delete,
        TransactionStatus.Completed,
        UndoStatus.Available,
        """{"text":"Expired delete"}"""));
    Guid payloadId = Guid.NewGuid();
    string expiredPayloadPath = Path.Combine(root, "expired-payload");
    File.WriteAllText(expiredPayloadPath, "expired");
    payloads.Upsert(new PayloadRecord(
        payloadId,
        transactionId,
        expiredPayloadPath,
        10,
        now.AddDays(-40),
        now.AddDays(-1),
        false,
        "Active"));

    int expired = RunRetentionSweep(root, now);
    TransactionRecord transaction = transactions.Get(transactionId)
        ?? throw new InvalidOperationException("Retention smoke transaction was not persisted.");
    if (expired != 1 ||
        payloads.Get(payloadId)?.Status != "Purged" ||
        File.Exists(expiredPayloadPath) ||
        transaction.Status != TransactionStatus.Expired ||
        transaction.UndoStatus != UndoStatus.Expired)
    {
        throw new InvalidOperationException("Retention smoke did not expire and purge payload state.");
    }

    Console.WriteLine("Safe File Undo retention sweep smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-history"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.HistorySmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    DateTimeOffset now = DateTimeOffset.UtcNow;
    var available = new TransactionRecord(Guid.NewGuid(), now, now, OperationType.Move, TransactionStatus.Completed, UndoStatus.Available, """{"text":"Move available"}""");
    var expired = new TransactionRecord(Guid.NewGuid(), now.AddSeconds(1), now.AddSeconds(1), OperationType.Delete, TransactionStatus.Expired, UndoStatus.Expired, """{"text":"Delete expired"}""");
    var nonReversible = new TransactionRecord(Guid.NewGuid(), now.AddSeconds(2), now.AddSeconds(2), OperationType.FolderMerge, TransactionStatus.NonReversible, UndoStatus.NonReversible, """{"text":"Folder merge blocked"}""");
    var failed = new TransactionRecord(Guid.NewGuid(), now.AddSeconds(3), now.AddSeconds(3), OperationType.Replace, TransactionStatus.Failed, UndoStatus.Available, """{"text":"Replace failed"}""");
    transactions.Upsert(available);
    transactions.Upsert(expired);
    transactions.Upsert(nonReversible);
    transactions.Upsert(failed);
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), failed.Id, 1, "Replace", "Failed", "from", "to", null));
    payloads.Upsert(new PayloadRecord(Guid.NewGuid(), available.Id, Path.Combine(root, "payload"), 10, now, now.AddDays(30), false, "Active"));

    using var historyWriter = new StringWriter();
    WriteHistory(transactions, historyWriter, 10);
    string history = historyWriter.ToString();
    foreach (string expected in new[] { "Available", "Expired", "NonReversible", "Failed" })
    {
        if (!history.Contains(expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"History output did not include {expected}.");
        }
    }

    using var detailWriter = new StringWriter();
    if (!WriteTransactionDetail(transactions, steps, payloads, failed.Id, detailWriter) ||
        !detailWriter.ToString().Contains("Step 1: Replace [Failed]", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Transaction detail output did not include failed step state.");
    }

    Console.WriteLine("Safe File Undo history smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-file-ops"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.Smoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string payloadRoot = Path.Combine(root, "payload-root");

    File.WriteAllText(Path.Combine(root, "delete.txt"), "delete bytes");
    var deleteService = new SafeDeleteService(new PayloadStoreManager(payloadRoot));
    SafeDeletePlan deletePlan = deleteService.Preflight(Path.Combine(root, "delete.txt"));
    deleteService.Execute(deletePlan);
    deleteService.Undo(deletePlan);

    File.WriteAllText(Path.Combine(root, "move.txt"), "move bytes");
    var moveService = new SafeMoveService();
    SafeMovePlan movePlan = moveService.Execute(moveService.Preflight(Path.Combine(root, "move.txt"), Path.Combine(root, "moved.txt")));
    moveService.Undo(movePlan);

    File.WriteAllText(Path.Combine(root, "rename.txt"), "rename bytes");
    var renameService = new SafeRenameService();
    SafeMovePlan renamePlan = renameService.Execute(renameService.Preflight(Path.Combine(root, "rename.txt"), "renamed.txt"));
    renameService.Undo(renamePlan);

    File.WriteAllText(Path.Combine(root, "copy-source.txt"), "copy bytes");
    var copyService = new SafeCopyService(new PayloadStoreManager(payloadRoot));
    SafeCopyPlan copyPlan = copyService.Execute(copyService.Preflight(Path.Combine(root, "copy-source.txt"), Path.Combine(root, "copy-destination.txt")));
    copyService.Undo(copyPlan);

    File.WriteAllText(Path.Combine(root, "replacement.txt"), "replacement bytes");
    File.WriteAllText(Path.Combine(root, "replace-destination.txt"), "original bytes");
    var replaceService = new SafeReplaceService(new PayloadStoreManager(payloadRoot));
    SafeCopyPlan replacePlan = replaceService.Execute(replaceService.Preflight(Path.Combine(root, "replacement.txt"), Path.Combine(root, "replace-destination.txt")));
    replaceService.Undo(replacePlan);

    Console.WriteLine("Safe File Undo file operation smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-delete"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string source = Path.Combine(root, "journaled.txt");
    File.WriteAllText(source, "journaled bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    var runner = new SafeDeleteOperationRunner(
        new SafeDeleteService(new PayloadStoreManager(Path.Combine(root, "Payloads"))),
        transactions,
        steps,
        payloads);

    SafeDeleteOperationResult result = runner.Run(source);
    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (steps.List(transaction.Id).Count != 2)
    {
        throw new InvalidOperationException("Journaled smoke did not persist both execution and undo steps.");
    }

    Console.WriteLine("Safe File Undo journaled delete smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-move"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledMoveSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string source = Path.Combine(root, "move-source.txt");
    string destination = Path.Combine(root, "move-destination.txt");
    File.WriteAllText(source, "journaled move bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var runner = new SafeMoveOperationRunner(
        new SafeMoveService(),
        transactions,
        steps);

    SafeMoveOperationResult result = runner.Run(source, destination);
    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled move smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled move smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (steps.List(transaction.Id).Count != 2)
    {
        throw new InvalidOperationException("Journaled move smoke did not persist both execution and undo steps.");
    }

    Console.WriteLine("Safe File Undo journaled move smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-copy"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledCopySmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string source = Path.Combine(root, "copy-source.txt");
    string destination = Path.Combine(root, "copy-destination.txt");
    File.WriteAllText(source, "journaled copy bytes");
    File.WriteAllText(destination, "original destination bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    var runner = new SafeCopyOperationRunner(
        new SafeCopyService(new PayloadStoreManager(Path.Combine(root, "Payloads"))),
        transactions,
        steps,
        payloads);

    SafeCopyOperationResult result = runner.Run(source, destination);
    if (File.ReadAllText(destination) != "journaled copy bytes")
    {
        throw new InvalidOperationException("Journaled copy smoke did not copy source bytes to the destination.");
    }

    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled copy smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled copy smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (steps.List(transaction.Id).Count != 3)
    {
        throw new InvalidOperationException("Journaled copy smoke did not persist preserve, copy, and undo steps.");
    }

    PayloadRecord payload = payloads.ListByTransaction(transaction.Id).Single();
    if (payload.Status != "Restored" || File.ReadAllText(destination) != "original destination bytes")
    {
        throw new InvalidOperationException("Journaled copy smoke did not restore the overwritten destination.");
    }

    Console.WriteLine("Safe File Undo journaled copy smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-replace"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledReplaceSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string replacement = Path.Combine(root, "replacement.txt");
    string destination = Path.Combine(root, "replace-destination.txt");
    File.WriteAllText(replacement, "journaled replacement bytes");
    File.WriteAllText(destination, "original replace bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    var runner = new SafeReplaceOperationRunner(
        new SafeReplaceService(new PayloadStoreManager(Path.Combine(root, "Payloads"))),
        transactions,
        steps,
        payloads);

    SafeReplaceOperationResult result = runner.Run(replacement, destination);
    if (File.ReadAllText(destination) != "journaled replacement bytes")
    {
        throw new InvalidOperationException("Journaled replace smoke did not replace destination bytes.");
    }

    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled replace smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled replace smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (transaction.OperationType != OperationType.Replace || steps.List(transaction.Id).Count != 3)
    {
        throw new InvalidOperationException("Journaled replace smoke did not persist replace transaction and steps.");
    }

    PayloadRecord payload = payloads.ListByTransaction(transaction.Id).Single();
    if (payload.Status != "Restored" || File.ReadAllText(destination) != "original replace bytes")
    {
        throw new InvalidOperationException("Journaled replace smoke did not restore the original destination.");
    }

    Console.WriteLine("Safe File Undo journaled replace smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-rename"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledRenameSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string source = Path.Combine(root, "rename-source.txt");
    string destination = Path.Combine(root, "rename-destination.txt");
    File.WriteAllText(source, "journaled rename bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var runner = new SafeRenameOperationRunner(
        new SafeRenameService(),
        transactions,
        steps);

    SafeRenameOperationResult result = runner.Run(source, "rename-destination.txt");
    if (File.ReadAllText(destination) != "journaled rename bytes")
    {
        throw new InvalidOperationException("Journaled rename smoke did not rename the source.");
    }

    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled rename smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled rename smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (transaction.OperationType != OperationType.Rename || steps.List(transaction.Id).Count != 2)
    {
        throw new InvalidOperationException("Journaled rename smoke did not persist rename transaction and steps.");
    }

    if (File.ReadAllText(source) != "journaled rename bytes" || File.Exists(destination))
    {
        throw new InvalidOperationException("Journaled rename smoke did not restore the original source name.");
    }

    Console.WriteLine("Safe File Undo journaled rename smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-folder-merge"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledFolderMergeSmoke", Guid.NewGuid().ToString("N"));
    string source = Path.Combine(root, "source");
    string destination = Path.Combine(root, "destination");
    Directory.CreateDirectory(Path.Combine(source, "nested"));
    Directory.CreateDirectory(destination);
    File.WriteAllText(Path.Combine(source, "nested", "new.txt"), "journaled nested bytes");
    File.WriteAllText(Path.Combine(source, "overwrite.txt"), "journaled overwrite bytes");
    File.WriteAllText(Path.Combine(destination, "overwrite.txt"), "original overwrite bytes");
    File.WriteAllText(Path.Combine(source, "same.txt"), "same bytes");
    File.WriteAllText(Path.Combine(destination, "same.txt"), "same bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    var runner = new FolderMergeOperationRunner(
        new FolderMergePlanner(),
        new PayloadStoreManager(Path.Combine(root, "Payloads")),
        transactions,
        steps,
        payloads);

    FolderMergeOperationResult result = runner.Run(source, destination);
    if (File.ReadAllText(Path.Combine(destination, "nested", "new.txt")) != "journaled nested bytes" ||
        File.ReadAllText(Path.Combine(destination, "overwrite.txt")) != "journaled overwrite bytes")
    {
        throw new InvalidOperationException("Journaled folder merge smoke did not execute planned changes.");
    }

    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled folder merge smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled folder merge smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    IReadOnlyList<TransactionStepRecord> folderMergeSteps = steps.List(transaction.Id);
    if (transaction.OperationType != OperationType.FolderMerge ||
        !folderMergeSteps.Any(step => step.StepType == "FolderMerge:CreateDirectory" && step.Status == "Completed") ||
        !folderMergeSteps.Any(step => step.StepType == "FolderMerge:CopyFile" && step.Status == "Completed") ||
        !folderMergeSteps.Any(step => step.StepType == "FolderMerge:OverwriteFile" && step.Status == "Completed") ||
        !folderMergeSteps.Any(step => step.StepType == "UndoFolderMerge" && step.Status == "Completed") ||
        !folderMergeSteps.Any(step => step.StepType == "UndoFolderMerge:CreateDirectory" && step.Status == "Completed") ||
        !folderMergeSteps.Any(step => step.StepType == "UndoFolderMerge:CopyFile" && step.Status == "Completed") ||
        !folderMergeSteps.Any(step => step.StepType == "UndoFolderMerge:OverwriteFile" && step.Status == "Completed"))
    {
        throw new InvalidOperationException("Journaled folder merge smoke did not persist merge transaction and steps.");
    }

    PayloadRecord payload = payloads.ListByTransaction(transaction.Id).Single();
    if (payload.Status != "Restored" ||
        File.Exists(Path.Combine(destination, "nested", "new.txt")) ||
        Directory.Exists(Path.Combine(destination, "nested")) ||
        File.ReadAllText(Path.Combine(destination, "overwrite.txt")) != "original overwrite bytes")
    {
        throw new InvalidOperationException("Journaled folder merge smoke did not restore destination state.");
    }

    Console.WriteLine("Safe File Undo journaled folder merge smoke test passed.");
    Console.WriteLine(root);
    return;
}

Console.WriteLine("Safe File Undo developer build");
Console.WriteLine("Exact undo contract: Safe File Undo reports only owned, verified operation states.");
Console.WriteLine($"Supported operations planned: {string.Join(", ", Enum.GetNames<OperationType>())}");

static void WriteDeletePreview(string root, string path, TextWriter writer)
{
    var service = new SafeDeleteService(new PayloadStoreManager(GetPayloadRoot(root)));
    SafeDeletePlan plan = service.Preflight(path);

    writer.WriteLine("Preview: Delete");
    writer.WriteLine("ExactUndo: Available");
    writer.WriteLine($"Transaction: {plan.TransactionId:D}");
    writer.WriteLine($"Source: {plan.OriginalPath}");
    writer.WriteLine($"Destination: ");
    writer.WriteLine($"Payload: {plan.PayloadPath}");
    writer.WriteLine($"Type: {(plan.IsDirectory ? "Directory" : "File")}");
    writer.WriteLine($"Bytes: {plan.Bytes}");
}

static void WriteMovePreview(string sourcePath, string destinationPath, TextWriter writer)
{
    SafeMovePlan plan = new SafeMoveService().Preflight(sourcePath, destinationPath);
    WriteMoveLikePreview("Move", plan, writer);
}

static void WriteCopyPreview(string root, string sourcePath, string destinationPath, TextWriter writer)
{
    var service = new SafeCopyService(new PayloadStoreManager(GetPayloadRoot(root)));
    SafeCopyPlan plan = service.Preflight(sourcePath, destinationPath);
    WriteCopyLikePreview("Copy", plan, writer);
}

static void WriteReplacePreview(string root, string replacementPath, string destinationPath, TextWriter writer)
{
    var service = new SafeReplaceService(new PayloadStoreManager(GetPayloadRoot(root)));
    SafeCopyPlan plan = service.Preflight(replacementPath, destinationPath);
    WriteCopyLikePreview("Replace", plan, writer);
}

static void WriteRenamePreview(string sourcePath, string newName, TextWriter writer)
{
    SafeMovePlan plan = new SafeRenameService().Preflight(sourcePath, newName);
    WriteMoveLikePreview("Rename", plan, writer);
}

static void WriteFolderMergePreview(string sourceDirectory, string destinationDirectory, TextWriter writer)
{
    FolderMergePlan plan = new FolderMergePlanner().Plan(sourceDirectory, destinationDirectory);

    writer.WriteLine("Preview: FolderMerge");
    writer.WriteLine($"ExactUndo: {(plan.SupportsExactUndo ? "Available" : "NonReversible")}");
    writer.WriteLine($"Source: {Path.GetFullPath(sourceDirectory)}");
    writer.WriteLine($"Destination: {Path.GetFullPath(destinationDirectory)}");
    writer.WriteLine($"Creates: {plan.Creates}");
    writer.WriteLine($"Overwrites: {plan.Overwrites}");
    writer.WriteLine($"Skipped: {plan.Skipped}");
    writer.WriteLine($"Unsupported: {plan.Unsupported}");

    foreach (FolderMergeItem item in plan.Items)
    {
        writer.WriteLine($"Action: {item.Action}");
        writer.WriteLine($"Source: {Path.GetFullPath(item.SourcePath)}");
        writer.WriteLine($"Destination: {Path.GetFullPath(item.DestinationPath)}");
        writer.WriteLine($"Reason: {item.Reason ?? ""}");
    }
}

static void WriteMoveLikePreview(string operation, SafeMovePlan plan, TextWriter writer)
{
    writer.WriteLine($"Preview: {operation}");
    writer.WriteLine("ExactUndo: Available");
    writer.WriteLine($"Transaction: {plan.TransactionId:D}");
    writer.WriteLine($"Source: {plan.SourcePath}");
    writer.WriteLine($"Destination: {plan.DestinationPath}");
    writer.WriteLine($"Payload: {plan.PreservedDestinationPayloadPath ?? ""}");
    writer.WriteLine($"Type: {(plan.IsDirectory ? "Directory" : "File")}");
    writer.WriteLine($"DestinationExistedBefore: {plan.DestinationExistedBefore}");
}

static void WriteCopyLikePreview(string operation, SafeCopyPlan plan, TextWriter writer)
{
    writer.WriteLine($"Preview: {operation}");
    writer.WriteLine("ExactUndo: Available");
    writer.WriteLine($"Transaction: {plan.TransactionId:D}");
    writer.WriteLine($"Source: {plan.SourcePath}");
    writer.WriteLine($"Destination: {plan.DestinationPath}");
    writer.WriteLine($"Payload: {plan.PreservedDestinationPayloadPath ?? ""}");
    writer.WriteLine($"Type: {(plan.IsDirectory ? "Directory" : "File")}");
    writer.WriteLine($"DestinationExistedBefore: {plan.DestinationExistedBefore}");
}

static int RunPreviewOperation(string operation, Action<TextWriter> preview, TextWriter output, string? exportPath = null)
{
    bool shouldExport = !string.IsNullOrWhiteSpace(exportPath);
    TextWriter writer = shouldExport ? new StringWriter() : output;
    int exitCode;
    try
    {
        preview(writer);
        exitCode = 0;
    }
    catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
    {
        writer.WriteLine($"Preview: {operation}");
        writer.WriteLine("ExactUndo: Unavailable");
        writer.WriteLine($"Reason: {ex.Message}");
        exitCode = 1;
    }

    if (!shouldExport)
    {
        return exitCode;
    }

    var buffered = (StringWriter)writer;
    string text = buffered.ToString();
    output.Write(text);
    return WritePreviewExport(exportPath!, text, output) == 0 ? exitCode : 1;
}

static int WritePreviewExport(string exportPath, string text, TextWriter output)
{
    try
    {
        string fullPath = Path.GetFullPath(exportPath);
        string? parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllText(fullPath, text);
        output.WriteLine($"PreviewExport: {fullPath}");
        return 0;
    }
    catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
    {
        output.WriteLine($"Preview export failed: {ex.Message}");
        return 1;
    }
}

static void WriteExplorerOperationChooser(IReadOnlyList<string> selectedPaths, TextWriter writer)
{
    writer.WriteLine($"Safe File Undo Explorer activation: {selectedPaths.Count} selected item(s).");
    writer.WriteLine("DefaultAction: None");

    foreach (string selectedPath in selectedPaths)
    {
        writer.WriteLine($"Selected: {selectedPath}");
        PathSupportResult support = PathClassifier.ClassifyForExactUndo(selectedPath);
        if (!support.SupportsExactUndo)
        {
            writer.WriteLine("ExactUndo: Unavailable");
            writer.WriteLine($"Reason: {support.Reason}");
            continue;
        }

        writer.WriteLine("ExactUndo: Available");
        writer.WriteLine("Action: Safe Delete");
        writer.WriteLine("Action: Safe Move");
        writer.WriteLine("Action: Safe Copy");
        writer.WriteLine("Action: Safe Rename");
        if (Directory.Exists(selectedPath))
        {
            writer.WriteLine("Action: Folder Merge");
        }
        else
        {
            writer.WriteLine("Action: Safe Replace");
        }
    }
}

static void AssertPreview(string operation, Action<TextWriter> preview, params string[] expected)
{
    using var output = new StringWriter();
    int exitCode = RunPreviewOperation(operation, preview, output);
    string text = output.ToString();
    if (exitCode != 0)
    {
        throw new InvalidOperationException($"Preview smoke failed for {operation}: {text}");
    }

    foreach (string snippet in expected)
    {
        if (text.IndexOf(snippet, StringComparison.Ordinal) < 0)
        {
            throw new InvalidOperationException($"Preview smoke for {operation} did not include: {snippet}");
        }
    }
}

static int CountOccurrences(string text, string value)
{
    int count = 0;
    int index = 0;
    while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
    {
        count++;
        index += value.Length;
    }

    return count;
}

static TransactionRecord RunSafeDelete(string root, string path)
{
    (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _) = CreateRepositories(root);
    var runner = new SafeDeleteOperationRunner(
        new SafeDeleteService(new PayloadStoreManager(GetPayloadRoot(root))),
        transactions,
        steps,
        payloads);
    return runner.Run(path).Transaction;
}

static TransactionRecord RunOwnedExplorerOperation(string root, string manifestPath)
{
    if (!File.Exists(manifestPath))
    {
        throw new FileNotFoundException("Explorer operation manifest was not found.", manifestPath);
    }

    Dictionary<string, string> manifest = ReadKeyValueManifest(manifestPath);
    if (!manifest.TryGetValue("Kind", out string? kind) ||
        !string.Equals(kind, "ExplorerOperation", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Explorer operation manifest has an invalid kind.");
    }

    string operation = RequireManifestValue(manifest, "Operation");
    string source = RequireManifestValue(manifest, "Source");
    manifest.TryGetValue("Destination", out string? destination);

    try
    {
        return operation switch
        {
            "Copy" => RunSafeCopy(root, source, NormalizeExplorerDestination(source, RequireText(destination, "Destination"))),
            "Move" => RunSafeMove(root, source, NormalizeExplorerDestination(source, RequireText(destination, "Destination"))),
            "Delete" => RunSafeDelete(root, source),
            "Rename" => RunSafeRename(root, source, Path.GetFileName(RequireText(destination, "Destination").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))),
            _ => throw new NotSupportedException($"Explorer operation is not supported: {operation}")
        };
    }
    finally
    {
        TryDeleteManifest(manifestPath);
    }
}

static int RunOwnedExplorerOperationSelfTest(TextWriter output, TextWriter error)
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.OwnedExplorerOperationSmoke", Guid.NewGuid().ToString("N"));
    string dataRoot = Path.Combine(root, "Data");

    try
    {
        Directory.CreateDirectory(dataRoot);

        string copySource = Path.Combine(dataRoot, "copy-source");
        string copyDestinationParent = Path.Combine(dataRoot, "copy-destination-parent");
        Directory.CreateDirectory(copySource);
        Directory.CreateDirectory(copyDestinationParent);
        File.WriteAllText(Path.Combine(copySource, "file.txt"), "copy");
        TransactionRecord copied = RunOwnedExplorerOperation(root, WriteExplorerOperationManifest(root, "Copy", copySource, copyDestinationParent));
        string copiedPath = Path.Combine(copyDestinationParent, "copy-source");
        if (copied.OperationType != OperationType.Copy || !Directory.Exists(copiedPath))
        {
            throw new InvalidOperationException("Owned Explorer copy smoke failed.");
        }

        string moveSource = Path.Combine(dataRoot, "move-source");
        string moveDestinationParent = Path.Combine(dataRoot, "move-destination-parent");
        Directory.CreateDirectory(moveSource);
        Directory.CreateDirectory(moveDestinationParent);
        TransactionRecord moved = RunOwnedExplorerOperation(root, WriteExplorerOperationManifest(root, "Move", moveSource, moveDestinationParent));
        string movedPath = Path.Combine(moveDestinationParent, "move-source");
        if (moved.OperationType != OperationType.Move || Directory.Exists(moveSource) || !Directory.Exists(movedPath))
        {
            throw new InvalidOperationException("Owned Explorer move smoke failed.");
        }

        string renameSource = Path.Combine(dataRoot, "rename-source");
        string renameDestination = Path.Combine(dataRoot, "rename-destination");
        Directory.CreateDirectory(renameSource);
        TransactionRecord renamed = RunOwnedExplorerOperation(root, WriteExplorerOperationManifest(root, "Rename", renameSource, renameDestination));
        if (renamed.OperationType != OperationType.Rename || Directory.Exists(renameSource) || !Directory.Exists(renameDestination))
        {
            throw new InvalidOperationException("Owned Explorer rename smoke failed.");
        }

        string deleteSource = Path.Combine(dataRoot, "delete-source");
        Directory.CreateDirectory(deleteSource);
        TransactionRecord deleted = RunOwnedExplorerOperation(root, WriteExplorerOperationManifest(root, "Delete", deleteSource));
        if (deleted.OperationType != OperationType.Delete || Directory.Exists(deleteSource))
        {
            throw new InvalidOperationException("Owned Explorer delete smoke failed.");
        }

        output.WriteLine("Safe File Undo owned Explorer operation smoke passed.");
        return 0;
    }
    catch (Exception ex)
    {
        error.WriteLine(ex.Message);
        return 1;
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
}

static string WriteExplorerOperationManifest(string root, string operation, string source, string? destination = null)
{
    string manifestPath = Path.Combine(root, $"explorer-operation-{Guid.NewGuid():N}.txt");
    var lines = new List<string>
    {
        "Kind=ExplorerOperation",
        $"Operation={operation}",
        $"Source={source}"
    };

    if (!string.IsNullOrWhiteSpace(destination))
    {
        lines.Add($"Destination={destination}");
    }

    File.WriteAllLines(manifestPath, lines);
    return manifestPath;
}

static Dictionary<string, string> ReadKeyValueManifest(string manifestPath)
{
    var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (string line in File.ReadAllLines(manifestPath))
    {
        int separator = line.IndexOf('=', StringComparison.Ordinal);
        if (separator <= 0)
        {
            continue;
        }

        values[line[..separator]] = line[(separator + 1)..];
    }

    return values;
}

static string RequireManifestValue(IReadOnlyDictionary<string, string> manifest, string name)
{
    if (!manifest.TryGetValue(name, out string? value) || string.IsNullOrWhiteSpace(value))
    {
        throw new InvalidOperationException($"Explorer operation manifest is missing {name}.");
    }

    return value;
}

static string RequireText(string? value, string name)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        throw new InvalidOperationException($"Explorer operation manifest is missing {name}.");
    }

    return value;
}

static string NormalizeExplorerDestination(string source, string destination)
{
    string fullDestination = Path.GetFullPath(destination);
    if (Directory.Exists(fullDestination))
    {
        return Path.Combine(fullDestination, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
    }

    return fullDestination;
}

static void TryDeleteManifest(string manifestPath)
{
    try
    {
        File.Delete(manifestPath);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
    }
}

static TransactionRecord RunUndo(string root, Guid transactionId)
{
    (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items) = CreateRepositories(root);
    TransactionRecord transaction = transactions.Get(transactionId)
        ?? throw new InvalidOperationException($"Transaction was not found: {transactionId:D}");
    TraceBroker(root, $"undo-start transaction={transaction.Id:D} operation={transaction.OperationType} status={transaction.Status} undo={transaction.UndoStatus}");

    TransactionRecord result = transaction.OperationType switch
    {
        OperationType.Delete => RunDeleteUndo(root, transaction, transactions, steps, payloads),
        OperationType.Create => RunCreateUndo(transaction, transactions, steps, payloads, items),
        OperationType.Move => RunMoveUndo(root, transaction, transactions, steps, items),
        OperationType.Copy => RunCopyUndo(root, transaction, transactions, steps, payloads, items),
        OperationType.Replace => RunReplaceUndo(root, transaction, transactions, steps, payloads, items),
        OperationType.Rename => RunRenameUndo(root, transaction, transactions, steps, items),
        OperationType.FolderMerge => RunFolderMergeUndo(root, transaction, transactions, steps, payloads, items),
        _ => throw new NotSupportedException($"Undo by transaction id is not available for {transaction.OperationType}.")
    };
    TraceBroker(root, $"undo-complete transaction={result.Id:D} operation={result.OperationType} status={result.Status} undo={result.UndoStatus}");
    return result;
}

static TransactionRecord RunDeleteUndo(
    string root,
    TransactionRecord transaction,
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    SqlitePayloadRepository payloads)
{
    IReadOnlyList<TransactionStepRecord> deleteSteps = steps.List(transaction.Id)
        .Where(step => step.StepType == "MoveToPayload" && step.Status == "Completed")
        .ToArray();
    IReadOnlyList<PayloadRecord> transactionPayloads = payloads.ListByTransaction(transaction.Id);
    if (deleteSteps.Count > 0 || transactionPayloads.Count > 1)
    {
        return RunDeleteBatchUndo(root, transaction, transactions, steps, payloads, deleteSteps, transactionPayloads);
    }

    TransactionStepRecord moveStep = steps.List(transaction.Id)
        .FirstOrDefault(step => step.StepType == "MoveToPayload" && step.Status == "Completed")
        ?? throw new InvalidOperationException($"Delete transaction is missing its completed payload move step: {transaction.Id:D}");
    PayloadRecord payload = payloads.ListByTransaction(transaction.Id).SingleOrDefault()
        ?? throw new InvalidOperationException($"Delete transaction is missing its payload record: {transaction.Id:D}");

    if (string.IsNullOrWhiteSpace(moveStep.FromPath) || string.IsNullOrWhiteSpace(moveStep.PayloadPath))
    {
        throw new InvalidOperationException($"Delete transaction is missing exact undo paths: {transaction.Id:D}");
    }

    var plan = new SafeDeletePlan(
        transaction.Id,
        moveStep.FromPath,
        moveStep.PayloadPath,
        Directory.Exists(moveStep.PayloadPath),
        payload.Bytes);
    var runner = new SafeDeleteOperationRunner(
        new SafeDeleteService(new PayloadStoreManager(GetPayloadRoot(root))),
        transactions,
        steps,
        payloads);
    return runner.Undo(plan);
}

static TransactionRecord RunMoveUndo(
    string root,
    TransactionRecord transaction,
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    SqliteTransactionItemRepository items)
{
    IReadOnlyList<TransactionItemRecord> storedItems = items.List(transaction.Id);
    if (CanRunObservedBatchUndo(transaction, storedItems))
    {
        return RunMoveBatchUndo(root, transaction, transactions, steps, storedItems);
    }

    SafeMovePlan plan = ReconstructMovePlan(transaction, items);
    var runner = new SafeMoveOperationRunner(new SafeMoveService(), transactions, steps, items);
    return runner.Undo(plan);
}

static TransactionRecord RunCreateUndo(
    TransactionRecord transaction,
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    SqlitePayloadRepository payloads,
    SqliteTransactionItemRepository items)
{
    IReadOnlyList<TransactionItemRecord> storedItems = items.List(transaction.Id);
    IReadOnlyList<PayloadRecord> transactionPayloads = payloads.ListByTransaction(transaction.Id);
    EnsureUndoAvailableForBatch(transaction, transactionPayloads);
    TransactionItemRecord[] createItems = storedItems
        .Where(item => string.Equals(item.Status, "Completed", StringComparison.Ordinal))
        .ToArray();
    if (createItems.Length == 0)
    {
        throw new InvalidOperationException($"Create transaction is missing exact undo items: {transaction.Id:D}");
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);

    int order = steps.List(transaction.Id).Count + 1;
    var undoSteps = new List<(TransactionItemRecord Item, Guid StepId)>();
    foreach (TransactionItemRecord item in createItems.Reverse())
    {
        if (string.IsNullOrWhiteSpace(item.CurrentPath))
        {
            throw new InvalidOperationException($"Create transaction is missing exact undo paths: {transaction.Id:D}");
        }

        Guid stepId = Guid.NewGuid();
        steps.Add(new TransactionStepRecord(stepId, transaction.Id, order++, "UndoCreate", "Pending", item.CurrentPath, null, null));
        undoSteps.Add((item, stepId));
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);

    foreach ((TransactionItemRecord item, Guid stepId) in undoSteps)
    {
        steps.UpdateStatus(stepId, "Started");
        try
        {
            EnsureCurrentItemMatchesRecordedSnapshot(item);
            DeletePathForBatchUndo(item.CurrentPath!);
            steps.UpdateStatus(stepId, "Completed");
        }
        catch
        {
            MarkBatchUndoFailed(transactions, steps, transaction, stepId);
            throw;
        }
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undone, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);
    return transaction;
}

static TransactionRecord RunRenameUndo(
    string root,
    TransactionRecord transaction,
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    SqliteTransactionItemRepository items)
{
    IReadOnlyList<TransactionItemRecord> storedItems = items.List(transaction.Id);
    if (CanRunObservedBatchUndo(transaction, storedItems))
    {
        return RunMoveBatchUndo(root, transaction, transactions, steps, storedItems);
    }

    SafeMovePlan plan = ReconstructMovePlan(transaction, items);
    var runner = new SafeRenameOperationRunner(new SafeRenameService(), transactions, steps, items);
    return runner.Undo(plan);
}

static TransactionRecord RunCopyUndo(
    string root,
    TransactionRecord transaction,
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    SqlitePayloadRepository payloads,
    SqliteTransactionItemRepository items)
{
    IReadOnlyList<TransactionItemRecord> storedItems = items.List(transaction.Id);
    if (CanRunObservedBatchUndo(transaction, storedItems))
    {
        return RunCopyBatchUndo(transaction, transactions, steps, payloads, storedItems);
    }

    SafeCopyPlan plan = ReconstructCopyPlan(transaction, items);
    var runner = new SafeCopyOperationRunner(
        new SafeCopyService(new PayloadStoreManager(GetPayloadRoot(root))),
        transactions,
        steps,
        payloads,
        items);
    return runner.Undo(plan);
}

static bool CanRunObservedBatchUndo(TransactionRecord transaction, IReadOnlyList<TransactionItemRecord> items)
{
    if (items.Count == 0)
    {
        return false;
    }

    if (items.Count > 1)
    {
        return true;
    }

    TransactionItemRecord item = items[0];
    return transaction.Status == TransactionStatus.Completed &&
        transaction.UndoStatus == UndoStatus.Available &&
        string.Equals(item.Status, "Completed", StringComparison.Ordinal) &&
        !item.DestinationExistedBefore &&
        string.IsNullOrWhiteSpace(item.PayloadPath);
}

static TransactionRecord RunMoveBatchUndo(
    string root,
    TransactionRecord transaction,
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    IReadOnlyList<TransactionItemRecord> items)
{
    EnsureUndoAvailableForBatch(transaction);
    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);

    int order = steps.List(transaction.Id).Count + 1;
    var undoSteps = new List<(TransactionItemRecord Item, Guid StepId)>();
    foreach (TransactionItemRecord item in items.Reverse())
    {
        if (string.IsNullOrWhiteSpace(item.OriginalPath) || string.IsNullOrWhiteSpace(item.CurrentPath))
        {
            throw new InvalidOperationException($"Move batch transaction is missing exact undo paths: {transaction.Id:D}");
        }

        Guid stepId = Guid.NewGuid();
        steps.Add(new TransactionStepRecord(stepId, transaction.Id, order++, "UndoMove", "Pending", item.CurrentPath, item.OriginalPath, null));
        undoSteps.Add((item, stepId));
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);

    foreach ((TransactionItemRecord item, Guid stepId) in undoSteps)
    {
        steps.UpdateStatus(stepId, "Started");
        try
        {
            TraceBroker(root, $"undo-move-item-start transaction={transaction.Id:D} step={stepId:D} current={item.CurrentPath} original={item.OriginalPath} currentExists={PathExistsForBroker(item.CurrentPath)} originalExists={PathExistsForBroker(item.OriginalPath)}");
            EnsureCurrentItemMatchesRecordedSnapshot(item);
            UndoObservedMovePath(item.CurrentPath!, item.OriginalPath!);
            VerifyMoveUndoPostcondition(item.CurrentPath!, item.OriginalPath!);
            TraceBroker(root, $"undo-move-item-complete transaction={transaction.Id:D} step={stepId:D} current={item.CurrentPath} original={item.OriginalPath} currentExists={PathExistsForBroker(item.CurrentPath)} originalExists={PathExistsForBroker(item.OriginalPath)}");
            steps.UpdateStatus(stepId, "Completed");
        }
        catch (Exception ex)
        {
            TraceBroker(root, $"undo-move-item-failed transaction={transaction.Id:D} step={stepId:D} current={item.CurrentPath} original={item.OriginalPath} error={ex.GetType().Name}: {ex.Message}");
            MarkBatchUndoFailed(transactions, steps, transaction, stepId);
            throw;
        }
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undone, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);
    return transaction;
}

static void UndoObservedMovePath(string currentPath, string originalPath)
{
    if (string.IsNullOrWhiteSpace(currentPath) || string.IsNullOrWhiteSpace(originalPath))
    {
        throw new InvalidOperationException("Observed move undo requires current and original paths.");
    }

    if (File.Exists(originalPath) || Directory.Exists(originalPath))
    {
        if (File.Exists(currentPath) || Directory.Exists(currentPath))
        {
            DeletePathForBatchUndo(currentPath);
        }

        return;
    }

    MovePathForBatchUndo(currentPath, originalPath);
}

static void VerifyMoveUndoPostcondition(string currentPath, string originalPath)
{
    if (!PathExistsForBroker(originalPath))
    {
        throw new IOException($"Move undo did not restore the original path: {originalPath}");
    }

    if (PathExistsForBroker(currentPath))
    {
        throw new IOException($"Move undo left the moved path behind: {currentPath}");
    }
}

static void VerifyDeleteUndoPostcondition(string payloadPath, string originalPath)
{
    if (!PathExistsForBroker(originalPath))
    {
        throw new IOException($"Delete undo did not restore the original path: {originalPath}");
    }

    if (PathExistsForBroker(payloadPath))
    {
        throw new IOException($"Delete undo left the payload path behind: {payloadPath}");
    }
}

static void VerifyDeleteBatchPostcondition(Guid transactionId, IReadOnlyList<(string PayloadPath, string OriginalPath)> expected)
{
    foreach ((string payloadPath, string originalPath) in expected)
    {
        if (!PathExistsForBroker(originalPath) || PathExistsForBroker(payloadPath))
        {
            throw new IOException($"Delete batch undo postcondition failed for transaction {transactionId:D}: original={originalPath} originalExists={PathExistsForBroker(originalPath)} payload={payloadPath} payloadExists={PathExistsForBroker(payloadPath)}");
        }
    }
}

static TransactionRecord RunDeleteBatchUndo(
    string root,
    TransactionRecord transaction,
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    SqlitePayloadRepository payloads,
    IReadOnlyList<TransactionStepRecord> deleteSteps,
    IReadOnlyList<PayloadRecord> transactionPayloads)
{
    EnsureUndoAvailableForBatch(transaction, transactionPayloads);
    if (deleteSteps.Count == 0)
    {
        throw new InvalidOperationException($"Delete batch transaction is missing completed payload move steps: {transaction.Id:D}");
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);

    int order = steps.List(transaction.Id).Count + 1;
    var undoSteps = new List<(TransactionStepRecord DeleteStep, PayloadRecord Payload, Guid StepId)>();
    foreach (TransactionStepRecord deleteStep in deleteSteps.Reverse())
    {
        if (string.IsNullOrWhiteSpace(deleteStep.FromPath) || string.IsNullOrWhiteSpace(deleteStep.PayloadPath))
        {
            throw new InvalidOperationException($"Delete batch transaction is missing exact undo paths: {transaction.Id:D}");
        }

        PayloadRecord payload = transactionPayloads.SingleOrDefault(candidate => string.Equals(candidate.Path, deleteStep.PayloadPath, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Delete batch transaction is missing payload metadata: {transaction.Id:D}");
        Guid stepId = Guid.NewGuid();
        steps.Add(new TransactionStepRecord(stepId, transaction.Id, order++, "UndoDelete", "Pending", deleteStep.PayloadPath, deleteStep.FromPath, null));
        undoSteps.Add((deleteStep, payload, stepId));
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);

    foreach ((TransactionStepRecord deleteStep, PayloadRecord payload, Guid stepId) in undoSteps)
    {
        steps.UpdateStatus(stepId, "Started");
        try
        {
            TraceBroker(root, $"undo-delete-item-start transaction={transaction.Id:D} step={stepId:D} payload={deleteStep.PayloadPath} original={deleteStep.FromPath} payloadExists={PathExistsForBroker(deleteStep.PayloadPath)} originalExists={PathExistsForBroker(deleteStep.FromPath)} payloadStatus={payload.Status}");
            MovePathForBatchUndo(deleteStep.PayloadPath!, deleteStep.FromPath!);
            VerifyDeleteUndoPostcondition(deleteStep.PayloadPath!, deleteStep.FromPath!);
            payloads.UpdateStatus(payload.Id, "Restored");
            steps.UpdateStatus(stepId, "Completed");
            TraceBroker(root, $"undo-delete-item-complete transaction={transaction.Id:D} step={stepId:D} payload={deleteStep.PayloadPath} original={deleteStep.FromPath} payloadExists={PathExistsForBroker(deleteStep.PayloadPath)} originalExists={PathExistsForBroker(deleteStep.FromPath)}");
        }
        catch (Exception ex)
        {
            TraceBroker(root, $"undo-delete-item-failed transaction={transaction.Id:D} step={stepId:D} payload={deleteStep.PayloadPath} original={deleteStep.FromPath} error={ex.GetType().Name}: {ex.Message}");
            MarkBatchUndoFailed(transactions, steps, transaction, stepId);
            throw;
        }
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undone, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);
    VerifyDeleteBatchPostcondition(transaction.Id, undoSteps.Select(step => (step.DeleteStep.PayloadPath!, step.DeleteStep.FromPath!)).ToArray());
    TraceBroker(root, $"undo-delete-batch-verified transaction={transaction.Id:D} count={undoSteps.Count}");
    return transaction;
}

static TransactionRecord RunCopyBatchUndo(
    TransactionRecord transaction,
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    SqlitePayloadRepository payloads,
    IReadOnlyList<TransactionItemRecord> items)
{
    IReadOnlyList<PayloadRecord> transactionPayloads = payloads.ListByTransaction(transaction.Id);
    EnsureUndoAvailableForBatch(transaction, transactionPayloads);
    if (items.Any(item => item.DestinationExistedBefore || !string.IsNullOrWhiteSpace(item.PayloadPath)))
    {
        throw new NotSupportedException("Batch overwrite copy undo is not available without exact preserved payload metadata for each item.");
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);

    int order = steps.List(transaction.Id).Count + 1;
    var undoSteps = new List<(TransactionItemRecord Item, Guid StepId)>();
    foreach (TransactionItemRecord item in items.Reverse())
    {
        if (string.IsNullOrWhiteSpace(item.CurrentPath))
        {
            throw new InvalidOperationException($"Copy batch transaction is missing exact undo paths: {transaction.Id:D}");
        }

        Guid stepId = Guid.NewGuid();
        steps.Add(new TransactionStepRecord(stepId, transaction.Id, order++, "UndoCopy", "Pending", item.CurrentPath, null, null));
        undoSteps.Add((item, stepId));
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);

    foreach ((TransactionItemRecord item, Guid stepId) in undoSteps)
    {
        steps.UpdateStatus(stepId, "Started");
        try
        {
            EnsureCurrentItemMatchesRecordedSnapshot(item);
            DeletePathForBatchUndo(item.CurrentPath!);
            steps.UpdateStatus(stepId, "Completed");
        }
        catch
        {
            MarkBatchUndoFailed(transactions, steps, transaction, stepId);
            throw;
        }
    }

    transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undone, DateTimeOffset.UtcNow);
    transactions.Upsert(transaction);
    return transaction;
}

static TransactionRecord RunReplaceUndo(
    string root,
    TransactionRecord transaction,
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    SqlitePayloadRepository payloads,
    SqliteTransactionItemRepository items)
{
    SafeCopyPlan plan = ReconstructCopyPlan(transaction, items);
    var runner = new SafeReplaceOperationRunner(
        new SafeReplaceService(new PayloadStoreManager(GetPayloadRoot(root))),
        transactions,
        steps,
        payloads,
        items);
    return runner.Undo(plan);
}

static TransactionRecord RunFolderMergeUndo(
    string root,
    TransactionRecord transaction,
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    SqlitePayloadRepository payloads,
    SqliteTransactionItemRepository items)
{
    FolderMergeOperationPlan plan = ReconstructFolderMergePlan(transaction, items);
    var runner = new FolderMergeOperationRunner(
        new FolderMergePlanner(),
        new PayloadStoreManager(GetPayloadRoot(root)),
        transactions,
        steps,
        payloads,
        items);
    return runner.Undo(plan);
}

static SafeMovePlan ReconstructMovePlan(TransactionRecord transaction, SqliteTransactionItemRepository items)
{
    TransactionItemRecord item = items.List(transaction.Id).SingleOrDefault()
        ?? throw new InvalidOperationException($"Transaction is missing exact undo metadata: {transaction.Id:D}");
    if (string.IsNullOrWhiteSpace(item.OriginalPath) || string.IsNullOrWhiteSpace(item.CurrentPath))
    {
        throw new InvalidOperationException($"Transaction is missing exact undo paths: {transaction.Id:D}");
    }

    bool isDirectory = string.Equals(item.ItemKind, "Directory", StringComparison.OrdinalIgnoreCase);
    FileSnapshot? snapshot = null;
    if (!isDirectory)
    {
        if (item.SizeAfter is null || item.ModifiedUtcAfter is null)
        {
            throw new InvalidOperationException($"Transaction is missing exact file snapshot: {transaction.Id:D}");
        }

        snapshot = new FileSnapshot(item.SizeAfter.Value, item.ModifiedUtcAfter.Value.UtcDateTime);
    }

    return new SafeMovePlan(
        transaction.Id,
        item.OriginalPath,
        item.CurrentPath,
        isDirectory,
        snapshot,
        item.DestinationExistedBefore,
        item.PayloadPath);
}

static SafeCopyPlan ReconstructCopyPlan(TransactionRecord transaction, SqliteTransactionItemRepository items)
{
    TransactionItemRecord item = items.List(transaction.Id).SingleOrDefault()
        ?? throw new InvalidOperationException($"Transaction is missing exact undo metadata: {transaction.Id:D}");
    if (string.IsNullOrWhiteSpace(item.OriginalPath) || string.IsNullOrWhiteSpace(item.CurrentPath))
    {
        throw new InvalidOperationException($"Transaction is missing exact undo paths: {transaction.Id:D}");
    }

    bool isDirectory = string.Equals(item.ItemKind, "Directory", StringComparison.OrdinalIgnoreCase);
    FileSnapshot? snapshot = null;
    if (!isDirectory)
    {
        if (item.SizeAfter is null || item.ModifiedUtcAfter is null)
        {
            throw new InvalidOperationException($"Transaction is missing exact file snapshot: {transaction.Id:D}");
        }

        snapshot = new FileSnapshot(item.SizeAfter.Value, item.ModifiedUtcAfter.Value.UtcDateTime);
    }

    return new SafeCopyPlan(
        transaction.Id,
        item.OriginalPath,
        item.CurrentPath,
        isDirectory,
        item.DestinationExistedBefore,
        item.PayloadPath,
        snapshot);
}

static void MovePathForBatchUndo(string source, string destination)
{
    if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(destination))
    {
        throw new InvalidOperationException("Batch move undo requires source and destination paths.");
    }

    if (File.Exists(destination) || Directory.Exists(destination))
    {
        throw new IOException($"Cannot undo batch move because the restore path already exists: {destination}");
    }

    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    if (Directory.Exists(source))
    {
        MoveDirectoryForBatchUndo(source, destination);
        return;
    }

    if (!File.Exists(source))
    {
        throw new FileNotFoundException("Batch move undo source is missing.", source);
    }

    File.Move(source, destination);
}

static void MoveDirectoryForBatchUndo(string source, string destination)
{
    if (string.Equals(
        Path.GetPathRoot(Path.GetFullPath(source)),
        Path.GetPathRoot(Path.GetFullPath(destination)),
        StringComparison.OrdinalIgnoreCase))
    {
        Directory.Move(source, destination);
        return;
    }

    CopyDirectoryForBatchUndo(source, destination);
    Directory.Delete(source, recursive: true);
}

static void CopyDirectoryForBatchUndo(string source, string destination)
{
    Directory.CreateDirectory(destination);

    foreach (string file in Directory.EnumerateFiles(source))
    {
        File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: false);
    }

    foreach (string directory in Directory.EnumerateDirectories(source))
    {
        CopyDirectoryForBatchUndo(directory, Path.Combine(destination, Path.GetFileName(directory)));
    }
}

static void DeletePathForBatchUndo(string path)
{
    if (string.IsNullOrWhiteSpace(path))
    {
        throw new InvalidOperationException("Batch copy undo requires a path.");
    }

    if (Directory.Exists(path))
    {
        Directory.Delete(path, recursive: true);
        return;
    }

    if (!File.Exists(path))
    {
        throw new FileNotFoundException("Batch copy undo path is missing.", path);
    }

    File.Delete(path);
}

static bool PathExistsForBroker(string? path)
{
    return !string.IsNullOrWhiteSpace(path) &&
        (File.Exists(path) || Directory.Exists(path));
}

static void TraceBroker(string root, string message)
{
    try
    {
        Directory.CreateDirectory(root);
        string tracePath = Path.Combine(root, "broker-operation-trace.log");
        RotateTraceIfNeeded(tracePath, 2 * 1024 * 1024);
        File.AppendAllText(tracePath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
    {
    }
}

static void RotateTraceIfNeeded(string tracePath, long maxBytes)
{
    var file = new FileInfo(tracePath);
    if (!file.Exists || file.Length < maxBytes)
    {
        return;
    }

    string rotatedPath = tracePath + ".1";
    try
    {
        if (File.Exists(rotatedPath))
        {
            File.Delete(rotatedPath);
        }

        File.Move(tracePath, rotatedPath);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
    {
    }
}

static void TryDeleteDirectory(string path)
{
    try
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
    {
    }
}

static void EnsureCurrentItemMatchesRecordedSnapshot(TransactionItemRecord item)
{
    if (string.IsNullOrWhiteSpace(item.CurrentPath))
    {
        throw new InvalidOperationException("Observed undo item is missing its current path.");
    }

    bool isDirectory = string.Equals(item.ItemKind, "Directory", StringComparison.OrdinalIgnoreCase);
    if (isDirectory)
    {
        if (!Directory.Exists(item.CurrentPath))
        {
            throw new DirectoryNotFoundException($"Observed undo directory is missing: {item.CurrentPath}");
        }

        return;
    }

    if (item.SizeAfter is null || item.ModifiedUtcAfter is null)
    {
        throw new InvalidOperationException("Observed undo item is missing its exact file snapshot.");
    }

    var snapshot = new FileSnapshot(item.SizeAfter.Value, item.ModifiedUtcAfter.Value.UtcDateTime);
    if (!snapshot.Matches(item.CurrentPath))
    {
        throw new IOException($"Observed undo blocked because the file changed after tracking: {item.CurrentPath}");
    }
}

static void EnsureUndoAvailableForBatch(TransactionRecord transaction, IReadOnlyList<PayloadRecord>? payloads = null)
{
    if (transaction.Status != TransactionStatus.Completed || transaction.UndoStatus != UndoStatus.Available)
    {
        throw new InvalidOperationException($"Undo is not available for transaction {transaction.Id:D}: {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (payloads is null)
    {
        return;
    }

    foreach (PayloadRecord payload in payloads)
    {
        if (!string.Equals(payload.Status, "Active", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Undo payload is not active for transaction {transaction.Id:D}: {payload.Status}.");
        }
    }
}

static void MarkBatchUndoFailed(
    SqliteTransactionRepository transactions,
    SqliteTransactionStepRepository steps,
    TransactionRecord transaction,
    Guid stepId)
{
    steps.UpdateStatus(stepId, "Failed");
    TransactionRecord failed = TransactionStateMachine
        .Transition(transaction, TransactionStatus.Failed, DateTimeOffset.UtcNow)
        with
        {
            UndoStatus = UndoStatus.Invalidated
        };
    transactions.Upsert(failed);
}

static FolderMergeOperationPlan ReconstructFolderMergePlan(TransactionRecord transaction, SqliteTransactionItemRepository items)
{
    IReadOnlyList<TransactionItemRecord> storedItems = items.List(transaction.Id);
    TransactionItemRecord root = storedItems.SingleOrDefault(item => item.ItemKind == "FolderMergeRoot")
        ?? throw new InvalidOperationException($"Folder merge transaction is missing root metadata: {transaction.Id:D}");
    if (string.IsNullOrWhiteSpace(root.OriginalPath) || string.IsNullOrWhiteSpace(root.CurrentPath))
    {
        throw new InvalidOperationException($"Folder merge transaction is missing root paths: {transaction.Id:D}");
    }

    var operationItems = new List<FolderMergeOperationItem>();
    foreach (TransactionItemRecord item in storedItems.Where(item => item.ItemKind.StartsWith("FolderMerge:", StringComparison.Ordinal)))
    {
        string actionName = item.ItemKind["FolderMerge:".Length..];
        if (!Enum.TryParse(actionName, out FolderMergeAction action))
        {
            throw new InvalidOperationException($"Folder merge transaction has unknown item action: {item.ItemKind}");
        }

        if (string.IsNullOrWhiteSpace(item.OriginalPath) || string.IsNullOrWhiteSpace(item.CurrentPath))
        {
            throw new InvalidOperationException($"Folder merge transaction has an item with missing paths: {transaction.Id:D}");
        }

        FileSnapshot? snapshot = null;
        if (action is FolderMergeAction.CopyFile or FolderMergeAction.OverwriteFile)
        {
            if (item.SizeAfter is null || item.ModifiedUtcAfter is null)
            {
                throw new InvalidOperationException($"Folder merge transaction is missing item snapshot: {transaction.Id:D}");
            }

            snapshot = new FileSnapshot(item.SizeAfter.Value, item.ModifiedUtcAfter.Value.UtcDateTime);
        }

        operationItems.Add(new FolderMergeOperationItem(
            new FolderMergeItem(action, item.OriginalPath, item.CurrentPath, item.Reason),
            item.PayloadPath,
            snapshot));
    }

    if (operationItems.Count == 0)
    {
        throw new InvalidOperationException($"Folder merge transaction is missing item metadata: {transaction.Id:D}");
    }

    return new FolderMergeOperationPlan(transaction.Id, root.OriginalPath, root.CurrentPath, operationItems);
}

static TransactionRecord RunSafeMove(string root, string sourcePath, string destinationPath)
{
    (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, _, SqliteTransactionItemRepository items) = CreateRepositories(root);
    var runner = new SafeMoveOperationRunner(new SafeMoveService(), transactions, steps, items);
    return runner.Run(sourcePath, destinationPath).Transaction;
}

static TransactionRecord RunSafeCopy(string root, string sourcePath, string destinationPath)
{
    (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items) = CreateRepositories(root);
    var runner = new SafeCopyOperationRunner(
        new SafeCopyService(new PayloadStoreManager(GetPayloadRoot(root))),
        transactions,
        steps,
        payloads,
        items);
    return runner.Run(sourcePath, destinationPath).Transaction;
}

static TransactionRecord RunSafeReplace(string root, string replacementPath, string destinationPath)
{
    (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items) = CreateRepositories(root);
    var runner = new SafeReplaceOperationRunner(
        new SafeReplaceService(new PayloadStoreManager(GetPayloadRoot(root))),
        transactions,
        steps,
        payloads,
        items);
    return runner.Run(replacementPath, destinationPath).Transaction;
}

static TransactionRecord RunSafeRename(string root, string sourcePath, string newName)
{
    (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, _, SqliteTransactionItemRepository items) = CreateRepositories(root);
    var runner = new SafeRenameOperationRunner(new SafeRenameService(), transactions, steps, items);
    return runner.Run(sourcePath, newName).Transaction;
}

static TransactionRecord RunSafeFolderMerge(string root, string sourceDirectory, string destinationDirectory)
{
    (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items) = CreateRepositories(root);
    var runner = new FolderMergeOperationRunner(
        new FolderMergePlanner(),
        new PayloadStoreManager(GetPayloadRoot(root)),
        transactions,
        steps,
        payloads,
        items);
    return runner.Run(sourceDirectory, destinationDirectory).Transaction;
}

static (
    SqliteTransactionRepository Transactions,
    SqliteTransactionStepRepository Steps,
    SqlitePayloadRepository Payloads,
    SqliteTransactionItemRepository Items) CreateRepositories(string root)
{
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    return (
        new SqliteTransactionRepository(database),
        new SqliteTransactionStepRepository(database),
        new SqlitePayloadRepository(database),
        new SqliteTransactionItemRepository(database));
}

static int RunRetentionSweep(string root, DateTimeOffset nowUtc)
{
    (SqliteTransactionRepository transactions, _, SqlitePayloadRepository payloads, _) = CreateRepositories(root);
    var retention = new RetentionManager(payloads, transactions);
    int expired = retention.ExpireDuePayloads(nowUtc).Count;
    retention.PurgeExpiredPayloadFiles();
    return expired;
}

static IReadOnlyList<HealthCheckResult> RunHealthCheck(string root, DateTimeOffset nowUtc)
{
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    RunRetentionSweep(root, nowUtc);
    var healthEvents = new SqliteHealthEventRepository(database);
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var items = new SqliteTransactionItemRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions();
    var checker = new SafeOpsHealthChecker(database, healthEvents, transactions, GetPayloadRoot(root));
    return checker.Run(nowUtc);
}

static int RunStatusMode(string root, TextWriter writer)
{
    IReadOnlyList<HealthCheckResult> results = RunHealthCheck(root, DateTimeOffset.UtcNow);
    writer.WriteLine("Safe File Undo status mode completed.");
    foreach (HealthCheckResult result in results)
    {
        writer.WriteLine($"{result.Status}: {result.Component}: {result.Message}");
    }

    return results.Any(result => result.Status == HealthCheckStatus.Failed) ? 1 : 0;
}

static int RunDesktopUi(string[] desktopArgs, TextWriter error)
{
    string mutexName = GetSingleInstanceMutexName();
    string pipeName = GetSingleInstancePipeName();
    using var mutex = new Mutex(initiallyOwned: true, mutexName, out bool ownsMutex);
    if (!ownsMutex)
    {
        return SendDesktopActivationToRunningBroker(pipeName, desktopArgs, error);
    }

    string desktopExe = FindDesktopExecutable();
    if (!File.Exists(desktopExe))
    {
        error.WriteLine($"Safe File Undo desktop UI was not found: {desktopExe}");
        return 1;
    }

    using var cancellation = new CancellationTokenSource();
    Task pipeTask = RunDesktopActivationPipeServer(
        pipeName,
        forwardedArgs => StartDesktopUiProcess(desktopExe, forwardedArgs, waitForExit: false, error),
        cancellation.Token,
        error);

    try
    {
        return StartDesktopUiProcess(desktopExe, desktopArgs, waitForExit: true, error);
    }
    finally
    {
        cancellation.Cancel();
        try
        {
            pipeTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException exception) when (exception.InnerExceptions.All(inner => inner is OperationCanceledException))
        {
        }
    }
}

static int StartDesktopUiProcess(string desktopExe, string[] desktopArgs, bool waitForExit, TextWriter error)
{
    string argumentText = string.Join(" ", desktopArgs.Select(QuoteProcessArgument));
    using Process process = Process.Start(new ProcessStartInfo(desktopExe, argumentText)
    {
        WorkingDirectory = AppContext.BaseDirectory,
        UseShellExecute = false
    }) ?? throw new InvalidOperationException("Failed to start Safe File Undo desktop UI.");

    if (!waitForExit)
    {
        return 0;
    }

    process.WaitForExit();
    return process.ExitCode;
}

static int SendDesktopActivationToRunningBroker(string pipeName, string[] desktopArgs, TextWriter error)
{
    try
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
        client.Connect(TimeSpan.FromSeconds(2));
        using var writer = new StreamWriter(client) { AutoFlush = true };
        foreach (string argument in desktopArgs)
        {
            writer.WriteLine(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(argument)));
        }

        return 0;
    }
    catch (Exception exception) when (exception is IOException or TimeoutException)
    {
        error.WriteLine($"Safe File Undo is already running, but the broker pipe could not be reached: {exception.Message}");
        return 1;
    }
}

static async Task RunDesktopActivationPipeServer(
    string pipeName,
    Func<string[], int> handleActivation,
    CancellationToken cancellationToken,
    TextWriter error)
{
    while (!cancellationToken.IsCancellationRequested)
    {
        try
        {
            using var server = new NamedPipeServerStream(
                pipeName,
                PipeDirection.In,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);
            await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(server);
            var arguments = new List<string>();
            while (true)
            {
                string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                arguments.Add(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(line)));
            }

            handleActivation(arguments.ToArray());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            error.WriteLine($"Safe File Undo broker pipe activation failed: {exception.Message}");
        }
    }
}

static int RunSingleInstanceSelfTest(TextWriter output, TextWriter error)
{
    string suffix = Guid.NewGuid().ToString("N");
    string mutexName = GetSingleInstanceMutexName(suffix);
    string pipeName = GetSingleInstancePipeName(suffix);
    string[] expected = ["--from-explorer", "--manifest", @"C:\Temp\safeops manifest.txt"];
    var received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);

    using var mutex = new Mutex(initiallyOwned: true, mutexName, out bool ownsMutex);
    if (!ownsMutex)
    {
        error.WriteLine("Safe File Undo single-instance self-test could not acquire its isolated mutex.");
        return 1;
    }

    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    Task server = RunDesktopActivationPipeServer(
        pipeName,
        arguments =>
        {
            received.TrySetResult(arguments);
            return 0;
        },
        cancellation.Token,
        error);

    string? currentExecutable = Environment.ProcessPath;
    if (string.IsNullOrWhiteSpace(currentExecutable) || !File.Exists(currentExecutable))
    {
        cancellation.Cancel();
        error.WriteLine("Safe File Undo single-instance self-test could not resolve the current executable path.");
        return 1;
    }

    var childStart = new ProcessStartInfo(currentExecutable)
    {
        UseShellExecute = false,
        RedirectStandardError = true,
        RedirectStandardOutput = true,
    };
    childStart.Environment[InstanceSuffixEnvironmentVariable] = suffix;
    childStart.ArgumentList.Add("--ui");
    foreach (string argument in expected)
    {
        childStart.ArgumentList.Add(argument);
    }

    using Process child = Process.Start(childStart)
        ?? throw new InvalidOperationException("Failed to start Safe File Undo single-instance child process.");

    if (!child.WaitForExit(5000))
    {
        cancellation.Cancel();
        try
        {
            child.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }

        error.WriteLine("Safe File Undo single-instance self-test child process did not exit.");
        return 1;
    }

    if (child.ExitCode != 0)
    {
        cancellation.Cancel();
        error.WriteLine($"Safe File Undo single-instance self-test child process failed with exit code {child.ExitCode}.");
        error.Write(child.StandardError.ReadToEnd());
        return 1;
    }

    if (!received.Task.Wait(TimeSpan.FromSeconds(5)))
    {
        cancellation.Cancel();
        error.WriteLine("Safe File Undo single-instance self-test timed out waiting for broker activation.");
        return 1;
    }

    cancellation.Cancel();
    try
    {
        server.Wait(TimeSpan.FromSeconds(2));
    }
    catch (AggregateException exception) when (exception.InnerExceptions.All(inner => inner is OperationCanceledException))
    {
    }

    if (!received.Task.Result.SequenceEqual(expected, StringComparer.Ordinal))
    {
        error.WriteLine("Safe File Undo single-instance self-test received unexpected activation arguments.");
        return 1;
    }

    output.WriteLine("Safe File Undo single-instance broker self-test passed.");
    return 0;
}

static int RunTrueCrossRootObservedUndoSelfTest(TextWriter output, TextWriter error)
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.TrueCrossRootObservedUndo", Guid.NewGuid().ToString("N"));
    string candidateRoot = Path.Combine(Environment.CurrentDirectory, "artifacts", "TrueCrossRootProof", Guid.NewGuid().ToString("N"));
    string? rootDrive = Path.GetPathRoot(Path.GetFullPath(root));
    string? candidateDrive = Path.GetPathRoot(Path.GetFullPath(candidateRoot));
    if (string.IsNullOrWhiteSpace(rootDrive) ||
        string.IsNullOrWhiteSpace(candidateDrive) ||
        string.Equals(rootDrive, candidateDrive, StringComparison.OrdinalIgnoreCase))
    {
        output.WriteLine("Safe File Undo true cross-root observed undo self-test skipped: no different writable current drive.");
        return 0;
    }

    try
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(candidateRoot);
        string original = Path.Combine(root, "Original", "moved-folder");
        string current = Path.Combine(candidateRoot, "moved-folder");
        Directory.CreateDirectory(Path.Combine(original, "nested"));
        File.WriteAllText(Path.Combine(original, "payload.txt"), "true cross-root observed move");
        File.WriteAllText(Path.Combine(original, "nested", "payload.bin"), "nested true cross-root observed move");
        CopyDirectoryForBatchUndo(original, current);
        Directory.Delete(original, recursive: true);

        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, _, SqliteTransactionItemRepository items) = CreateRepositories(root);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid transactionId = Guid.NewGuid();
        transactions.Upsert(new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.Move,
            TransactionStatus.Completed,
            UndoStatus.Available,
            """{"text":"Move true cross-root observed folder"}"""));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), transactionId, 1, "Move", "Completed", original, current, null));
        items.Add(new TransactionItemRecord(
            Guid.NewGuid(),
            transactionId,
            "Directory",
            original,
            current,
            original,
            current,
            null,
            true,
            false,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            "Completed",
            null));

        TransactionRecord undone = RunUndo(root, transactionId);
        if (undone.Status != TransactionStatus.Undone ||
            !Directory.Exists(original) ||
            Directory.Exists(current) ||
            !File.Exists(Path.Combine(original, "payload.txt")) ||
            !File.Exists(Path.Combine(original, "nested", "payload.bin")))
        {
            error.WriteLine("Safe File Undo true cross-root observed undo self-test failed filesystem postcondition.");
            return 1;
        }

        output.WriteLine($"Safe File Undo true cross-root observed undo self-test passed: {rootDrive} -> {candidateDrive}");
        return 0;
    }
    catch (Exception ex)
    {
        error.WriteLine($"Safe File Undo true cross-root observed undo self-test failed: {ex.GetType().Name}: {ex.Message}");
        return 1;
    }
    finally
    {
        TryDeleteDirectory(root);
        TryDeleteDirectory(candidateRoot);
    }
}

static string GetSingleInstanceMutexName(string? suffix = null)
{
    return $"SafeOps.User.{GetCurrentUserSid()}{suffix ?? Environment.GetEnvironmentVariable(InstanceSuffixEnvironmentVariable)}";
}

static string GetSingleInstancePipeName(string? suffix = null)
{
    return $"SafeOps.{GetCurrentUserSid()}{suffix ?? Environment.GetEnvironmentVariable(InstanceSuffixEnvironmentVariable)}";
}

static string GetCurrentUserSid()
{
    try
    {
        return WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
    }
    catch (PlatformNotSupportedException)
    {
        return Environment.UserName;
    }
}

static int RunUpgradeGuard(string root, TextWriter output, TextWriter error)
{
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    IReadOnlyList<TransactionRecord> active = transactions.ListByStatuses(new HashSet<TransactionStatus>
    {
        TransactionStatus.Planned,
        TransactionStatus.Preflighted,
        TransactionStatus.Snapshotting,
        TransactionStatus.SnapshotComplete,
        TransactionStatus.Executing,
        TransactionStatus.UndoPlanning,
        TransactionStatus.Undoing,
        TransactionStatus.Recovering
    });

    if (active.Count == 0)
    {
        output.WriteLine("Safe File Undo upgrade guard passed.");
        return 0;
    }

    error.WriteLine($"Safe File Undo upgrade blocked because {active.Count} transaction(s) are active.");
    foreach (TransactionRecord transaction in active.Take(10))
    {
        error.WriteLine($"{transaction.Id:D} | {transaction.OperationType} | {transaction.Status} | Undo: {transaction.UndoStatus}");
    }

    return 1;
}

static string FindDesktopExecutable()
{
    string adjacent = Path.Combine(AppContext.BaseDirectory, "Safe File Undo.Desktop.exe");
    if (File.Exists(adjacent))
    {
        return adjacent;
    }

    DirectoryInfo? outputDirectory = new(AppContext.BaseDirectory);
    string configuration = outputDirectory.Parent?.Name ?? "Debug";
    DirectoryInfo? sourceDirectory = outputDirectory.Parent?.Parent?.Parent?.Parent;
    if (sourceDirectory is not null)
    {
        string development = Path.Combine(
            sourceDirectory.FullName,
            "SafeOps.Desktop",
            "bin",
            configuration,
            "net10.0-windows10.0.19041.0",
            "Safe File Undo.Desktop.exe");
        if (File.Exists(development))
        {
            return development;
        }
    }

    return adjacent;
}

static int RunStatusBackground(
    string root,
    TextWriter writer,
    CancellationToken cancellationToken,
    int? iterations = null,
    TimeSpan? interval = null)
{
    TimeSpan delay = interval ?? TimeSpan.FromMinutes(15);
    int failures = 0;
    int completed = 0;
    writer.WriteLine("Safe File Undo background status started.");

    while (!cancellationToken.IsCancellationRequested && (iterations is null || completed < iterations.Value))
    {
        if (RunStatusMode(root, writer) != 0)
        {
            failures++;
        }

        completed++;
        if (iterations is not null && completed >= iterations.Value)
        {
            break;
        }

        if (delay > TimeSpan.Zero)
        {
            try
            {
                Task.Delay(delay, cancellationToken).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    writer.WriteLine("Safe File Undo background status stopped.");
    return failures == 0 ? 0 : 1;
}

static int RunDefaultLaunch(string root, TextWriter writer)
{
    writer.WriteLine("Safe File Undo developer launch completed.");
    return RunStatusMode(root, writer);
}

static int RunNotificationRoute(string root, string routeText, TextWriter output, TextWriter error)
{
    if (!SafeOpsNotificationRouteParser.TryParse(routeText, out NotificationRoute route))
    {
        error.WriteLine("Safe File Undo notification action was not recognized.");
        return 1;
    }

    RunRetentionSweep(root, DateTimeOffset.UtcNow);
    return route.Kind switch
    {
        NotificationRouteKind.Undo => RunCliOperation(() => RunUndo(root, route.TransactionId), output, error),
        NotificationRouteKind.Transaction => WriteNotificationTransactionDetail(root, route.TransactionId, output, error),
        _ => 1
    };
}

static int RunWindowsToastSmoke(TextWriter output, TextWriter error)
{
    try
    {
        Guid transactionId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var transaction = new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.Copy,
            TransactionStatus.Completed,
            UndoStatus.Available,
            """{"text":"Windows toast smoke"}""");
        NotificationRequest request = new SafeOpsNotificationFactory().OperationCompleted(transaction);
        string executablePath = Environment.ProcessPath ?? throw new InvalidOperationException("Process executable path is unavailable.");
        NotificationDeliveryResult result = new WindowsToastNotificationService().Show(request, executablePath);

        output.WriteLine("Safe File Undo Windows toast submitted.");
        output.WriteLine($"AppUserModelId: {result.AppUserModelId}");
        output.WriteLine($"Shortcut: {result.ShortcutPath}");
        output.WriteLine(result.Message);
        return 0;
    }
    catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException or UnauthorizedAccessException or ExternalException)
    {
        error.WriteLine($"Safe File Undo Windows toast failed: {ex.Message}");
        return 1;
    }
}

static int WriteNotificationTransactionDetail(string root, Guid transactionId, TextWriter output, TextWriter error)
{
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);

    if (WriteTransactionDetail(transactions, steps, payloads, transactionId, output))
    {
        return 0;
    }

    error.WriteLine($"Safe File Undo transaction was not found: {transactionId:D}");
    return 1;
}

static int RunApplicationRestartRegistration(TextWriter output, TextWriter error)
{
    try
    {
        WindowsApplicationRestart.Register("--tray");
        output.WriteLine("Safe File Undo application restart registration updated.");
        return 0;
    }
    catch (Exception ex) when (ex is PlatformNotSupportedException or ExternalException)
    {
        error.WriteLine($"Safe File Undo application restart registration failed: {ex.Message}");
        return 1;
    }
}

static int RunApplicationRestartUnregistration(TextWriter output, TextWriter error)
{
    try
    {
        WindowsApplicationRestart.Unregister();
        output.WriteLine("Safe File Undo application restart registration removed.");
        return 0;
    }
    catch (Exception ex) when (ex is PlatformNotSupportedException or ExternalException)
    {
        error.WriteLine($"Safe File Undo application restart unregistration failed: {ex.Message}");
        return 1;
    }
}

static int RunApplicationRecoveryRegistration(TextWriter output, TextWriter error)
{
    try
    {
        WindowsApplicationRecovery.Register();
        output.WriteLine("Safe File Undo application recovery callback registration updated.");
        return 0;
    }
    catch (Exception ex) when (ex is PlatformNotSupportedException or ExternalException)
    {
        error.WriteLine($"Safe File Undo application recovery callback registration failed: {ex.Message}");
        return 1;
    }
}

static int RunApplicationRecoveryUnregistration(TextWriter output, TextWriter error)
{
    try
    {
        WindowsApplicationRecovery.Unregister();
        output.WriteLine("Safe File Undo application recovery callback registration removed.");
        return 0;
    }
    catch (Exception ex) when (ex is PlatformNotSupportedException or ExternalException)
    {
        error.WriteLine($"Safe File Undo application recovery callback unregistration failed: {ex.Message}");
        return 1;
    }
}

static RepairResult RunIntegrationRepair()
{
    try
    {
        return WindowsIntegrationRepair.RepairAdjacentInstall();
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
    {
        return new RepairResult("Integration", false, $"Integration repair failed: {ex.Message}");
    }
}

[SupportedOSPlatform("windows")]
static void AssertRegistryValue(string subKey, string valueName, string expected)
{
    using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKey)
        ?? throw new InvalidOperationException($"Expected registry key was not found: {subKey}");
    object? value = key.GetValue(valueName);
    if (!string.Equals(value?.ToString(), expected, StringComparison.Ordinal))
    {
        throw new InvalidOperationException($"Registry value mismatch for {subKey} [{valueName}].");
    }
}

[SupportedOSPlatform("windows")]
static void AssertRegistryKeyMissing(string subKey)
{
    using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKey);
    if (key is not null)
    {
        throw new InvalidOperationException($"Registry key should not exist: {subKey}");
    }
}

static string GetPayloadRoot(string root)
{
    return Path.Combine(root, "Payloads");
}

static string QuoteProcessArgument(string value)
{
    return value.Contains(' ', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
        ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
        : value;
}

static void WriteCompletedTransaction(TransactionRecord transaction, TextWriter writer)
{
    writer.WriteLine("Safe File Undo operation completed.");
    writer.WriteLine($"Transaction: {transaction.Id:D}");
    writer.WriteLine($"Operation: {transaction.OperationType}");
    writer.WriteLine($"Status: {transaction.Status}");
    writer.WriteLine($"Undo: {transaction.UndoStatus}");
}

static int RunCliOperation(Func<TransactionRecord> operation, TextWriter output, TextWriter error)
{
    try
    {
        WriteCompletedTransaction(operation(), output);
        return 0;
    }
    catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
    {
        error.WriteLine($"Safe File Undo operation failed: {ex.Message}");
        return 1;
    }
    catch (Exception ex) when (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SAFEOPS_CTRLZ_TRACE")))
    {
        error.WriteLine($"Safe File Undo operation failed: {ex.GetType().FullName}: {ex.Message}");
        error.WriteLine(ex.StackTrace);
        return 1;
    }
}

static void AssertCliTransaction(TransactionRecord transaction, OperationType expectedOperation)
{
    if (transaction.OperationType != expectedOperation ||
        transaction.Status != TransactionStatus.Completed ||
        transaction.UndoStatus != UndoStatus.Available)
    {
        throw new InvalidOperationException($"CLI operation ended in {transaction.OperationType}/{transaction.Status}/{transaction.UndoStatus}.");
    }
}

static string GetLocalAppDataRoot()
{
    string? overrideRoot = Environment.GetEnvironmentVariable(AppDataRootEnvironmentVariable);
    if (!string.IsNullOrWhiteSpace(overrideRoot))
    {
        return Path.GetFullPath(overrideRoot);
    }

    return Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Safe File Undo");
}

static void WriteHistory(ITransactionRepository transactions, TextWriter writer, int limit)
{
    IReadOnlyList<TransactionRecord> records = transactions.ListRecent(limit);
    if (records.Count == 0)
    {
        writer.WriteLine("Safe File Undo history is empty.");
        return;
    }

    foreach (TransactionRecord transaction in records)
    {
        writer.WriteLine($"{transaction.Id:D} | {transaction.CreatedAtUtc:O} | {transaction.OperationType} | {transaction.Status} | Undo: {transaction.UndoStatus} | {transaction.Summary}");
    }
}

static bool WriteTransactionDetail(
    ITransactionRepository transactions,
    ITransactionStepRepository steps,
    IPayloadRepository payloads,
    Guid transactionId,
    TextWriter writer)
{
    TransactionRecord? transaction = transactions.Get(transactionId);
    if (transaction is null)
    {
        return false;
    }

    writer.WriteLine($"Transaction: {transaction.Id:D}");
    writer.WriteLine($"Created: {transaction.CreatedAtUtc:O}");
    writer.WriteLine($"Updated: {transaction.UpdatedAtUtc:O}");
    writer.WriteLine($"Operation: {transaction.OperationType}");
    writer.WriteLine($"Status: {transaction.Status}");
    writer.WriteLine($"Undo: {transaction.UndoStatus}");
    writer.WriteLine($"Summary: {transaction.Summary}");

    IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(transactionId);
    writer.WriteLine($"Steps: {storedSteps.Count}");
    foreach (TransactionStepRecord step in storedSteps)
    {
        writer.WriteLine($"Step {step.StepOrder}: {step.StepType} [{step.Status}]");
        writer.WriteLine($"  From: {step.FromPath ?? ""}");
        writer.WriteLine($"  To: {step.ToPath ?? ""}");
        writer.WriteLine($"  Payload: {step.PayloadPath ?? ""}");
    }

    IReadOnlyList<PayloadRecord> storedPayloads = payloads.ListByTransaction(transactionId);
    writer.WriteLine($"Payloads: {storedPayloads.Count}");
    foreach (PayloadRecord payload in storedPayloads)
    {
        writer.WriteLine($"Payload: {payload.Status} | {payload.Bytes} bytes | {payload.Path}");
    }

    return true;
}
